using System.Buffers.Binary;
using Hc2000.Machine.Io;

namespace Hc2000.Machine.Expansion;

/// <summary>
/// The game link device on the expansion row (hc2000-game-link). Lets any guest program on the extended HC2000
/// participate in deterministic lockstep multiplayer (2 to 4 players) without its own networking code.
/// <para>Native ports, exact (mask 0xFFFF) and main-only:</para>
/// <list type="bullet">
/// <item>0x559D control/status (R/W). Read returns status: bit 0 FRAME_READY, bit 1 JOINED, bit 2 MSG_READY,
/// bit 3 IS_AUTHORITY, bit 4 WAITING (PUT_INPUT committed and awaiting bundle), bit 5 EVENT_CHANGED (session
/// roster or authority changed since last INFO), bit 6 INT_ENABLED, bit 7 PRESENT (always 1).</item>
/// <item>0x579D data (R/W). Read pops the next byte from the active RX buffer (0 past end); write appends to the
/// active TX staging buffer for PUT_INPUT or SEND_MSG.</item>
/// </list>
/// <para>Commands written to 0x559D:</para>
/// <list type="bullet">
/// <item>0x01 JOIN: open or attach to the session (online by default: starts a solo session of 1 if not already
/// joined to a remote session) and stage the 8-byte info reply in RX.</item>
/// <item>0x02 LEAVE: leave the session and clear JOINED/WAITING.</item>
/// <item>0x03 INFO: stage the 8-byte info reply [status, myPlayer(0..3), playerCount(1..4), activeMask,
/// frame0..frame3 LE] in RX and clear EVENT_CHANGED.</item>
/// <item>0x04 PUT_INPUT: begin staging this player's input for the current frame; write [len (1..8), b0..b(len-1)]
/// to 0x579D. Commits automatically on the len-th payload byte (zero-padded to 8 bytes).</item>
/// <item>0x05 GET_FRAME: latch the 40-byte ordered frame bundle [frame(4 LE), playerCount(1), activeMask(1),
/// flags(1), reserved(1), p0(8), p1(8), p2(8), p3(8)] into RX and clear FRAME_READY (re-arming interrupt).</item>
/// <item>0x06 INT_ON: enable the row interrupt (ExpansionRowInterruptSource.LinkReady, class 0xE0, id 0 frame ready,
/// id 1 lobby message).</item>
/// <item>0x07 INT_OFF: disable the row interrupt.</item>
/// <item>0x08 SEND_MSG: begin staging a lobby/chat message; write [len (1..60), b0..b(len-1)] to 0x579D.</item>
/// <item>0x09 RECV_MSG: pop the next queued lobby/chat message into RX as [sender(1), len(1), payload(len)]
/// (or [0xFF, 0] when empty).</item>
/// </list>
/// </summary>
public sealed class ExpansionGameLink : IPortDevice
{
    public const ushort ControlPort = 0x559d;
    public const ushort DataPort = 0x579d;

    public const int MaxPlayers = 4;
    public const int InputBytesPerPlayer = 8;
    public const int InfoReplyBytes = 8;
    public const int FrameBundleBytes = 8 + MaxPlayers * InputBytesPerPlayer; // 40 bytes
    public const int MaxMessageBytes = 60;
    public const int MaxRxBytes = 128;
    public const int MaxDirectoryEntries = 16;
    public const int MaxQueuedMessages = 16;

    // Status bits (read from 0x559D).
    public const byte StatusFrameReady = 0x01;
    public const byte StatusJoined = 0x02;
    public const byte StatusMsgReady = 0x04;
    public const byte StatusIsAuthority = 0x08;
    public const byte StatusWaiting = 0x10;
    public const byte StatusEventChanged = 0x20;
    public const byte StatusIntEnabled = 0x40;
    public const byte StatusPresent = 0x80;

    // Commands (written to 0x559D).
    public const byte CmdJoin = 0x01;
    public const byte CmdLeave = 0x02;
    public const byte CmdInfo = 0x03;
    public const byte CmdPutInput = 0x04;
    public const byte CmdGetFrame = 0x05;
    public const byte CmdIntOn = 0x06;
    public const byte CmdIntOff = 0x07;
    public const byte CmdSendMsg = 0x08;
    public const byte CmdRecvMsg = 0x09;
    public const byte CmdGetAddr = 0x0a;
    public const byte CmdJoinAddr = 0x0b;
    public const byte CmdMode = 0x0c;
    public const byte CmdSetMeta = 0x0d;
    public const byte CmdDirList = 0x0e;
    public const byte CmdDirEntry = 0x0f;

    // Row interrupt IDs under ExpansionRowInterruptSource.LinkReady (class 0xE0).
    public const ushort InterruptIdFrameReady = 0;
    public const ushort InterruptIdMessageReady = 1;

    private readonly ExpansionRowInterrupt? row;
    private readonly byte[] rx = new byte[MaxRxBytes];
    private readonly byte[] tx = new byte[MaxMessageBytes];
    private readonly byte[] lastBundle = new byte[FrameBundleBytes];
    private readonly Queue<GameLinkLobbyMessage> messages = new();
    private List<GameLinkDirectoryItem> directorySnapshot = [];

    private bool joined;
    private byte myPlayer;
    private byte playerCount;
    private byte activeMask;
    private bool isAuthority;
    private uint frameNumber;
    private bool waiting;
    private bool frameReady;
    private bool eventChanged;
    private bool interruptOn;
    private bool frameInterruptRaised;

    private int rxLength;
    private int rxCursor;

    // TX staging: 0 = idle, 1 = waiting for input len, 2 = collecting input bytes,
    // 3 = waiting for msg len, 4 = collecting msg bytes.
    private byte txMode;
    private byte txExpected;
    private byte txCount;

    public ExpansionGameLink(ExpansionRowInterrupt? row) => this.row = row;

    /// <summary>The two exact main-only ports on the expansion row: 0x559D and 0x579D.</summary>
    public IReadOnlyList<PortMapping> Mappings() =>
    [
        new(ControlPort, 0xffff, this, PortAccess.ReadWrite),
        new(DataPort, 0xffff, this, PortAccess.ReadWrite),
    ];

    /// <summary>Host callback raised when the guest writes JOIN (online by default: host ensures a session exists).</summary>
    public Action? OnJoinRequested { get; set; }

    /// <summary>Host callback raised when the guest writes LEAVE.</summary>
    public Action? OnLeaveRequested { get; set; }

    /// <summary>Host callback raised when the guest completes PUT_INPUT (frameNumber, 8-byte padded input).</summary>
    public Action<uint, byte[]>? OnInputSubmitted { get; set; }

    /// <summary>Host callback raised when the guest completes SEND_MSG (payload bytes).</summary>
    public Action<byte[]>? OnMessageSent { get; set; }

    /// <summary>Host callback raised when the guest completes JOIN_ADDR (empty = host local session, else "host:port").</summary>
    public Action<string>? OnJoinAddressRequested { get; set; }

    /// <summary>Host callback raised when the guest advertises or clears hosted game metadata via SET_META (0x0D).</summary>
    public Action<GameLinkMeta?>? OnMetaChanged { get; set; }

    /// <summary>Host-supplied provider for live discovered games queried via DIR_LIST (0x0E) / DIR_ENTRY (0x0F); excluded from snapshots/checksums.</summary>
    public Func<IReadOnlyList<GameLinkDirectoryItem>>? DirectoryProvider { get; set; }

    /// <summary>Host-supplied listening address shown to guests via GET_ADDR (0x0A); excluded from snapshots/checksums.</summary>
    public string LocalAddress { get; set; } = "";

    /// <summary>True when the guest requested input-only lockstep (mode 1 via 0x0C): skips whole-machine checksum drift
    /// repair for first-person games where each player renders a different camera view.</summary>
    public bool InputOnlyLockstep { get; private set; }

    public bool Joined => joined;
    public byte MyPlayer => myPlayer;
    public byte PlayerCount => playerCount;
    public byte ActiveMask => activeMask;
    public bool IsAuthority => isAuthority;
    public uint FrameNumber => frameNumber;
    public bool Waiting => waiting;
    public bool FrameReady => frameReady;
    public bool InterruptEnabled => interruptOn;
    public int QueuedMessageCount => messages.Count;

    /// <summary>Updates host-side session membership (called on the emulation owner at an instruction/frame boundary).</summary>
    public void UpdateSession(bool isJoined, byte slot, byte count, byte mask, bool authority, uint frame, bool markChanged = true)
    {
        if (slot >= MaxPlayers) throw new ArgumentOutOfRangeException(nameof(slot));
        if (count > MaxPlayers) throw new ArgumentOutOfRangeException(nameof(count));
        var changed = joined != isJoined || playerCount != count || activeMask != mask || isAuthority != authority;
        joined = isJoined;
        myPlayer = slot;
        playerCount = count;
        activeMask = mask;
        isAuthority = authority;
        frameNumber = frame;
        if (markChanged && changed) eventChanged = true;
    }

    /// <summary>Overrides only local host identity after loading an authority snapshot (late join or drift repair).</summary>
    public void AdoptLocalIdentity(byte slot, bool authority)
    {
        if (slot >= MaxPlayers) throw new ArgumentOutOfRangeException(nameof(slot));
        myPlayer = slot;
        isAuthority = authority;
    }

    /// <summary>Delivers the ordered frame bundle for the current frame from the game-link service.</summary>
    public void DeliverFrame(uint frame, byte count, byte mask, byte flags, ReadOnlySpan<byte> allPlayerInputs)
    {
        if (allPlayerInputs.Length != MaxPlayers * InputBytesPerPlayer)
            throw new ArgumentException($"Expected {MaxPlayers * InputBytesPerPlayer} input bytes.", nameof(allPlayerInputs));
        if (count > MaxPlayers) throw new ArgumentOutOfRangeException(nameof(count));
        if (playerCount != count || activeMask != mask) eventChanged = true;
        playerCount = count;
        activeMask = mask;
        frameNumber = frame + 1;

        BinaryPrimitives.WriteUInt32LittleEndian(lastBundle.AsSpan(0, 4), frame);
        lastBundle[4] = count;
        lastBundle[5] = mask;
        lastBundle[6] = flags;
        lastBundle[7] = 0;
        allPlayerInputs.CopyTo(lastBundle.AsSpan(8));

        waiting = false;
        frameReady = true;
        ArmFrameInterrupt();
    }

    /// <summary>Delivers an incoming lobby/chat message from the game-link service.</summary>
    public void DeliverMessage(byte senderSlot, ReadOnlySpan<byte> payload)
    {
        if (payload.Length > MaxMessageBytes)
            throw new ArgumentOutOfRangeException(nameof(payload));
        if (messages.Count == MaxQueuedMessages) messages.Dequeue();
        messages.Enqueue(new(senderSlot, payload.ToArray()));
        if (interruptOn)
            row?.Raise(ExpansionRowInterruptSource.LinkReady, InterruptIdMessageReady);
    }

    public byte StatusByte => (byte)(
        StatusPresent |
        (interruptOn ? StatusIntEnabled : 0) |
        (eventChanged ? StatusEventChanged : 0) |
        (waiting ? StatusWaiting : 0) |
        (isAuthority ? StatusIsAuthority : 0) |
        (messages.Count > 0 ? StatusMsgReady : 0) |
        (joined ? StatusJoined : 0) |
        (frameReady ? StatusFrameReady : 0));

    public byte Read(ushort port, long masterTick) => port switch
    {
        ControlPort => StatusByte,
        DataPort => rxCursor < rxLength ? rx[rxCursor++] : (byte)0,
        _ => 0xff,
    };

    public void Write(ushort port, byte value, long masterTick)
    {
        if (port == ControlPort)
        {
            HandleCommand(value);
            return;
        }
        if (port == DataPort)
        {
            HandleDataWrite(value);
        }
    }

    private void HandleCommand(byte cmd)
    {
        switch (cmd)
        {
            case CmdJoin:
                txMode = 0;
                if (!joined)
                {
                    // Online by default: if no host session has already attached us, start a solo session of 1.
                    joined = true;
                    myPlayer = 0;
                    playerCount = 1;
                    activeMask = 0x01;
                    isAuthority = true;
                    frameNumber = 0;
                    waiting = false;
                    frameReady = false;
                    frameInterruptRaised = false;
                }
                OnJoinRequested?.Invoke();
                StageInfoReply();
                break;

            case CmdLeave:
                txMode = 0;
                joined = false;
                waiting = false;
                frameReady = false;
                frameInterruptRaised = false;
                playerCount = 0;
                activeMask = 0;
                isAuthority = false;
                OnLeaveRequested?.Invoke();
                break;

            case CmdInfo:
                txMode = 0;
                eventChanged = false;
                StageInfoReply();
                break;

            case CmdPutInput:
                txMode = 1; // expect length 1..8
                txExpected = 0;
                txCount = 0;
                break;

            case CmdGetFrame:
                txMode = 0;
                lastBundle.CopyTo(rx, 0);
                rxLength = FrameBundleBytes;
                rxCursor = 0;
                frameReady = false;
                frameInterruptRaised = false;
                break;

            case CmdIntOn:
                interruptOn = true;
                if (frameReady) ArmFrameInterrupt();
                break;

            case CmdIntOff:
                interruptOn = false;
                frameInterruptRaised = false;
                break;

            case CmdSendMsg:
                txMode = 3; // expect length 1..60
                txExpected = 0;
                txCount = 0;
                break;

            case CmdRecvMsg:
                txMode = 0;
                if (messages.Count > 0)
                {
                    var msg = messages.Dequeue();
                    rx[0] = msg.Sender;
                    rx[1] = (byte)msg.Payload.Length;
                    msg.Payload.CopyTo(rx.AsSpan(2));
                    rxLength = 2 + msg.Payload.Length;
                }
                else
                {
                    rx[0] = 0xff;
                    rx[1] = 0;
                    rxLength = 2;
                }
                rxCursor = 0;
                break;

            case CmdGetAddr:
                txMode = 0;
                StageAddressReply();
                break;

            case CmdJoinAddr:
                txMode = 5; // expect length 0..60
                txExpected = 0;
                txCount = 0;
                break;

            case CmdMode:
                txMode = 7; // expect 1 mode byte: 0 = full-machine lockstep, 1 = input-only lockstep
                txExpected = 1;
                txCount = 0;
                break;

            case CmdSetMeta:
                txMode = 8; // expect length 0..60: 0 clears, else [maxPlayers, game\0, map\0, name\0]
                txExpected = 0;
                txCount = 0;
                break;

            case CmdDirList:
                txMode = 0;
                StageDirectoryListReply();
                break;

            case CmdDirEntry:
                txMode = 10; // expect 1 index byte (0..MaxDirectoryEntries-1)
                txExpected = 1;
                txCount = 0;
                break;
        }
    }

    private void HandleDataWrite(byte value)
    {
        switch (txMode)
        {
            case 1: // PUT_INPUT length
                if (value is 0 or > InputBytesPerPlayer)
                {
                    txMode = 0;
                    return;
                }
                txExpected = value;
                txCount = 0;
                Array.Clear(tx, 0, InputBytesPerPlayer);
                txMode = 2;
                break;

            case 2: // PUT_INPUT payload
                tx[txCount++] = value;
                if (txCount >= txExpected)
                {
                    txMode = 0;
                    var submitted = new byte[InputBytesPerPlayer];
                    Array.Copy(tx, 0, submitted, 0, InputBytesPerPlayer);
                    if (OnInputSubmitted is { } handler)
                    {
                        waiting = true;
                        handler(frameNumber, submitted);
                    }
                    else if (joined && playerCount <= 1)
                    {
                        // Offline / solo loopback when no host service is wired: complete immediately as a session of 1.
                        var bundle = new byte[MaxPlayers * InputBytesPerPlayer];
                        Array.Copy(submitted, 0, bundle, myPlayer * InputBytesPerPlayer, InputBytesPerPlayer);
                        DeliverFrame(frameNumber, 1, (byte)(1 << myPlayer), 0, bundle);
                    }
                }
                break;

            case 3: // SEND_MSG length
                if (value is 0 or > MaxMessageBytes)
                {
                    txMode = 0;
                    return;
                }
                txExpected = value;
                txCount = 0;
                txMode = 4;
                break;

            case 4: // SEND_MSG payload
                tx[txCount++] = value;
                if (txCount >= txExpected)
                {
                    txMode = 0;
                    var msgBytes = tx.AsSpan(0, txExpected).ToArray();
                    if (OnMessageSent is { } handler)
                        handler(msgBytes);
                    else if (joined)
                        DeliverMessage(myPlayer, msgBytes);
                }
                break;

            case 5: // JOIN_ADDR length
                if (value > MaxMessageBytes)
                {
                    txMode = 0;
                    return;
                }
                if (value == 0)
                {
                    txMode = 0;
                    if (OnJoinAddressRequested is { } hostHandler)
                        hostHandler("");
                    else
                        HandleCommand(CmdJoin);
                    return;
                }
                txExpected = value;
                txCount = 0;
                txMode = 6;
                break;

            case 6: // JOIN_ADDR payload
                tx[txCount++] = value;
                if (txCount >= txExpected)
                {
                    txMode = 0;
                    var addr = System.Text.Encoding.ASCII.GetString(tx, 0, txExpected).Trim();
                    OnJoinAddressRequested?.Invoke(addr);
                }
                break;

            case 7: // MODE byte
                txMode = 0;
                InputOnlyLockstep = (value & 1) != 0;
                break;

            case 8: // SET_META length
                if (value > MaxMessageBytes)
                {
                    txMode = 0;
                    return;
                }
                if (value == 0)
                {
                    txMode = 0;
                    OnMetaChanged?.Invoke(null);
                    return;
                }
                txExpected = value;
                txCount = 0;
                txMode = 9;
                break;

            case 9: // SET_META payload
                tx[txCount++] = value;
                if (txCount >= txExpected)
                {
                    txMode = 0;
                    var meta = ParseMetaPayload(tx.AsSpan(0, txExpected));
                    OnMetaChanged?.Invoke(meta);
                }
                break;

            case 10: // DIR_ENTRY index
                txMode = 0;
                StageDirectoryEntryReply(value);
                break;
        }
    }

    private static GameLinkMeta? ParseMetaPayload(ReadOnlySpan<byte> payload)
    {
        if (payload.Length < 2) return null;
        var maxPlayers = Math.Clamp(payload[0], (byte)1, (byte)MaxPlayers);
        var rest = payload[1..];
        var parts = new string[3];
        var field = 0;
        var start = 0;
        for (var i = 0; i <= rest.Length && field < 3; i++)
        {
            if (i == rest.Length || rest[i] == 0)
            {
                parts[field++] = i > start ? System.Text.Encoding.ASCII.GetString(rest.Slice(start, i - start)).Trim() : "";
                start = i + 1;
            }
        }
        var game = parts[0] ?? "";
        if (string.IsNullOrWhiteSpace(game)) return null;
        return new GameLinkMeta(game, parts[1] ?? "", parts[2] ?? "", maxPlayers);
    }

    private void StageDirectoryListReply()
    {
        var items = DirectoryProvider?.Invoke() ?? [];
        directorySnapshot = items.Take(MaxDirectoryEntries).ToList();
        rx[0] = (byte)directorySnapshot.Count;
        rxLength = 1;
        rxCursor = 0;
    }

    private void StageDirectoryEntryReply(byte index)
    {
        if (index >= directorySnapshot.Count)
        {
            rx[0] = 0;
            rxLength = 1;
            rxCursor = 0;
            return;
        }
        var item = directorySnapshot[index];
        var pos = 0;
        rx[pos++] = (byte)(0x01 | (item.IsLocal ? 0x02 : 0x00));
        rx[pos++] = item.Players;
        rx[pos++] = item.MaxPlayers;
        BinaryPrimitives.WriteUInt16LittleEndian(rx.AsSpan(pos, 2), item.PingMs);
        pos += 2;
        WriteAsciiField(item.Game, 16, ref pos);
        WriteAsciiField(item.Map, 20, ref pos);
        WriteAsciiField(item.Name, 20, ref pos);
        WriteAsciiField(item.Address, 32, ref pos);
        rxLength = pos;
        rxCursor = 0;
    }

    private void WriteAsciiField(string value, int maxLen, ref int pos)
    {
        var bytes = System.Text.Encoding.ASCII.GetBytes(value ?? "");
        var len = Math.Min(bytes.Length, Math.Min(maxLen, rx.Length - pos - 1));
        if (len < 0) len = 0;
        rx[pos++] = (byte)len;
        if (len > 0)
        {
            bytes.AsSpan(0, len).CopyTo(rx.AsSpan(pos, len));
            pos += len;
        }
    }

    private void StageAddressReply()
    {
        var bytes = System.Text.Encoding.ASCII.GetBytes(LocalAddress ?? "");
        var len = Math.Min(bytes.Length, MaxMessageBytes);
        rx[0] = (byte)len;
        if (len > 0) bytes.AsSpan(0, len).CopyTo(rx.AsSpan(1));
        rxLength = 1 + len;
        rxCursor = 0;
    }

    private void StageInfoReply()
    {
        rx[0] = StatusByte;
        rx[1] = myPlayer;
        rx[2] = playerCount;
        rx[3] = activeMask;
        BinaryPrimitives.WriteUInt32LittleEndian(rx.AsSpan(4, 4), frameNumber);
        rxLength = InfoReplyBytes;
        rxCursor = 0;
    }

    private void ArmFrameInterrupt()
    {
        if (!interruptOn || frameInterruptRaised) return;
        frameInterruptRaised = true;
        row?.Raise(ExpansionRowInterruptSource.LinkReady, InterruptIdFrameReady);
    }

    public void Reset()
    {
        Array.Clear(rx);
        Array.Clear(tx);
        Array.Clear(lastBundle);
        messages.Clear();
        directorySnapshot.Clear();
        joined = false;
        myPlayer = 0;
        playerCount = 0;
        activeMask = 0;
        isAuthority = false;
        frameNumber = 0;
        waiting = false;
        frameReady = false;
        eventChanged = false;
        interruptOn = false;
        frameInterruptRaised = false;
        rxLength = 0;
        rxCursor = 0;
        txMode = 0;
        txExpected = 0;
        txCount = 0;
        InputOnlyLockstep = false;
    }

    internal ExpansionGameLinkState? CaptureState()
    {
        var state = new ExpansionGameLinkState(
            joined, myPlayer, playerCount, activeMask, isAuthority, frameNumber,
            waiting, frameReady, eventChanged, interruptOn, frameInterruptRaised,
            lastBundle.ToArray(), rx.AsSpan(0, rxLength).ToArray(), (byte)rxCursor,
            txMode, txExpected, txCount, tx.AsSpan(0, txCount).ToArray(),
            messages.ToArray());
        return state.IsPowerOn ? null : state;
    }

    internal void AdoptState(ExpansionGameLinkState? state)
    {
        Reset();
        if (state is null) return;
        joined = state.Joined;
        myPlayer = state.MyPlayer;
        playerCount = state.PlayerCount;
        activeMask = state.ActiveMask;
        isAuthority = state.IsAuthority;
        frameNumber = state.FrameNumber;
        waiting = state.Waiting;
        frameReady = state.FrameReady;
        eventChanged = state.EventChanged;
        interruptOn = state.InterruptOn;
        frameInterruptRaised = state.FrameInterruptRaised;
        state.LastBundle.CopyTo(lastBundle, 0);
        state.Rx.CopyTo(rx, 0);
        rxLength = state.Rx.Length;
        rxCursor = state.RxCursor;
        txMode = state.TxMode;
        txExpected = state.TxExpected;
        txCount = state.TxCount;
        state.Tx.CopyTo(tx, 0);
        foreach (var msg in state.Messages) messages.Enqueue(msg);
    }

    /// <summary>Feeds only the lockstep-committed frame number and ordered player inputs into the machine checksum
    /// (excluding local slot/authority and asynchronous lobby roster updates).</summary>
    internal void HashSharedState(Action<ulong> mix)
    {
        mix(frameNumber);
        for (var i = 8; i < FrameBundleBytes; i += 8)
            mix(BinaryPrimitives.ReadUInt64LittleEndian(lastBundle.AsSpan(i, 8)));
    }
}

public sealed record GameLinkLobbyMessage(byte Sender, byte[] Payload);

public sealed record GameLinkMeta(string Game, string Map, string Name, byte MaxPlayers);

public sealed record GameLinkDirectoryItem(
    string Game,
    string Map,
    string Name,
    string Address,
    byte Players,
    byte MaxPlayers,
    ushort PingMs,
    bool IsLocal);

internal sealed record ExpansionGameLinkState(
    bool Joined, byte MyPlayer, byte PlayerCount, byte ActiveMask, bool IsAuthority, uint FrameNumber,
    bool Waiting, bool FrameReady, bool EventChanged, bool InterruptOn, bool FrameInterruptRaised,
    byte[] LastBundle, byte[] Rx, byte RxCursor,
    byte TxMode, byte TxExpected, byte TxCount, byte[] Tx,
    GameLinkLobbyMessage[] Messages)
{
    internal bool Valid =>
        MyPlayer < ExpansionGameLink.MaxPlayers &&
        PlayerCount <= ExpansionGameLink.MaxPlayers &&
        LastBundle is { Length: ExpansionGameLink.FrameBundleBytes } &&
        Rx is not null && Rx.Length <= ExpansionGameLink.MaxRxBytes &&
        RxCursor <= Rx.Length &&
        TxMode <= 10 &&
        Tx is not null && Tx.Length == TxCount && TxCount <= ExpansionGameLink.MaxMessageBytes &&
        TxFits &&
        Messages is not null && Messages.Length <= ExpansionGameLink.MaxQueuedMessages &&
        Messages.All(m => m is not null && m.Payload is not null && m.Payload.Length <= ExpansionGameLink.MaxMessageBytes);

    /// <summary>A payload mode (2 input, 4 message, 6 join address, 9 meta) collects 1..its buffer's bytes and has
    /// fewer than that so far, so its next byte lands inside the 60-byte buffer; the other modes write no byte there
    /// (their count may be what the last payload left). A peer's snapshot must not overrun the buffer.</summary>
    private bool TxFits => TxMode switch
    {
        2 => TxExpected is >= 1 and <= ExpansionGameLink.InputBytesPerPlayer && TxCount < TxExpected,
        4 or 6 or 9 => TxExpected is >= 1 and <= ExpansionGameLink.MaxMessageBytes && TxCount < TxExpected,
        _ => true,
    };

    internal bool IsPowerOn =>
        !Joined && MyPlayer == 0 && PlayerCount == 0 && ActiveMask == 0 && !IsAuthority &&
        FrameNumber == 0 && !Waiting && !FrameReady && !EventChanged && !InterruptOn && !FrameInterruptRaised &&
        LastBundle.All(b => b == 0) && Rx.Length == 0 && RxCursor == 0 &&
        TxMode == 0 && TxExpected == 0 && TxCount == 0 && Messages.Length == 0;
}
