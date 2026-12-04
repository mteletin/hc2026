using System.Buffers.Binary;
using System.Text.Json.Serialization;
using Hc2000.Machine.Io;

namespace Hc2000.Machine.Expansion;

internal enum X2PortResult : byte { Accepted = 0, Busy = 1, Invalid = 2, TimeLimit = 3, Unsupported = 4, TooLate = 5 }

internal sealed record X2PortState(
    int Version,
    byte[] Staging,
    bool Collecting,
    bool Overflow,
    X2PortResult Result,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] uint ChainTag = 0,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] X2PortResult BulkResult = X2PortResult.Accepted,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] byte[]? QueryReceipt = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] int QueryCursor = 0);

/// <summary>Bounded, uncomposed X2 register adapter. Port admission belongs to the host decoder.</summary>
internal sealed class ExpansionX2Port : IPortDevice, ISteadyReadDevice, ISteadyWriteDevice
{
    internal const ushort CommandPort = 0x759d, DataPort = 0x769d, SelectorPort = 0x779d;
    internal const byte CommandService = 1;
    private const int HeaderSize = 8, MaximumFrame = 32;
    private readonly ExpansionX2Engine engine;
    private readonly ExpansionServiceDispatcher services;
    private readonly ushort cardId;
    private readonly ExpansionX2Upload? upload;
    private ExpansionDma? dma;
    private readonly byte[] staging = new byte[MaximumFrame];
    private int count;
    private bool collecting, overflow;
    private X2PortResult result;
    private uint chainTag;
    private X2PortResult bulkResult = X2PortResult.Accepted;
    private byte[]? queryReceipt;
    private int queryCursor;
    private int blitX, blitY, blitW, blitH, blitCurX, blitCurY;

    internal ExpansionX2Port(ExpansionX2Engine engine, ExpansionServiceDispatcher services, ushort cardId,
        ExpansionX2Upload? upload = null, ExpansionDma? dma = null)
    {
        this.engine = engine ?? throw new ArgumentNullException(nameof(engine));
        this.services = services ?? throw new ArgumentNullException(nameof(services));
        this.cardId = cardId;
        this.upload = upload;
        this.dma = dma;
        if (!services.RegisterCard(cardId) || !services.RegisterService(cardId, CommandService, Admit))
            throw new InvalidOperationException("X2 service registration failed.");
    }

    internal void BindDma(ExpansionDma dma) => this.dma = dma;

    internal bool IsQuiescent => !collecting && engine.IsQuiescent;

    internal IReadOnlyList<PortMapping> Mappings() =>
        [new(CommandPort, 0xffff, this, PortAccess.ReadWrite), new(DataPort, 0xffff, this, PortAccess.ReadWrite),
         new(SelectorPort, 0xffff, this, PortAccess.ReadWrite)];

    /// <summary>The status and the result are steady: they change only in the engine's completion event, at the video
    /// boundary (a frame event) and in writes to the card. The selector's receipt moves a cursor, so it is not.</summary>
    public bool ReadIsSteady(ushort port) => port is CommandPort or DataPort;

    /// <summary>A data byte is steady: it goes to the frame being collected, or to the console, neither of which uses the
    /// time; the frame counts only at its submit (a command write, which is not steady).</summary>
    public bool WriteIsSteady(ushort port) => port == DataPort;

    public byte Read(ushort port, long masterTick)
    {
        VerifyTime(masterTick);
        return port switch
        {
            CommandPort => (byte)(0x10 | (!engine.IsQuiescent ? 1 : 0) |
                (collecting ? 2 : 0) | (result is not X2PortResult.Accepted ? 4 : 0) |
                (engine.State == X2CommandState.Done ? 8 : 0)),
            DataPort => (byte)result,
            SelectorPort => queryReceipt is not null && queryCursor < queryReceipt.Length
                ? queryReceipt[queryCursor++]
                : (byte)0xff,
            _ => 0xff
        };
    }

    public void Write(ushort port, byte value, long masterTick)
    {
        VerifyTime(masterTick);
        if (port == DataPort)
        {
            if (!collecting)
            {
                engine.ShowSurface();
                engine.Console.Write(value);
                engine.Console.Touched(masterTick);
                return;
            }
            if (count == MaximumFrame) { overflow = true; return; }
            staging[count++] = value;
            return;
        }
        if (port == SelectorPort)
        {
            if (value is 1 or 0xb1)
            {
                LatchQueryReceipt();
                return;
            }
            if (value == 0xb2)
            {
                LatchModeReceipt();
                return;
            }
            if (value == 0xb3)
            {
                LatchConsoleReceipt();
                return;
            }
            if (value == 0xb4)
            {
                LatchWideConsoleReceipt();
                return;
            }
            if (value == 0xb5)
            {
                LatchPointerReceipt();
                return;
            }
            if (value == 0xb6)
            {
                LatchPolishReceipt();
                return;
            }
            result = X2PortResult.Unsupported;
            return;
        }
        if (port != CommandPort) return;
        switch (value)
        {
            case 1:
                if (collecting || !engine.IsQuiescent) { result = X2PortResult.Busy; return; }
                Array.Clear(staging); count = 0; overflow = false; collecting = true; result = X2PortResult.Accepted;
                return;
            case 2:
                if (!collecting) { result = X2PortResult.Invalid; return; }
                collecting = false;
                var valid = !overflow;
                var frame = staging.AsSpan(0, count).ToArray();
                count = 0; overflow = false;
                if (!valid) { result = X2PortResult.Invalid; return; }
                var receipt = services.Submit(cardId, CommandService, frame, masterTick);
                result = receipt.State switch
                {
                    X0ServiceState.Done when receipt.Result is { Length: 1 } => (X2PortResult)receipt.Result[0],
                    X0ServiceState.Busy => X2PortResult.Busy,
                    _ => X2PortResult.Invalid
                };
                return;
            case 3:
                if (!collecting && engine.State != X2CommandState.Pending) { result = X2PortResult.Invalid; return; }
                collecting = false; count = 0; overflow = false;
                if (engine.State == X2CommandState.Pending) engine.Cancel();
                result = X2PortResult.Accepted;
                return;
            default: result = X2PortResult.Invalid; return;
        }
    }

    private void LatchQueryReceipt()
    {
        if (upload is null || dma is null)
        {
            queryReceipt = null;
            queryCursor = 0;
            return;
        }
        var buf = new byte[20];
        buf[0] = 0xb1;
        buf[1] = 1;
        buf[2] = (byte)upload.Phase;
        buf[3] = (byte)bulkResult;
        BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(4), (uint)upload.Progress);
        BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(8), (uint)upload.Total);
        BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(12), chainTag);
        var dmaStatus = dma.Status(cardId);
        buf[16] = (byte)dmaStatus.State;
        buf[17] = (byte)dmaStatus.Refusal;
        buf[18] = 0;
        buf[19] = 0;
        queryReceipt = buf;
        queryCursor = 0;
    }

    private void LatchModeReceipt()
    {
        var buf = new byte[20];
        buf[0] = 0xb2;
        buf[1] = 1;
        buf[2] = (byte)engine.ReportedMode;
        buf[3] = (byte)engine.Bpp;
        BinaryPrimitives.WriteUInt16LittleEndian(buf.AsSpan(4), (ushort)engine.Width);
        BinaryPrimitives.WriteUInt16LittleEndian(buf.AsSpan(6), (ushort)engine.Height);
        BinaryPrimitives.WriteUInt16LittleEndian(buf.AsSpan(8), (ushort)engine.Console.Columns);
        BinaryPrimitives.WriteUInt16LittleEndian(buf.AsSpan(10), (ushort)engine.Console.Rows);
        buf[12] = (byte)engine.Console.FontWidth;
        buf[13] = (byte)engine.Console.FontHeight;
        queryReceipt = buf;
        queryCursor = 0;
    }

    private void LatchConsoleReceipt()
    {
        var buf = new byte[20];
        buf[0] = 0xb3;
        buf[1] = 1;
        // Version 1's cursor is a byte each: past 255 (FONT 2 in MODE 2's 320 columns) it reads 255; receipt 0xB4 has
        // the whole of it.
        buf[2] = (byte)Math.Min(engine.Console.CursorRow, 255);
        buf[3] = (byte)Math.Min(engine.Console.CursorCol, 255);
        BinaryPrimitives.WriteUInt16LittleEndian(buf.AsSpan(4), (ushort)engine.Console.Columns);
        BinaryPrimitives.WriteUInt16LittleEndian(buf.AsSpan(6), (ushort)engine.Console.Rows);
        buf[8] = engine.Console.Attribute;
        buf[9] = (byte)(engine.Console.CursorVisible ? 1 : 0);
        buf[10] = (byte)(engine.Console.Inverse ? 1 : 0);
        buf[11] = (byte)(engine.Console.Semigraphics ? 1 : 0);
        queryReceipt = buf;
        queryCursor = 0;
    }

    /// <summary>The console receipt, version 2 (hc2000-x2-font), at selector 0xB4: 0xB4, 2, the cursor's row and column
    /// as 16-bit words, the columns and the rows as words, the attribute, cursor on, inverse, alternate set, then the
    /// font (0 8x8, 1 8x16, 2 4x8) and the cell's width and height.</summary>
    private void LatchWideConsoleReceipt()
    {
        var buf = new byte[20];
        var console = engine.Console;
        buf[0] = 0xb4;
        buf[1] = 2;
        BinaryPrimitives.WriteUInt16LittleEndian(buf.AsSpan(2), (ushort)console.CursorRow);
        BinaryPrimitives.WriteUInt16LittleEndian(buf.AsSpan(4), (ushort)console.CursorCol);
        BinaryPrimitives.WriteUInt16LittleEndian(buf.AsSpan(6), (ushort)console.Columns);
        BinaryPrimitives.WriteUInt16LittleEndian(buf.AsSpan(8), (ushort)console.Rows);
        buf[10] = console.Attribute;
        buf[11] = (byte)(console.CursorVisible ? 1 : 0);
        buf[12] = (byte)(console.Inverse ? 1 : 0);
        buf[13] = (byte)(console.Semigraphics ? 1 : 0);
        buf[14] = (byte)console.Font;
        buf[15] = (byte)console.FontWidth;
        buf[16] = (byte)console.FontHeight;
        queryReceipt = buf;
        queryCursor = 0;
    }

    /// <summary>The pointer's receipt (hc2000-mouse-cursor-driver), at selector 0xB5: 0xB5, 1, then as 16-bit words the
    /// pointer's x and y (a pixel of the picture shown) and the console column and row under it; the buttons (bit 0
    /// left, 1 right, 2 middle), the wheel's notches since the last 0xB5 receipt (signed; latching it reads them), the
    /// flags (bit 0 shown, bit 1 follows the mouse), the shape (0-4 built in, 0xFF a program's own), the hot spot's x
    /// and y, and the picture's width and height as words.</summary>
    private void LatchPointerReceipt()
    {
        var buf = new byte[20];
        var cursor = engine.Cursor;
        var (x, y) = cursor.Position;
        var (column, row) = cursor.Cell;
        var (width, height) = cursor.Picture;
        buf[0] = 0xb5;
        buf[1] = 1;
        BinaryPrimitives.WriteUInt16LittleEndian(buf.AsSpan(2), (ushort)x);
        BinaryPrimitives.WriteUInt16LittleEndian(buf.AsSpan(4), (ushort)y);
        BinaryPrimitives.WriteUInt16LittleEndian(buf.AsSpan(6), (ushort)column);
        BinaryPrimitives.WriteUInt16LittleEndian(buf.AsSpan(8), (ushort)row);
        buf[10] = (byte)cursor.Buttons;
        buf[11] = (byte)cursor.TakeWheel();
        buf[12] = (byte)((cursor.IsShown ? ExpansionX2Cursor.Shown : 0) | (cursor.FollowsMouse ? ExpansionX2Cursor.Follows : 0));
        buf[13] = cursor.ShapeNumber;
        buf[14] = (byte)cursor.HotSpot.X;
        buf[15] = (byte)cursor.HotSpot.Y;
        BinaryPrimitives.WriteUInt16LittleEndian(buf.AsSpan(16), (ushort)width);
        BinaryPrimitives.WriteUInt16LittleEndian(buf.AsSpan(18), (ushort)height);
        queryReceipt = buf;
        queryCursor = 0;
    }

    /// <summary>The polished ULA receipt (hc2000-display-polish), at selector 0xB6: 0xB6, 1, filter (0 Nearest, 1 xBR4x),
    /// calibrated (0/1), crtLook (0/1), phosphorFade (0 Off, 1 Low, 2 Heavy), ULA DMA copy count (u32 LE), captured
    /// border colour (0-7), captured flash inverted (0/1), polished width (1280) and height (960) as u16 LE.</summary>
    private void LatchPolishReceipt()
    {
        var buf = new byte[20];
        var polish = engine.Polish;
        var s = polish.Settings;
        buf[0] = 0xb6;
        buf[1] = 1;
        buf[2] = (byte)s.Filter;
        buf[3] = (byte)(s.CalibratedColours ? 1 : 0);
        buf[4] = (byte)(s.CrtLook ? 1 : 0);
        buf[5] = (byte)s.PhosphorFade;
        BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(6), polish.DmaCopyCount);
        buf[10] = polish.CapturedBorder;
        buf[11] = (byte)(polish.CapturedFlash ? 1 : 0);
        BinaryPrimitives.WriteUInt16LittleEndian(buf.AsSpan(12), ExpansionX2Polish.OutputWidth);
        BinaryPrimitives.WriteUInt16LittleEndian(buf.AsSpan(14), ExpansionX2Polish.OutputHeight);
        queryReceipt = buf;
        queryCursor = 0;
    }

    internal void Reset()
    {
        collecting = false;
        count = 0;
        overflow = false;
        result = X2PortResult.Accepted;
        chainTag = 0;
        bulkResult = X2PortResult.Accepted;
        queryReceipt = null;
        queryCursor = 0;
        blitX = blitY = blitW = blitH = blitCurX = blitCurY = 0;
    }

    internal X2PortState CaptureState() => new(
        1,
        staging.AsSpan(0, count).ToArray(),
        collecting,
        overflow,
        result,
        chainTag,
        bulkResult,
        queryReceipt is null ? null : (byte[])queryReceipt.Clone(),
        queryCursor);

    internal static void ValidateState(X2PortState state, X2CommandState engineState)
    {
        if (state is null || state.Version != 1 || state.Staging is null || state.Staging.Length > MaximumFrame ||
            !Enum.IsDefined(state.Result) || !Enum.IsDefined(engineState) ||
            !state.Collecting && (state.Staging.Length != 0 || state.Overflow) ||
            state.Overflow && state.Staging.Length != MaximumFrame ||
            state.Collecting && engineState == X2CommandState.Pending ||
            !Enum.IsDefined(state.BulkResult) ||
            state.QueryReceipt is not null && (state.QueryReceipt.Length != 20 || state.QueryCursor < 0 || state.QueryCursor > 20 || !(state.QueryReceipt[0] is 0xb1 or 0xb2 or 0xb3 or 0xb5 or 0xb6 && state.QueryReceipt[1] == 1 || state.QueryReceipt[0] == 0xb4 && state.QueryReceipt[1] == 2)) ||
            state.QueryReceipt is null && state.QueryCursor != 0)
            throw new ArgumentException("Invalid X2 staging state.");
    }

    internal void AdoptState(X2PortState state)
    {
        ValidateState(state, engine.State);
        Array.Clear(staging); state.Staging.CopyTo(staging, 0); count = state.Staging.Length;
        collecting = state.Collecting; overflow = state.Overflow; result = state.Result;
        chainTag = state.ChainTag;
        bulkResult = state.BulkResult;
        queryReceipt = state.QueryReceipt is null ? null : (byte[])state.QueryReceipt.Clone();
        queryCursor = state.QueryCursor;
    }

    private void VerifyTime(long tick)
    {
        if (tick != engine.Scheduler.Now) throw new ArgumentException("X2 access requires the drained device frontier.", nameof(tick));
    }

    private X0ServiceOutcome Admit(in X0ServiceCall call, long masterTick)
    {
        if (masterTick != engine.Scheduler.Now || call.Args is null || call.Args.Length < HeaderSize)
            return X0ServiceOutcome.Completed([(byte)X2PortResult.Invalid]);
        var frame = call.Args.AsSpan();
        if (frame[0] != 1 || frame[3] != 0 || frame.Length != HeaderSize + frame[2])
            return X0ServiceOutcome.Completed([(byte)X2PortResult.Invalid]);
        var opcode = frame[1];
        var tag = BinaryPrimitives.ReadUInt32LittleEndian(frame[4..]);
        var payload = frame[HeaderSize..];

        // A drawing, a bulk transfer or the span engine: the program draws graphics, so the text cursor leaves the
        // picture until the console takes text again (hc2000-x2-text-cursor).
        if (opcode is >= 1 and <= 15) engine.Console.TextLive = false;

        if (opcode is >= 1 and <= 7)
        {
            if (!TryDecodeDrawing(opcode, payload, out var command))
                return X0ServiceOutcome.Completed([(byte)X2PortResult.Invalid]);
            var admission = engine.Submit(command, tag) switch
            {
                X2CommandResult.Accepted => X2PortResult.Accepted,
                X2CommandResult.Busy => X2PortResult.Busy,
                X2CommandResult.TimeLimit => X2PortResult.TimeLimit,
                _ => X2PortResult.Invalid
            };
            return X0ServiceOutcome.Completed([(byte)admission]);
        }

        if (opcode is >= 8 and <= 12)
        {
            var bulkOutcome = AdmitBulk(opcode, tag, payload, masterTick);
            return X0ServiceOutcome.Completed([(byte)bulkOutcome]);
        }

        if (opcode == 13)
            return X0ServiceOutcome.Completed([(byte)AdmitSpans(tag, payload)]);

        if (opcode == 16)
        {
            if (payload.Length != 1) return X0ServiceOutcome.Completed([(byte)X2PortResult.Invalid]);
            var mode = payload[0];
            if (mode is not (0 or 1 or 2 or ExpansionX2Engine.UlaMode or ExpansionX2Engine.PolishedUlaMode))
                return X0ServiceOutcome.Completed([(byte)X2PortResult.Invalid]);
            if (!engine.IsQuiescent) return X0ServiceOutcome.Completed([(byte)X2PortResult.Busy]);
            engine.SetMode(mode);
            return X0ServiceOutcome.Completed([(byte)X2PortResult.Accepted]);
        }

        // Opcode 17 SetPolish (hc2000-display-polish): [filter (0 Nearest, 1 xBR4x), calibrated (0/1), crtLook (0/1),
        // phosphorFade (0 Off, 1 Low, 2 Heavy)]. Leaves the current display mode unchanged.
        if (opcode == 17)
        {
            if (payload.Length != 4 || payload[0] > 1 || payload[1] > 1 || payload[2] > 1 || payload[3] > 2)
                return X0ServiceOutcome.Completed([(byte)X2PortResult.Invalid]);
            engine.Polish.Configure(new((X2PolishFilter)payload[0], payload[1] != 0, payload[2] != 0, (X2PhosphorFade)payload[3]));
            return X0ServiceOutcome.Completed([(byte)X2PortResult.Accepted]);
        }

        if (opcode == 32)
        {
            engine.ShowSurface();
            engine.Console.Write(payload);
            engine.Console.Touched(masterTick);
            return X0ServiceOutcome.Completed([(byte)X2PortResult.Accepted]);
        }

        // The console's font (hc2000-x2-font): 0 8x8, 1 8x16, 2 4x8, 0xFF each mode's own cell; the console is laid out
        // again in the font's cell and cleared.
        if (opcode == 34)
        {
            if (payload.Length != 1 || payload[0] is not (0 or 1 or 2 or 0xff))
                return X0ServiceOutcome.Completed([(byte)X2PortResult.Invalid]);
            engine.ShowSurface();
            engine.Console.SetFont(payload[0] == 0xff ? ExpansionX2Console.FontAuto : payload[0]);
            engine.Console.Touched(masterTick);
            return X0ServiceOutcome.Completed([(byte)X2PortResult.Accepted]);
        }

        if (opcode == 33)
        {
            if (payload.Length != 1) return X0ServiceOutcome.Completed([(byte)X2PortResult.Invalid]);
            engine.ShowSurface();
            engine.Console.Attribute = payload[0];
            return X0ServiceOutcome.Completed([(byte)X2PortResult.Accepted]);
        }

        // Inline image blitting on the live console surface (hc2000-web-browser):
        // 35 ImageRect(x:u16, y:u16, w:u16, h:u16); 36 ImagePixels(1..24 palette bytes);
        // 37 ImagePalette (0 bytes = load 240-colour web cube at 16..255; 4 bytes = set one entry immediately).
        if (opcode == 35)
        {
            if (payload.Length != 8) return X0ServiceOutcome.Completed([(byte)X2PortResult.Invalid]);
            var x = U16(payload, 0);
            var y = U16(payload, 2);
            var w = U16(payload, 4);
            var h = U16(payload, 6);
            if (w == 0 || h == 0 || x + w > engine.Width || y + h > engine.Height)
                return X0ServiceOutcome.Completed([(byte)X2PortResult.Invalid]);
            engine.ShowSurface();
            blitX = x; blitY = y; blitW = w; blitH = h; blitCurX = 0; blitCurY = 0;
            return X0ServiceOutcome.Completed([(byte)X2PortResult.Accepted]);
        }

        if (opcode == 36)
        {
            if (payload.Length == 0 || blitW <= 0 || blitH <= 0)
                return X0ServiceOutcome.Completed([(byte)X2PortResult.Invalid]);
            engine.ShowSurface();
            for (var i = 0; i < payload.Length && blitCurY < blitH; i++)
            {
                engine.BlitPixelImmediate(blitX + blitCurX, blitY + blitCurY, payload[i]);
                blitCurX++;
                if (blitCurX >= blitW)
                {
                    blitCurX = 0;
                    blitCurY++;
                }
            }
            return X0ServiceOutcome.Completed([(byte)X2PortResult.Accepted]);
        }

        if (opcode == 37)
        {
            if (payload.Length == 0)
            {
                engine.LoadWebPaletteImmediate();
                return X0ServiceOutcome.Completed([(byte)X2PortResult.Accepted]);
            }
            if (payload.Length == 4)
            {
                return X0ServiceOutcome.Completed([(byte)(engine.SetPaletteImmediate(payload[0], payload[1], payload[2], payload[3])
                    ? X2PortResult.Accepted : X2PortResult.Invalid)]);
            }
            return X0ServiceOutcome.Completed([(byte)X2PortResult.Invalid]);
        }

        // The pointer (hc2000-mouse-cursor-driver): laid over whatever the card shows, so these leave the card's output as
        // it is (the ULA mode included).
        if (opcode is >= 40 and <= 44)
            return X0ServiceOutcome.Completed([(byte)(AdmitPointer(opcode, payload) ? X2PortResult.Accepted : X2PortResult.Invalid)]);

        return X0ServiceOutcome.Completed([(byte)X2PortResult.Invalid]);
    }

    /// <summary>The span engine's pages (hc2000-3d-engine step 9): the arena whose lent pages and level store it reads.</summary>
    internal ExpansionArena? Arena { get; set; }

    /// <summary>Opcode 13 DrawSpans (identity bit 21 <c>x2-spans</c>; doc spec-hardware): u8 n (1-11), u8 0, then n u16
    /// pages, each lent to this card and holding a span program from its first byte (<see cref="X2SpanProgram"/>). The
    /// card checks every program, then runs them in order into its back plane (mode 0), reading textures, lightmaps
    /// and the colormap from the level store; one refused program refuses the command and nothing is drawn. Taken or
    /// refused, the pages go back to their units (only Busy keeps them lent). The card is busy for a pixel each tick,
    /// four ticks an exact point and 64 a program.</summary>
    private X2PortResult AdmitSpans(uint tag, ReadOnlySpan<byte> payload)
    {
        if (Arena is not { } arena) return X2PortResult.Unsupported;
        ushort[] pages;
        if (payload.Length == 4 && payload[0] is >= 1 and <= 16 && payload[1] == 4)
        {
            var first = BinaryPrimitives.ReadUInt16LittleEndian(payload[2..]);
            pages = new ushort[payload[0]];
            for (var i = 0; i < pages.Length; i++) pages[i] = (ushort)(first + 4 * i);
        }
        else if (payload.Length >= 4 && payload[0] is >= 1 and <= 11 && payload[1] == 0 && payload.Length == 2 + 2 * payload[0])
        {
            pages = new ushort[payload[0]];
            for (var i = 0; i < pages.Length; i++) pages[i] = BinaryPrimitives.ReadUInt16LittleEndian(payload[(2 + 2 * i)..]);
        }
        else return X2PortResult.Invalid;
        for (var i = 0; i < pages.Length; i++)
        {
            if (!arena.PageLentTo(pages[i], cardId)) return X2PortResult.Invalid;
        }
        var result = engine.DrawSpans(frame =>
        {
            foreach (var page in pages)
                if (!X2SpanProgram.Check(arena.LentPageBytes(page), X2SpanProgram.StorePages)) return -1;
            var work = 0;
            foreach (var page in pages)
            {
                X2SpanProgram.Run(arena.LentPageBytes(page), frame, arena.StoreBytes, out var pixels, out var exact);
                work += 64 + pixels + 4 * exact;
            }
            foreach (var page in pages) arena.EndLentPage(cardId, page);   // read: the pages go back to their units
            return work;
        }, tag);
        // A refused command (a program refused, the card not in mode 0) gives its pages back too; only Busy keeps them
        // lent, for the same command sent again.
        if (result is not (X2CommandResult.Accepted or X2CommandResult.Busy))
            foreach (var page in pages)
                if (arena.PageLentTo(page, cardId)) arena.EndLentPage(cardId, page);
        return result switch
        {
            X2CommandResult.Accepted => X2PortResult.Accepted,
            X2CommandResult.Busy => X2PortResult.Busy,
            X2CommandResult.TimeLimit => X2PortResult.TimeLimit,
            _ => X2PortResult.Invalid,
        };
    }

    // 40 the flags (bit 0 shown, bit 1 follows the mouse); 41 the position, x and y as words; 42 a built-in shape (0
    // arrow, 1 hand, 2 text beam, 3 cross, 4 busy) with its hot spot; 43 rows of a program's own shape: the first row,
    // how many (1-5), four bytes each; 44 the hot spot, x and y (0-15).
    private bool AdmitPointer(byte opcode, ReadOnlySpan<byte> payload)
    {
        var cursor = engine.Cursor;
        switch (opcode)
        {
            case 40 when payload.Length == 1 && (payload[0] & ~3) == 0:
                cursor.SetFlags(payload[0]);
                return true;
            case 41 when payload.Length == 4:
                cursor.Place(BinaryPrimitives.ReadUInt16LittleEndian(payload), BinaryPrimitives.ReadUInt16LittleEndian(payload[2..]));
                return true;
            case 42 when payload.Length == 1:
                return cursor.LoadBuiltIn(payload[0]);
            case 43 when payload.Length >= 2 && payload[1] is >= 1 and <= 5 && payload[0] + payload[1] <= ExpansionX2Cursor.Size &&
                payload.Length == 2 + payload[1] * ExpansionX2Cursor.RowBytes:
                cursor.LoadRows(payload[0], payload[2..]);
                return true;
            case 44 when payload.Length == 2 && payload[0] < ExpansionX2Cursor.Size && payload[1] < ExpansionX2Cursor.Size:
                cursor.SetHotSpot(payload[0], payload[1]);
                return true;
            default:
                return false;
        }
    }

    private X2PortResult AdmitBulk(byte opcode, uint tag, ReadOnlySpan<byte> payload, long masterTick)
    {
        if (upload is null || dma is null)
        {
            bulkResult = X2PortResult.Unsupported;
            return X2PortResult.Unsupported;
        }

        switch (opcode)
        {
            case 8: // BeginUpload
            {
                if (payload.Length != 8)
                {
                    bulkResult = X2PortResult.Invalid;
                    return X2PortResult.Invalid;
                }
                var destOffset = BinaryPrimitives.ReadUInt32LittleEndian(payload[..4]);
                var totalBytes = BinaryPrimitives.ReadUInt32LittleEndian(payload[4..8]);
                if (totalBytes == 0 || destOffset > 76800 || totalBytes > 76800 || destOffset + totalBytes > 76800)
                {
                    bulkResult = X2PortResult.Invalid;
                    return X2PortResult.Invalid;
                }
                if (!engine.IsQuiescent || upload.Phase == X2UploadPhase.Open)
                {
                    bulkResult = X2PortResult.Busy;
                    return X2PortResult.Busy;
                }
                var dmaStatus = dma.Status(cardId);
                if (dmaStatus.State != X0DmaState.Idle)
                {
                    bulkResult = X2PortResult.Busy;
                    return X2PortResult.Busy;
                }
                if (upload.Phase == X2UploadPhase.Cancelled && (destOffset != 0 || totalBytes != 76800))
                {
                    bulkResult = X2PortResult.Invalid;
                    return X2PortResult.Invalid;
                }
                if (!upload.Begin((int)destOffset, (int)totalBytes))
                {
                    bulkResult = X2PortResult.Invalid;
                    return X2PortResult.Invalid;
                }
                queryReceipt = null;
                queryCursor = 0;
                chainTag = tag;
                bulkResult = X2PortResult.Accepted;
                engine.ShowSurface();
                return X2PortResult.Accepted;
            }

            case 9: // UploadSegment
            {
                if (payload.Length != 16)
                {
                    bulkResult = X2PortResult.Invalid;
                    return X2PortResult.Invalid;
                }
                if (upload.Phase != X2UploadPhase.Open)
                {
                    bulkResult = X2PortResult.Invalid;
                    return X2PortResult.Invalid;
                }
                var descTag = BinaryPrimitives.ReadUInt32LittleEndian(payload[12..16]);
                if (tag != chainTag || descTag != chainTag)
                {
                    bulkResult = X2PortResult.Invalid;
                    return X2PortResult.Invalid;
                }
                var version = payload[0];
                var direction = payload[1];
                var flags = payload[2];
                var reserved = payload[3];
                if (version != 1 || direction != X0DmaDirection.RamToCard || flags != 0 || reserved != 0)
                {
                    bulkResult = X2PortResult.Invalid;
                    return X2PortResult.Invalid;
                }
                var page = BinaryPrimitives.ReadUInt16LittleEndian(payload[4..6]);
                var offset = BinaryPrimitives.ReadUInt16LittleEndian(payload[6..8]);
                var count = BinaryPrimitives.ReadUInt32LittleEndian(payload[8..12]);
                if (offset >= ExpansionDma.PageBytes || count == 0 || count > ExpansionDma.PageBytes - offset)
                {
                    bulkResult = X2PortResult.Invalid;
                    return X2PortResult.Invalid;
                }
                if (count > (uint)(upload.Total - upload.Progress))
                {
                    bulkResult = X2PortResult.Invalid;
                    return X2PortResult.Invalid;
                }
                var dmaStatus = dma.Status(cardId);
                if (dmaStatus.State != X0DmaState.Idle)
                {
                    bulkResult = X2PortResult.Busy;
                    return X2PortResult.Busy;
                }
                if (!upload.PrepareSegment((int)count))
                {
                    bulkResult = X2PortResult.Invalid;
                    return X2PortResult.Invalid;
                }
                dma.Trigger(cardId, X0DmaTrigger.Begin, masterTick);
                for (var i = 0; i < 16; i++) dma.WriteDescriptor(cardId, payload[i]);
                var startStatus = dma.Trigger(cardId, X0DmaTrigger.Start, masterTick);
                if (startStatus.State != X0DmaState.Queued)
                {
                    upload.CancelPreparation();
                    var refused = startStatus.Refusal == X0DmaRefusal.Busy ? X2PortResult.Busy : X2PortResult.Invalid;
                    bulkResult = refused;
                    return refused;
                }
                bulkResult = X2PortResult.Accepted;
                return X2PortResult.Accepted;
            }

            case 10: // CancelUpload
            {
                if (payload.Length != 0)
                {
                    bulkResult = X2PortResult.Invalid;
                    return X2PortResult.Invalid;
                }
                if (upload.Phase == X2UploadPhase.Idle)
                {
                    bulkResult = X2PortResult.Invalid;
                    return X2PortResult.Invalid;
                }
                if (tag != chainTag)
                {
                    bulkResult = X2PortResult.Invalid;
                    return X2PortResult.Invalid;
                }
                if (upload.Phase == X2UploadPhase.Complete)
                {
                    bulkResult = X2PortResult.TooLate;
                    return X2PortResult.TooLate;
                }
                if (upload.Phase == X2UploadPhase.Cancelled)
                {
                    bulkResult = X2PortResult.Accepted;
                    return X2PortResult.Accepted;
                }
                var dmaStatus = dma.Status(cardId);
                if (dmaStatus.State == X0DmaState.Queued)
                {
                    var cancelStatus = dma.Trigger(cardId, X0DmaTrigger.Cancel, masterTick);
                    if (cancelStatus.State == X0DmaState.TooLate)
                    {
                        bulkResult = X2PortResult.TooLate;
                        return X2PortResult.TooLate;
                    }
                }
                upload.Abort();
                bulkResult = X2PortResult.Accepted;
                return X2PortResult.Accepted;
            }

            case 11: // AcknowledgeSegment
            {
                if (payload.Length != 0)
                {
                    bulkResult = X2PortResult.Invalid;
                    return X2PortResult.Invalid;
                }
                if (tag != chainTag)
                {
                    bulkResult = X2PortResult.Invalid;
                    return X2PortResult.Invalid;
                }
                var dmaStatus = dma.Status(cardId);
                if (dmaStatus.State is not (X0DmaState.Done or X0DmaState.Error or X0DmaState.Cancelled or X0DmaState.TooLate))
                {
                    bulkResult = X2PortResult.Invalid;
                    return X2PortResult.Invalid;
                }
                dma.Trigger(cardId, X0DmaTrigger.Acknowledge, masterTick);
                bulkResult = X2PortResult.Accepted;
                return X2PortResult.Accepted;
            }

            case 12: // BeginConsoleUpload
            {
                if (payload.Length != 4)
                {
                    bulkResult = X2PortResult.Invalid;
                    return X2PortResult.Invalid;
                }
                var totalBytes = BinaryPrimitives.ReadUInt32LittleEndian(payload[..4]);
                if (totalBytes == 0 || totalBytes > 65536)
                {
                    bulkResult = X2PortResult.Invalid;
                    return X2PortResult.Invalid;
                }
                if (!engine.IsQuiescent || upload.Phase == X2UploadPhase.Open)
                {
                    bulkResult = X2PortResult.Busy;
                    return X2PortResult.Busy;
                }
                var dmaStatus = dma.Status(cardId);
                if (dmaStatus.State != X0DmaState.Idle)
                {
                    bulkResult = X2PortResult.Busy;
                    return X2PortResult.Busy;
                }
                if (!upload.BeginConsole((int)totalBytes))
                {
                    bulkResult = X2PortResult.Invalid;
                    return X2PortResult.Invalid;
                }
                queryReceipt = null;
                queryCursor = 0;
                chainTag = tag;
                bulkResult = X2PortResult.Accepted;
                return X2PortResult.Accepted;
            }

            default:
                bulkResult = X2PortResult.Invalid;
                return X2PortResult.Invalid;
        }
    }

    private static bool TryDecodeDrawing(byte opcode, ReadOnlySpan<byte> payload, out X2Command command)
    {
        command = default;
        switch (opcode)
        {
            case 1 when payload.Length == 1: command = new(X2CommandKind.Clear, Colour: payload[0]); return true;
            case 2 when payload.Length == 9:
                command = new(X2CommandKind.FillRectangle, X: U16(payload, 0), Y: U16(payload, 2),
                    Width: U16(payload, 4), Height: U16(payload, 6), Colour: payload[8]); return true;
            case 3 when payload.Length == 12:
                command = new(X2CommandKind.CopyRectangle, X: U16(payload, 0), Y: U16(payload, 2),
                    Width: U16(payload, 4), Height: U16(payload, 6), SourceX: U16(payload, 8), SourceY: U16(payload, 10)); return true;
            case 4 when payload.Length == 4:
                command = new(X2CommandKind.SetPalette, PaletteIndex: payload[0], Red: payload[1], Green: payload[2], Blue: payload[3]); return true;
            case 5 when payload.Length == 0: command = new(X2CommandKind.Present); return true;
            case 6 when payload.Length == 10:
                command = new(X2CommandKind.DrawGlyph, X: U16(payload, 0), Y: U16(payload, 2), Colour: payload[4],
                    Background: payload[5], GlyphRows: BinaryPrimitives.ReadUInt32LittleEndian(payload[6..])); return true;
            // DrawGlyph scaled (hc2000-ssh-terminal-resize): the same 4 x 8 glyph with each of its pixels
            // drawn sx wide and sy high (1-4 each), so a terminal fills the higher modes with 8 x 8 or 8 x 16 cells.
            // Width and Height carry the drawn cell (0, a plain glyph, is 4 x 8), so a snapshot keeps it as it is.
            case 6 when payload.Length == 12 && payload[10] is >= 1 and <= 4 && payload[11] is >= 1 and <= 4:
                command = new(X2CommandKind.DrawGlyph, X: U16(payload, 0), Y: U16(payload, 2), Colour: payload[4],
                    Background: payload[5], GlyphRows: BinaryPrimitives.ReadUInt32LittleEndian(payload[6..]),
                    Width: 4 * payload[10], Height: 8 * payload[11]); return true;
            case 7 when payload.Length == 11:
                command = new(X2CommandKind.ScrollUp, X: U16(payload, 0), Y: U16(payload, 2), Width: U16(payload, 4),
                    Height: U16(payload, 6), SourceY: U16(payload, 8), Background: payload[10]); return true;
            default: return false;
        }
    }

    private static ushort U16(ReadOnlySpan<byte> data, int offset) => BinaryPrimitives.ReadUInt16LittleEndian(data[offset..]);
}
