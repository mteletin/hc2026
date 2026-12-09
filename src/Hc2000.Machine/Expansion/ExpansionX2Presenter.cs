using System.Runtime.InteropServices;
using Hc2000.Machine.Video;

namespace Hc2000.Machine.Expansion;

internal readonly record struct X2ConsoleCursorOverlay(bool Active, int Left, int Top, int Width, int Height, uint Ink, uint Paper)
{
    internal void DrawOver(VideoFrame frame)
    {
        if (!Active) return;
        var pixels = MemoryMarshal.AsMemory(frame.Pixels).Span;
        var endY = Math.Min(Top + Height, frame.Height);
        var endX = Math.Min(Left + Width, frame.Width);
        for (var y = Top; y < endY; y++)
            for (var x = Left; x < endX; x++)
            {
                ref var pixel = ref pixels[y * frame.Width + x];
                // Ink and paper the same colour (an invisible cell): the picture's colour inverted, so the cursor shows.
                pixel = Ink == Paper ? pixel ^ 0x00ffffffu : pixel == Paper ? Ink : Paper;
            }
    }
}

internal readonly record struct X2PointerOverlay(bool Active, int Scale, int OriginX, int OriginY, byte[]? Shape)
{
    internal void DrawOver(VideoFrame frame)
    {
        if (!Active || Shape is null) return;
        DrawOver(frame, Scale, OriginX, OriginY, Shape);
    }

    internal static void DrawOver(VideoFrame frame, int scale, int originX, int originY, ReadOnlySpan<byte> shape)
    {
        var pixels = MemoryMarshal.AsMemory(frame.Pixels).Span;
        var overlay = frame is TextOverlayVideoFrame text ? MemoryMarshal.AsMemory(text.TextOverlay.Pixels).Span : default;
        var overlayWidth = frame is TextOverlayVideoFrame t ? t.TextOverlay.Width : 0;
        var overlayHeight = frame is TextOverlayVideoFrame u ? u.TextOverlay.Height : 0;
        for (var row = 0; row < ExpansionX2Cursor.Size; row++)
            for (var column = 0; column < ExpansionX2Cursor.Size; column++)
            {
                var value = (shape[row * ExpansionX2Cursor.RowBytes + column / 4] >> (6 - 2 * (column % 4))) & 3;
                if (value == 0) continue;
                for (var dy = 0; dy < scale; dy++)
                {
                    var py = originY + row * scale + dy;
                    if (py < 0 || py >= frame.Height) continue;
                    for (var dx = 0; dx < scale; dx++)
                    {
                        var px = originX + column * scale + dx;
                        if (px < 0 || px >= frame.Width) continue;
                        ref var pixel = ref pixels[py * frame.Width + px];
                        pixel = value switch { 1 => 0xff000000u, 2 => 0xffffffffu, _ => pixel ^ 0x00ffffffu };
                        if (overlayWidth == frame.Width * 2 && overlayHeight == frame.Height * 2)
                            for (var oy = 0; oy < 2; oy++)
                                overlay.Slice((py * 2 + oy) * overlayWidth + px * 2, 2).Clear();
                    }
                }
            }
    }
}

/// <summary>Handle to an X2 frame whose palette conversion and overlays run on <see cref="ExpansionX2Presenter"/>.
/// Reading <see cref="WaitResult"/> resolves the rendered frame; recycling an unread handle discards it without
/// stalling the emulation thread.</summary>
internal sealed class X2PendingFrame
{
    private readonly object sync = new();
    private VideoFrame? result;
    private Exception? failure;
    private bool done;
    private bool discarded;
    private bool claimed;

    internal static X2PendingFrame Completed(VideoFrame frame) => new(frame);

    internal X2PendingFrame() { }

    private X2PendingFrame(VideoFrame ready)
    {
        result = ready;
        done = true;
    }

    internal bool IsDiscarded { get { lock (sync) return discarded && !claimed; } }

    internal VideoFrame WaitResult()
    {
        lock (sync)
        {
            claimed = true;
            while (!done) Monitor.Wait(sync);
            if (failure is not null) throw new InvalidOperationException("Off-thread X2 presentation failed.", failure);
            return result!;
        }
    }

    internal bool TryDiscardOrTake(out VideoFrame? completed)
    {
        lock (sync)
        {
            if (done)
            {
                completed = result;
                return completed is not null;
            }
            discarded = true;
            completed = null;
            return false;
        }
    }

    internal bool Complete(VideoFrame frame)
    {
        lock (sync)
        {
            if (discarded && !claimed)
            {
                done = true;
                Monitor.PulseAll(sync);
                return false;
            }
            result = frame;
            done = true;
            Monitor.PulseAll(sync);
            return true;
        }
    }

    internal void SkipDiscarded()
    {
        lock (sync)
        {
            done = true;
            Monitor.PulseAll(sync);
        }
    }

    internal void Fail(Exception error)
    {
        lock (sync)
        {
            failure = error;
            done = true;
            Monitor.PulseAll(sync);
        }
    }
}

/// <summary>Dedicated background presenter for X2 frame colour conversion and its console cursor and mouse pointer
/// overlays. Keeps all per-pixel palette expansion and overlay blending off the emulation thread while producing
/// bit-for-bit identical <see cref="VideoFrame"/> output.</summary>
internal sealed class ExpansionX2Presenter : IDisposable
{
    private const int IdleExitMs = 2000;
    private const int MaxPooledBuffers = 16;

    private sealed class RenderJob
    {
        public long MasterTick;
        public int Mode;
        public int Width;
        public int Height;
        public byte[] RawPixels = [];
        public int RawLength;
        public uint[] Palette = [];
        public X2ConsoleCursorOverlay ConsoleCursor;
        public X2PointerOverlay Pointer;
        public X2PendingFrame Pending = null!;
    }

    private readonly FrameBuffers buffers;
    private readonly object sync = new();
    private readonly Queue<RenderJob> queue = new();
    private readonly Dictionary<int, Stack<byte[]>> rawPool = [];
    private readonly Stack<uint[]> palettePool = new();
    private readonly Stack<byte[]> shapePool = new();
    private readonly Stack<RenderJob> jobPool = new();
    private Thread? worker;
    private bool disposed;

    internal ExpansionX2Presenter(FrameBuffers buffers)
    {
        this.buffers = buffers;
    }

    internal byte[] RentShape()
    {
        lock (sync)
            return shapePool.Count > 0 ? shapePool.Pop() : new byte[ExpansionX2Cursor.ShapeBytes];
    }

    internal X2PendingFrame Submit(long masterTick, int mode, int width, int height,
        ReadOnlySpan<byte> rawPixels, ReadOnlySpan<uint> palette,
        X2ConsoleCursorOverlay consoleCursor, X2PointerOverlay pointer)
    {
        var pending = new X2PendingFrame();
        byte[] rawCopy;
        uint[] paletteCopy;
        RenderJob job;
        lock (sync)
        {
            if (disposed)
            {
                if (pointer.Shape is not null && shapePool.Count < MaxPooledBuffers) shapePool.Push(pointer.Shape);
                var frame = RenderCore(buffers, masterTick, mode, width, height, rawPixels, palette, consoleCursor, pointer);
                return X2PendingFrame.Completed(frame);
            }
            rawCopy = RentRawLocked(rawPixels.Length);
            paletteCopy = palettePool.Count > 0 ? palettePool.Pop() : new uint[palette.Length];
            job = jobPool.Count > 0 ? jobPool.Pop() : new RenderJob();
        }

        rawPixels.CopyTo(rawCopy);
        palette.CopyTo(paletteCopy);
        job.MasterTick = masterTick;
        job.Mode = mode;
        job.Width = width;
        job.Height = height;
        job.RawPixels = rawCopy;
        job.RawLength = rawPixels.Length;
        job.Palette = paletteCopy;
        job.ConsoleCursor = consoleCursor;
        job.Pointer = pointer;
        job.Pending = pending;

        lock (sync)
        {
            if (disposed)
            {
                ReturnScratchLocked(job);
                var frame = RenderCore(buffers, masterTick, mode, width, height, rawPixels, palette, consoleCursor, pointer);
                return X2PendingFrame.Completed(frame);
            }
            queue.Enqueue(job);
            EnsureWorkerLocked();
            Monitor.Pulse(sync);
        }
        return pending;
    }

    internal static VideoFrame RenderCore(FrameBuffers buffers, long masterTick, int mode, int width, int height,
        ReadOnlySpan<byte> raw, ReadOnlySpan<uint> palette,
        X2ConsoleCursorOverlay consoleCursor, X2PointerOverlay pointer)
    {
        var count = checked(width * height);
        var pixels = buffers.Rent(count);
        if (mode == 2)
        {
            var dest = 0;
            for (var i = 0; i < raw.Length && dest < count - 1; i++)
            {
                byte b = raw[i];
                pixels[dest++] = palette[(b >> 4) & 0x0F];
                pixels[dest++] = palette[b & 0x0F];
            }
        }
        else
        {
            var limit = Math.Min(raw.Length, count);
            for (var index = 0; index < limit; index++)
                pixels[index] = palette[raw[index]];
        }
        var published = new VideoFrame(masterTick, width, height, pixels);
        consoleCursor.DrawOver(published);
        pointer.DrawOver(published);
        return buffers.Lend(published);
    }

    private void EnsureWorkerLocked()
    {
        if (worker is not null) return;
        var thread = new Thread(RunLoop) { IsBackground = true, Name = "HC2000 X2 presenter" };
        worker = thread;
        thread.Start();
    }

    private void RunLoop()
    {
        while (true)
        {
            RenderJob job;
            lock (sync)
            {
                while (queue.Count == 0 && !disposed)
                {
                    if (!Monitor.Wait(sync, IdleExitMs))
                    {
                        if (queue.Count == 0)
                        {
                            worker = null;
                            return;
                        }
                    }
                }
                if (queue.Count == 0 && disposed)
                {
                    worker = null;
                    return;
                }
                job = queue.Dequeue();
            }

            try
            {
                if (job.Pending.IsDiscarded)
                {
                    job.Pending.SkipDiscarded();
                }
                else
                {
                    var frame = RenderCore(buffers, job.MasterTick, job.Mode, job.Width, job.Height,
                        job.RawPixels.AsSpan(0, job.RawLength), job.Palette, job.ConsoleCursor, job.Pointer);
                    if (!job.Pending.Complete(frame))
                        buffers.Return(frame);
                }
            }
            catch (Exception ex)
            {
                job.Pending.Fail(ex);
            }
            finally
            {
                lock (sync) ReturnScratchLocked(job);
            }
        }
    }

    private byte[] RentRawLocked(int length)
    {
        if (rawPool.TryGetValue(length, out var stack) && stack.Count > 0) return stack.Pop();
        return new byte[length];
    }

    private void ReturnScratchLocked(RenderJob job)
    {
        if (job.RawPixels.Length > 0)
        {
            if (!rawPool.TryGetValue(job.RawPixels.Length, out var stack)) rawPool[job.RawPixels.Length] = stack = new();
            if (stack.Count < MaxPooledBuffers) stack.Push(job.RawPixels);
        }
        if (job.Palette.Length > 0 && palettePool.Count < MaxPooledBuffers)
            palettePool.Push(job.Palette);
        if (job.Pointer.Shape is { } shape && shapePool.Count < MaxPooledBuffers)
            shapePool.Push(shape);
        job.RawPixels = [];
        job.Palette = [];
        job.Pointer = default;
        job.Pending = null!;
        if (jobPool.Count < MaxPooledBuffers * 2) jobPool.Push(job);
    }

    public void Dispose()
    {
        Thread? toJoin;
        lock (sync)
        {
            if (disposed) return;
            disposed = true;
            toJoin = worker;
            Monitor.PulseAll(sync);
        }
        if (toJoin is not null && toJoin != Thread.CurrentThread)
            toJoin.Join();
    }
}
