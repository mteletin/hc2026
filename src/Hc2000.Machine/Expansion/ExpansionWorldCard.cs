using System.Buffers.Binary;
using System.Text;
using Hc2000.Machine.Io;

namespace Hc2000.Machine.Expansion;

/// <summary>
/// The open-world DMA streaming expansion card on the expansion row (hc2000-open-world; identity bit 27
/// <c>world-card</c>). Connects the guest directly to the authoritative world server running in the emulator's
/// process (or a remote host's world server) without guest networking code or loading screens.
/// <para>Native ports, exact (mask 0xFFFF) and main-only:</para>
/// <list type="bullet">
/// <item>0x599D control/status (R/W). Read returns status: bit 0 CONNECTED, bit 1 HOSTING, bit 2 STREAMING,
/// bit 3 FRAME_SYNCED, bit 4 EDIT_PENDING, bit 5 WORLD_CHANGED, bit 6 REPLY_READY, bit 7 PRESENT (always 1).</item>
/// <item>0x5B9D data (R/W). Read pops the next byte from the active RX buffer (0 past end); write appends to the
/// active TX staging buffer for commands that take payload bytes.</item>
/// </list>
/// <para>Streaming and determinism contract: arriving chunks are DMA'd into free unmapped level-store pages
/// (pages 16..207) while compute units run, and swapped atomically into the active 9x9 ring directory on Level Store
/// Page 0 only at frame boundaries (<see cref="CmdSetPose"/>). Missing chunks keep slot page 0xFF so render units
/// draw them cleanly as horizon fog with zero loading screens.</para>
/// <para>The level store is one program's at a time (<see cref="ExpansionArena"/>'s store): the card writes its pages
/// there (0-2 and the pool, v2.calls.inc's WorldAssetPage and WorldPoolPage) only while it holds the store. A world
/// command from the guest takes it (INIT_ASSETS, HOST, JOIN): the program that drives the card is the store's user.
/// LEAVE gives it up, and so does any other program's STORE WRITE or STORE GATHER (<see cref="ReleaseStore"/>), which
/// ends the session with it; a reset builds a card that holds nothing. Without the store, chunks and edits from the
/// host side are refused and a connection that completes late is dropped (<see cref="OnLeaveRequested"/>), so a
/// session that outlives WORLD never writes into the next program's level.</para>
/// </summary>
public sealed class ExpansionWorldCard : IPortDevice
{
    public const ushort ControlPort = 0x599d;
    public const ushort DataPort = 0x5b9d;

    public const int ChunkWidth = 16;
    public const int ChunkDepth = 16;
    public const int ChunkHeight = 32;
    public const int ChunkVoxelBytes = ChunkWidth * ChunkDepth * ChunkHeight; // 8,192 bytes

    public const int RingRadius = 4;
    public const int RingDim = RingRadius * 2 + 1; // 9
    public const int RingSlots = RingDim * RingDim; // 81
    public const byte UnloadedPage = 0xff;

    public const int DirectoryPage = 0;
    public const int ColormapPage = 1;
    public const int SkyPage = 2;
    public const int PoolFirstPage = 16;
    public const int PoolPageCount = 192; // pages 16..207 (> 2x active 81-chunk ring for lock-free DMA staging)

    public const int MaxPlayers = 8;
    public const int MaxDirectoryEntries = 16;
    public const int MaxRxBytes = 256;
    public const int MaxTxBytes = 64;

    // Chunk page internal offsets (within each 16 KiB level-store page).
    public const int OffsetVoxels = 0x0000;     // 8192 bytes: [(z << 9) | (x << 5) | y]
    public const int OffsetHeightMap = 0x2000;  // 256 bytes: highest non-air y per (z*16 + x)
    public const int OffsetTopBlock = 0x2100;   // 256 bytes: material id at HeightMap
    public const int OffsetLightMap = 0x2200;   // 256 bytes: shade offset 0..7 per column
    public const int OffsetCaveRoof = 0x2300;   // 256 bytes: lowest underground air y, or 0xFF
    public const int OffsetChunkHeader = 0x2400; // 32 bytes: "WCH1", cx, cz, rev, flags, minY, maxY

    // Page 0 (World Directory) offsets.
    public const int DirHeaderOffset = 0x0000;
    public const int DirRingTableOffset = 0x0100;   // 81 * 2 bytes: [storePage, flags]
    public const int DirPlayersOffset = 0x0200;     // 8 * 32 bytes
    public const int DirMaterialsOffset = 0x0300;   // 16 * 4 bytes

    // Block material IDs.
    public const byte BlockAir = 0;
    public const byte BlockGrass = 1;
    public const byte BlockDirt = 2;
    public const byte BlockStone = 3;
    public const byte BlockSand = 4;
    public const byte BlockWater = 5;
    public const byte BlockSnow = 6;
    public const byte BlockWood = 7;
    public const byte BlockLeaves = 8;
    public const byte BlockBrick = 9;
    public const byte BlockCobble = 10;
    public const byte BlockOre = 11;
    public const byte BlockBedrock = 12;
    public const byte BlockTorch = 13;
    public const byte BlockPlanks = 14;
    public const byte BlockGlass = 15;

    // Status bits (read from 0x599D).
    public const byte StatusConnected = 0x01;
    public const byte StatusHosting = 0x02;
    public const byte StatusStreaming = 0x04;
    public const byte StatusFrameSynced = 0x08;
    public const byte StatusEditPending = 0x10;
    public const byte StatusWorldChanged = 0x20;
    public const byte StatusReplyReady = 0x40;
    public const byte StatusPresent = 0x80;

    // Commands (written to 0x599D).
    public const byte CmdHost = 0x01;
    public const byte CmdJoin = 0x02;
    public const byte CmdLeave = 0x03;
    public const byte CmdInfo = 0x04;
    public const byte CmdSetPose = 0x05;
    public const byte CmdDig = 0x06;
    public const byte CmdBuild = 0x07;
    public const byte CmdGetBlock = 0x08;
    public const byte CmdRaycast = 0x09;
    public const byte CmdInitAssets = 0x0a;
    public const byte CmdDirList = 0x0b;
    public const byte CmdDirEntry = 0x0c;
    public const byte CmdGetAddr = 0x0d;
    public const byte CmdGetPlayers = 0x0e;

    private readonly ExpansionArena arena;
    private readonly Func<int, bool> isStorePageMapped;
    private readonly byte[] rx = new byte[MaxRxBytes];
    private readonly byte[] tx = new byte[MaxTxBytes];

    // Active 9x9 ring state (deterministic, snapshotted).
    private readonly byte[] ringPages = new byte[RingSlots];
    private readonly byte[] ringFlags = new byte[RingSlots];
    private readonly uint[] ringRevisions = new uint[RingSlots];
    private short ringCenterCx;
    private short ringCenterCz;
    private bool ringInitialized;

    // Host-side incoming queues staged into free unmapped store pages before the next frame boundary.
    private sealed record StagedChunk(short Cx, short Cz, byte StorePage, uint Revision, byte Flags);
    private sealed record QueuedBlockEdit(int Wx, int Wy, int Wz, byte NewMat, uint Revision);

    private readonly Dictionary<(short Cx, short Cz), StagedChunk> stagedChunks = new();
    private readonly Queue<QueuedBlockEdit> pendingEdits = new();
    private WorldRemotePlayer[]? pendingPlayers;
    private WorldRemotePlayer[] activePlayers = [];
    private List<WorldDirectoryItem> directorySnapshot = [];

    private bool storeHeld;
    private bool connected;
    private bool hosting;
    private bool streaming;
    private bool frameSynced;
    private bool editPending;
    private bool worldChanged;
    private byte myPlayerId = 0xff;
    private uint worldSeed;
    private short spawnX8;
    private short spawnY8;
    private short spawnZ8;
    private short lastPoseX8;
    private short lastPoseY8;
    private short lastPoseZ8;
    private sbyte lastVelX;
    private sbyte lastVelZ;
    private byte lastYaw;
    private sbyte lastPitch;
    private uint frameSeq;
    private uint arrivalSeq;
    private ushort lastSwappedCount;
    private ushort lastEditsCount;
    private int totalChunksSwapped;
    private int totalEditsApplied;

    private int rxLength;
    private int rxCursor;

    // TX framing state machine.
    private byte txCmd;
    private byte txMode; // 0 = idle, 1 = waiting for length byte, 2 = collecting fixed/counted bytes
    private int txExpected;
    private int txCount;

    public ExpansionWorldCard(ExpansionArena arena, Func<int, bool>? isStorePageMapped = null)
    {
        this.arena = arena ?? throw new ArgumentNullException(nameof(arena));
        this.isStorePageMapped = isStorePageMapped ?? (_ => false);
        Array.Fill(ringPages, UnloadedPage);
    }

    public IReadOnlyList<PortMapping> Mappings() =>
    [
        new(ControlPort, 0xffff, this, PortAccess.ReadWrite),
        new(DataPort, 0xffff, this, PortAccess.ReadWrite),
    ];

    // Host-side callbacks (excluded from snapshots; invoked on emulation owner thread).
    public Action<uint, string>? OnHostRequested { get; set; }
    public Action<string>? OnJoinRequested { get; set; }
    public Action? OnLeaveRequested { get; set; }
    public Action<WorldPoseReport>? OnPoseUpdated { get; set; }
    public Action<int, int, int>? OnDigRequested { get; set; }
    public Action<int, int, int, byte>? OnBuildRequested { get; set; }
    public Func<IReadOnlyList<WorldDirectoryItem>>? DirectoryProvider { get; set; }
    public string LocalAddress { get; set; } = "";

    /// <summary>Whether the card holds the level store (a world command took it; LEAVE or another program's store write
    /// gave it up).</summary>
    public bool HoldsStore => storeHeld;
    public bool Connected => connected;
    public bool Hosting => hosting;
    public bool Streaming => streaming;
    public byte MyPlayerId => myPlayerId;
    public uint WorldSeed => worldSeed;
    public short SpawnX8 => spawnX8;
    public short SpawnY8 => spawnY8;
    public short SpawnZ8 => spawnZ8;
    public short RingCenterCx => ringCenterCx;
    public short RingCenterCz => ringCenterCz;
    public uint FrameSeq => frameSeq;
    public uint ArrivalSeq => arrivalSeq;
    public int ResidentChunkCount => CountResidentChunks();
    public int StagedChunkCount => stagedChunks.Count;
    public int TotalChunksSwapped => totalChunksSwapped;
    public int TotalEditsApplied => totalEditsApplied;
    public IReadOnlyList<WorldRemotePlayer> ActivePlayers => activePlayers;

    public byte StatusByte => (byte)(
        StatusPresent |
        (rxCursor < rxLength ? StatusReplyReady : 0) |
        (worldChanged ? StatusWorldChanged : 0) |
        (editPending ? StatusEditPending : 0) |
        (frameSynced ? StatusFrameSynced : 0) |
        (streaming || stagedChunks.Count > 0 ? StatusStreaming : 0) |
        (hosting ? StatusHosting : 0) |
        (connected ? StatusConnected : 0));

    /// <summary>Updates connection metadata from the host world client (called on emulation owner thread).</summary>
    public void UpdateConnection(bool isConnected, bool isHosting, byte playerId, uint seed, short spawnX8, short spawnY8, short spawnZ8, bool clearChunks = false)
    {
        if (isConnected && !storeHeld)
        {
            // A connection that completed after the program left (or another program took the store): drop it.
            OnLeaveRequested?.Invoke();
            isConnected = false;
            isHosting = false;
            playerId = 0xff;
            clearChunks = true;
        }
        var changed = connected != isConnected || hosting != isHosting || myPlayerId != playerId || worldSeed != seed;
        connected = isConnected;
        hosting = isHosting;
        myPlayerId = playerId;
        worldSeed = seed;
        this.spawnX8 = spawnX8;
        this.spawnY8 = spawnY8;
        this.spawnZ8 = spawnZ8;
        if (clearChunks || !isConnected)
        {
            Array.Fill(ringPages, UnloadedPage);
            Array.Clear(ringFlags);
            Array.Clear(ringRevisions);
            stagedChunks.Clear();
            pendingEdits.Clear();
            activePlayers = [];
            pendingPlayers = null;
            ringInitialized = false;
            streaming = false;
            editPending = false;
            if (arena.HasStore) PublishDirectoryPage();
        }
        if (changed) worldChanged = true;
    }

    public void SetStreaming(bool isStreaming) => streaming = isStreaming;

    /// <summary>Another program writes the level store (the controller's STORE WRITE or STORE GATHER): the card gives
    /// the store up and ends its session, writing nothing more there.</summary>
    internal void ReleaseStore()
    {
        if (!storeHeld) return;
        storeHeld = false;
        if (connected) OnLeaveRequested?.Invoke();
        UpdateConnection(false, false, 0xff, 0, 0, 0, 0, clearChunks: true);
    }

    /// <summary>Checks whether chunk (<paramref name="cx"/>, <paramref name="cz"/>) is already resident in the active
    /// ring or staged for the next frame boundary.</summary>
    public bool HasChunkResidentOrStaged(short cx, short cz)
    {
        if (stagedChunks.ContainsKey((cx, cz))) return true;
        return TryGetRingSlot(cx, cz, out var slot) && ringPages[slot] != UnloadedPage;
    }

    /// <summary>Returns the store page (16..207) of an active resident chunk, or 0xFF if not currently resident.</summary>
    public byte GetResidentChunkPage(short cx, short cz) =>
        TryGetRingSlot(cx, cz, out var slot) ? ringPages[slot] : UnloadedPage;

    /// <summary>
    /// Host-side DMA staging: writes a complete 16 KiB chunk page into a FREE pool page guaranteed unmapped by
    /// every compute unit and unreferenced by the active ring directory. Safe to call while render units are running;
    /// the chunk becomes visible to the guest atomically at the next <see cref="CmdSetPose"/> frame boundary.
    /// </summary>
    public bool StageIncomingChunk(short cx, short cz, uint revision, byte flags, ReadOnlySpan<byte> page16KiB)
    {
        if (!storeHeld || !connected || !arena.HasStore || page16KiB.Length != ExpansionArena.PageBytes) return false;
        var page = AllocateFreePoolPage();
        if (page == UnloadedPage) return false;

        // DMA directly into the unmapped level-store page.
        arena.WriteStorePage(page, page16KiB);
        stagedChunks[(cx, cz)] = new StagedChunk(cx, cz, page, revision, (byte)(flags | 1));
        streaming = true;
        return true;
    }

    /// <summary>Queues an authoritative block build/dig update to be applied at the next frame boundary.</summary>
    public void StageBlockEdit(int wx, int wy, int wz, byte newMat, uint chunkRevision)
    {
        if (wy is < 0 or >= ChunkHeight) return;
        pendingEdits.Enqueue(new QueuedBlockEdit(wx, wy, wz, (byte)(newMat & 0x0f), chunkRevision));
    }

    /// <summary>Queues an authoritative player-list snapshot to be published to Page 0 at the next frame boundary.</summary>
    public void StagePlayersUpdate(IReadOnlyList<WorldRemotePlayer> players)
    {
        var count = Math.Min(players.Count, MaxPlayers);
        var copy = new WorldRemotePlayer[count];
        for (var i = 0; i < count; i++) copy[i] = players[i];
        pendingPlayers = copy;
    }

    /// <summary>Direct deterministic frame-boundary commit (also called by <see cref="CmdSetPose"/>).</summary>
    public (byte Resident, byte Swapped, byte Players) CommitFrameBoundary(
        short wx8, short wy8, short wz8, sbyte vx, sbyte vz, byte yaw, sbyte pitch)
    {
        lastPoseX8 = wx8;
        lastPoseY8 = wy8;
        lastPoseZ8 = wz8;
        lastVelX = vx;
        lastVelZ = vz;
        lastYaw = yaw;
        lastPitch = pitch;

        var newCenterCx = (short)FloorDiv16(wx8 >> 3);
        var newCenterCz = (short)FloorDiv16(wz8 >> 3);

        if (!ringInitialized)
        {
            ringCenterCx = newCenterCx;
            ringCenterCz = newCenterCz;
            ringInitialized = true;
        }
        else if (newCenterCx != ringCenterCx || newCenterCz != ringCenterCz)
        {
            ShiftRing(newCenterCx, newCenterCz);
        }

        ushort swapped = 0;
        if (stagedChunks.Count > 0)
        {
            List<(short Cx, short Cz)> toRemove = [];
            foreach (var (key, staged) in stagedChunks)
            {
                if (TryGetRingSlot(staged.Cx, staged.Cz, out var slot))
                {
                    ringPages[slot] = staged.StorePage;
                    ringFlags[slot] = staged.Flags;
                    ringRevisions[slot] = staged.Revision;
                    swapped++;
                    totalChunksSwapped++;
                    toRemove.Add(key);
                }
                else if (Math.Abs(staged.Cx - ringCenterCx) > RingRadius + 2 || Math.Abs(staged.Cz - ringCenterCz) > RingRadius + 2)
                {
                    // Drop chunks now far behind the player so pool pages stay recycled.
                    toRemove.Add(key);
                }
            }
            foreach (var key in toRemove) stagedChunks.Remove(key);
        }

        ushort edits = 0;
        while (pendingEdits.Count > 0)
        {
            var edit = pendingEdits.Dequeue();
            if (ApplyBlockEditToResidentChunk(edit))
            {
                edits++;
                totalEditsApplied++;
            }
        }
        if (edits > 0) editPending = false;

        var playersChanged = false;
        if (pendingPlayers is { } nextPlayers)
        {
            activePlayers = nextPlayers;
            pendingPlayers = null;
            playersChanged = true;
        }

        frameSeq++;
        lastSwappedCount = swapped;
        lastEditsCount = edits;
        if (swapped > 0 || edits > 0 || playersChanged)
        {
            arrivalSeq++;
            worldChanged = true;
        }
        if (stagedChunks.Count == 0) streaming = false;
        frameSynced = true;

        if (arena.HasStore) PublishDirectoryPage();

        OnPoseUpdated?.Invoke(new WorldPoseReport(wx8, wy8, wz8, vx, vz, yaw, pitch, ringCenterCx, ringCenterCz));
        return ((byte)CountResidentChunks(), (byte)Math.Min((int)swapped, 255), (byte)activePlayers.Length);
    }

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
        txMode = 0;
        txCmd = 0;
        txExpected = 0;
        txCount = 0;

        switch (cmd)
        {
            case CmdHost:
            case CmdJoin:
                txCmd = cmd;
                txMode = 1; // length-prefixed payload
                break;

            case CmdLeave:
                OnLeaveRequested?.Invoke();
                UpdateConnection(false, false, 0xff, 0, 0, 0, 0, clearChunks: true);
                storeHeld = false;
                StageReply([1]);
                break;

            case CmdInfo:
                worldChanged = false;
                StageInfoReply();
                break;

            case CmdSetPose:
            case CmdDig:
            case CmdBuild:
            case CmdGetBlock:
            case CmdRaycast:
                txCmd = cmd;
                txMode = 2;
                txExpected = FixedTxBytes(cmd);
                break;

            case CmdInitAssets:
                var ok = InitializeStoreAssets();
                StageReply([(byte)(ok ? 1 : 0)]);
                break;

            case CmdDirList:
                directorySnapshot = DirectoryProvider is { } provider
                    ? provider().Take(MaxDirectoryEntries).ToList()
                    : [];
                StageReply([(byte)directorySnapshot.Count]);
                break;

            case CmdDirEntry:
                txCmd = CmdDirEntry;
                txMode = 2;
                txExpected = FixedTxBytes(cmd);
                break;

            case CmdGetAddr:
                StageAddrReply();
                break;

            case CmdGetPlayers:
                StagePlayersReply();
                break;
        }
    }

    /// <summary>The payload of a command with a fixed one: SET_POSE wx8, wy8, wz8 (2 each), vx, vz, yaw, pitch; DIG and
    /// GET_BLOCK wx, wy, wz (2 each); BUILD those and mat; RAYCAST wx8, wy8, wz8, yaw, pitch, maxDist; DIR_ENTRY the
    /// index. -1 for a command without one.</summary>
    internal static int FixedTxBytes(byte cmd) => cmd switch
    {
        CmdSetPose => 10,
        CmdDig => 6,
        CmdBuild => 7,
        CmdGetBlock => 6,
        CmdRaycast => 9,
        CmdDirEntry => 1,
        _ => -1,
    };

    private void HandleDataWrite(byte value)
    {
        if (txMode == 1)
        {
            if (value == 0)
            {
                txMode = 0;
                CommitTx(txCmd, []);
                return;
            }
            txExpected = Math.Min((int)value, MaxTxBytes);
            txCount = 0;
            txMode = 2;
            return;
        }
        if (txMode != 2) return;

        if (txCount < tx.Length) tx[txCount++] = value;
        if (txCount >= txExpected)
        {
            var cmd = txCmd;
            var len = txExpected;
            txMode = 0;
            txCmd = 0;
            txCount = 0;
            txExpected = 0;
            CommitTx(cmd, tx.AsSpan(0, len));
        }
    }

    private void CommitTx(byte cmd, ReadOnlySpan<byte> payload)
    {
        if (FixedTxBytes(cmd) is var fixedBytes and >= 0 && payload.Length < fixedBytes)
        {
            StageReply([0]);
            return;
        }
        switch (cmd)
        {
            case CmdHost:
            {
                uint seed = 0x48433230u; // "HC20"
                string name = "HC2000 World";
                if (payload.Length >= 4)
                {
                    seed = BinaryPrimitives.ReadUInt32LittleEndian(payload);
                    if (payload.Length > 4)
                    {
                        var rawName = Encoding.ASCII.GetString(payload[4..]).Trim('\0', ' ');
                        if (rawName.Length > 0) name = rawName;
                    }
                }
                storeHeld = arena.HasStore;
                OnHostRequested?.Invoke(seed, name);
                StageReply([1]);
                break;
            }

            case CmdJoin:
            {
                var addr = payload.Length == 0 ? "" : Encoding.ASCII.GetString(payload).Trim('\0', ' ');
                storeHeld = arena.HasStore;
                OnJoinRequested?.Invoke(addr);
                StageReply([1]);
                break;
            }

            case CmdSetPose:
            {
                var wx8 = BinaryPrimitives.ReadInt16LittleEndian(payload[0..2]);
                var wy8 = BinaryPrimitives.ReadInt16LittleEndian(payload[2..4]);
                var wz8 = BinaryPrimitives.ReadInt16LittleEndian(payload[4..6]);
                var vx = (sbyte)payload[6];
                var vz = (sbyte)payload[7];
                var yaw = payload[8];
                var pitch = (sbyte)payload[9];
                var (resident, swapped, players) = CommitFrameBoundary(wx8, wy8, wz8, vx, vz, yaw, pitch);
                Span<byte> reply = stackalloc byte[6];
                reply[0] = resident;
                reply[1] = swapped;
                reply[2] = players;
                reply[3] = StatusByte;
                BinaryPrimitives.WriteUInt16LittleEndian(reply[4..6], (ushort)(arrivalSeq & 0xffff));
                StageReply(reply);
                break;
            }

            case CmdDig:
            {
                int wx = BinaryPrimitives.ReadInt16LittleEndian(payload[0..2]);
                int wy = BinaryPrimitives.ReadInt16LittleEndian(payload[2..4]);
                int wz = BinaryPrimitives.ReadInt16LittleEndian(payload[4..6]);
                if (wy is >= 1 and < ChunkHeight)
                {
                    editPending = true;
                    OnDigRequested?.Invoke(wx, wy, wz);
                    StageReply([1]);
                }
                else
                {
                    StageReply([0]);
                }
                break;
            }

            case CmdBuild:
            {
                int wx = BinaryPrimitives.ReadInt16LittleEndian(payload[0..2]);
                int wy = BinaryPrimitives.ReadInt16LittleEndian(payload[2..4]);
                int wz = BinaryPrimitives.ReadInt16LittleEndian(payload[4..6]);
                byte mat = (byte)(payload[6] & 0x0f);
                if (wy is >= 1 and < ChunkHeight && mat != BlockAir && mat != BlockBedrock)
                {
                    editPending = true;
                    OnBuildRequested?.Invoke(wx, wy, wz, mat);
                    StageReply([1]);
                }
                else
                {
                    StageReply([0]);
                }
                break;
            }

            case CmdGetBlock:
            {
                int wx = BinaryPrimitives.ReadInt16LittleEndian(payload[0..2]);
                int wy = BinaryPrimitives.ReadInt16LittleEndian(payload[2..4]);
                int wz = BinaryPrimitives.ReadInt16LittleEndian(payload[4..6]);
                var (blockId, surfaceY, resident, light) = ReadBlockFromStore(wx, wy, wz);
                StageReply([blockId, surfaceY, resident, light]);
                break;
            }

            case CmdRaycast:
            {
                int wx8 = BinaryPrimitives.ReadInt16LittleEndian(payload[0..2]);
                int wy8 = BinaryPrimitives.ReadInt16LittleEndian(payload[2..4]);
                int wz8 = BinaryPrimitives.ReadInt16LittleEndian(payload[4..6]);
                byte yaw = payload[6];
                sbyte pitch = (sbyte)payload[7];
                int maxDist = Math.Clamp((int)payload[8], 1, 16);
                StageRaycastReply(wx8, wy8, wz8, yaw, pitch, maxDist);
                break;
            }

            case CmdDirEntry:
            {
                StageDirectoryEntryReply(payload[0]);
                break;
            }
        }
    }

    /// <summary>Deterministic level-store asset initialization (Page 1 colormap, Page 2 sky texture, Page 0 directory).</summary>
    public bool InitializeStoreAssets()
    {
        if (!arena.HasStore) return false;
        storeHeld = true;

        // Page 1: 64-level colormap (256 colors x 64 levels = 16,384 bytes).
        // Ramps 1..12 fade smoothly from bright (index+0) toward horizon fog (index+15).
        var cmap = new byte[ExpansionArena.PageBytes];
        for (var level = 0; level < 64; level++)
        {
            var row = level * 256;
            var shift = level >> 2; // 0..15 shade shift
            for (var c = 0; c < 256; c++)
            {
                var ramp = c >> 4;
                var idx = c & 0x0f;
                if (ramp is >= 1 and <= 12)
                    cmap[row + c] = (byte)((ramp << 4) | Math.Min(15, idx + shift));
                else
                    cmap[row + c] = (byte)c;
            }
        }
        arena.WriteStorePage(ColormapPage, cmap);

        // Page 2: 64x64 seamlessly-tiled procedural sky & soft white clouds for X2SpanKernel.Sky
        // (stored at row * 256 + col, matching X2SpanKernel.TextureRow = 256).
        // Symmetric v-gradient wraps cleanly across v = 0..63 with zero horizontal seam!
        var sky = new byte[ExpansionArena.PageBytes];
        for (var v = 0; v < 64; v++)
        {
            var wave = Math.Abs(v - 32); // 0..32 symmetric -> seamless at v=0/63
            var baseSky = (byte)(0xD5 + (wave >> 3)); // 0xD5..0xD9 soft daytime azure
            for (var u = 0; u < 64; u++)
            {
                // Deterministic periodic cloud puffs (wraps seamlessly in both u and v)
                var c1 = CloudHash((u >> 2) & 15, (v >> 2) & 15)
                       + CloudHash(((u + 2) >> 2) & 15, ((v + 2) >> 2) & 15);
                var c2 = CloudHash((u >> 1) & 15, (v >> 1) & 15);
                var cloud = (c1 * 2 + c2) >> 2;
                byte color = baseSky;
                if (cloud > 212) color = 0xDF;      // bright cloud top
                else if (cloud > 194) color = 0xDE; // soft cloud edge
                else if (cloud > 180) color = 0xDD; // wispy mist
                var rowAt = v * 256;
                sky[rowAt + u] = color;
                sky[rowAt + u + 64] = color;
                sky[rowAt + u + 128] = color;
                sky[rowAt + u + 192] = color;
            }
        }
        arena.WriteStorePage(SkyPage, sky);

        PublishDirectoryPage();
        return true;
    }

    private static int CloudHash(int x, int y)
    {
        uint h = (uint)((x & 15) * 374761393 + (y & 15) * 668265263 + 0x517cc1b7);
        h = (h ^ (h >> 13)) * 1274126177u;
        return (int)((h ^ (h >> 16)) & 0xff);
    }

    private void PublishDirectoryPage()
    {
        if (!storeHeld || !arena.HasStore) return;
        Span<byte> dir = stackalloc byte[0x0400];
        dir.Clear();

        // Header at 0x0000
        dir[0] = (byte)'W'; dir[1] = (byte)'D'; dir[2] = (byte)'I'; dir[3] = (byte)'R';
        BinaryPrimitives.WriteInt16LittleEndian(dir[4..6], ringCenterCx);
        BinaryPrimitives.WriteInt16LittleEndian(dir[6..8], ringCenterCz);
        dir[8] = RingRadius;
        dir[9] = RingDim;
        dir[10] = (byte)CountResidentChunks();
        dir[11] = (byte)activePlayers.Length;
        dir[12] = myPlayerId;
        dir[13] = (byte)((connected ? 1 : 0) | (hosting ? 2 : 0) | (streaming ? 4 : 0));
        BinaryPrimitives.WriteUInt32LittleEndian(dir[16..20], worldSeed);
        BinaryPrimitives.WriteUInt32LittleEndian(dir[20..24], frameSeq);
        BinaryPrimitives.WriteUInt32LittleEndian(dir[24..28], arrivalSeq);
        BinaryPrimitives.WriteUInt16LittleEndian(dir[28..30], lastSwappedCount);
        BinaryPrimitives.WriteUInt16LittleEndian(dir[30..32], lastEditsCount);

        // Ring slot table at 0x0100: 81 * [storePage, flags]
        for (var i = 0; i < RingSlots; i++)
        {
            dir[DirRingTableOffset + i * 2] = ringPages[i];
            dir[DirRingTableOffset + i * 2 + 1] = ringFlags[i];
        }

        // Remote players table at 0x0200: 8 * 32 bytes
        for (var i = 0; i < Math.Min(activePlayers.Length, MaxPlayers); i++)
        {
            var p = activePlayers[i];
            var off = DirPlayersOffset + i * 32;
            dir[off + 0] = 1;
            dir[off + 1] = p.PlayerId;
            dir[off + 2] = (byte)(p.PlayerId & 7);
            dir[off + 3] = (byte)(p.PlayerId == myPlayerId ? 1 : 0);
            BinaryPrimitives.WriteInt16LittleEndian(dir[(off + 4)..(off + 6)], p.Wx8);
            BinaryPrimitives.WriteInt16LittleEndian(dir[(off + 6)..(off + 8)], p.Wy8);
            BinaryPrimitives.WriteInt16LittleEndian(dir[(off + 8)..(off + 10)], p.Wz8);
            dir[off + 10] = p.Yaw;
            dir[off + 11] = unchecked((byte)p.Pitch);
            var nameBytes = Encoding.ASCII.GetBytes(p.Name ?? "");
            var nlen = Math.Min(nameBytes.Length, 15);
            nameBytes.AsSpan(0, nlen).CopyTo(dir[(off + 12)..(off + 12 + nlen)]);
        }

        // Material ramp table at 0x0300: 16 * [topBase, nsWallBase, ewWallBase, undersideBase]
        ReadOnlySpan<byte> matRamps =
        [
            0xD0, // 0 Air (unused)
            0x10, // 1 Grass
            0x20, // 2 Dirt
            0x30, // 3 Stone
            0x40, // 4 Sand
            0x50, // 5 Water
            0x60, // 6 Snow
            0x70, // 7 Wood
            0x80, // 8 Leaves
            0x90, // 9 Brick
            0xA0, // 10 Cobble
            0xB0, // 11 Ore
            0x00, // 12 Bedrock
            0xC0, // 13 Torch
            0xC0, // 14 Planks
            0xF0, // 15 Glass
        ];
        for (var m = 0; m < 16; m++)
        {
            var off = DirMaterialsOffset + m * 4;
            var r = matRamps[m];
            dir[off + 0] = (byte)(r | 0); // top (brightest)
            dir[off + 1] = (byte)(r | 2); // N/S wall
            dir[off + 2] = (byte)(r | 4); // E/W wall
            dir[off + 3] = (byte)(r | 7); // cave roof / underside
        }
        // Grass side walls look earthen-green; torch stays bright!
        dir[DirMaterialsOffset + BlockGrass * 4 + 1] = 0x22;
        dir[DirMaterialsOffset + BlockGrass * 4 + 2] = 0x24;
        dir[DirMaterialsOffset + BlockBedrock * 4 + 0] = 0x02;
        dir[DirMaterialsOffset + BlockBedrock * 4 + 1] = 0x01;
        dir[DirMaterialsOffset + BlockBedrock * 4 + 2] = 0x01;
        dir[DirMaterialsOffset + BlockBedrock * 4 + 3] = 0x01;

        arena.WriteStorePageSlice(DirectoryPage, 0, dir);
    }

    private void ShiftRing(short newCenterCx, short newCenterCz)
    {
        var nextPages = new byte[RingSlots];
        var nextFlags = new byte[RingSlots];
        var nextRevs = new uint[RingSlots];
        Array.Fill(nextPages, UnloadedPage);

        for (var dz = -RingRadius; dz <= RingRadius; dz++)
        {
            for (var dx = -RingRadius; dx <= RingRadius; dx++)
            {
                var cx = (short)(ringCenterCx + dx);
                var cz = (short)(ringCenterCz + dz);
                var oldSlot = (dz + RingRadius) * RingDim + (dx + RingRadius);
                var page = ringPages[oldSlot];
                if (page == UnloadedPage) continue;

                var ndx = cx - newCenterCx;
                var ndz = cz - newCenterCz;
                if (ndx >= -RingRadius && ndx <= RingRadius && ndz >= -RingRadius && ndz <= RingRadius)
                {
                    var newSlot = (ndz + RingRadius) * RingDim + (ndx + RingRadius);
                    nextPages[newSlot] = page;
                    nextFlags[newSlot] = ringFlags[oldSlot];
                    nextRevs[newSlot] = ringRevisions[oldSlot];
                }
            }
        }

        nextPages.CopyTo(ringPages, 0);
        nextFlags.CopyTo(ringFlags, 0);
        nextRevs.CopyTo(ringRevisions, 0);
        ringCenterCx = newCenterCx;
        ringCenterCz = newCenterCz;
    }

    private bool ApplyBlockEditToResidentChunk(QueuedBlockEdit edit)
    {
        if (!storeHeld || !arena.HasStore) return false;
        var cx = (short)FloorDiv16(edit.Wx);
        var cz = (short)FloorDiv16(edit.Wz);
        if (!TryGetRingSlot(cx, cz, out var slot)) return false;
        var page = ringPages[slot];
        if (page == UnloadedPage) return false;

        // If any compute unit still maps this store page, copy-on-write to a free unmapped page first!
        if (isStorePageMapped(page))
        {
            var fresh = AllocateFreePoolPage();
            if (fresh == UnloadedPage) return false;
            var copy = arena.StorePageBytes(page).ToArray();
            arena.WriteStorePage(fresh, copy);
            ringPages[slot] = fresh;
            page = fresh;
        }

        var lx = edit.Wx & 15;
        var lz = edit.Wz & 15;
        var voxelOffset = (lz << 9) | (lx << 5) | edit.Wy;
        arena.WriteStoreByte(page, voxelOffset, edit.NewMat);

        // Recompute column metadata (HeightMap, TopBlock, LightMap, CaveRoof) cleanly.
        var pageBytes = arena.StorePageBytes(page);
        var colBase = (lz << 9) | (lx << 5);
        byte highestY = 0;
        byte topMat = BlockAir;
        for (var y = ChunkHeight - 1; y >= 0; y--)
        {
            var b = pageBytes[colBase + y];
            if (b != BlockAir)
            {
                highestY = (byte)y;
                topMat = b;
                break;
            }
        }
        byte caveRoof = 0xff;
        for (var y = 1; y < highestY; y++)
        {
            if (pageBytes[colBase + y] == BlockAir)
            {
                caveRoof = (byte)y;
                break;
            }
        }
        var colIdx = lz * 16 + lx;
        arena.WriteStoreByte(page, OffsetHeightMap + colIdx, highestY);
        arena.WriteStoreByte(page, OffsetTopBlock + colIdx, topMat);
        arena.WriteStoreByte(page, OffsetCaveRoof + colIdx, caveRoof);
        ringRevisions[slot] = edit.Revision;

        Span<byte> revBytes = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(revBytes, edit.Revision);
        arena.WriteStorePageSlice(page, OffsetChunkHeader + 8, revBytes);
        return true;
    }

    private byte AllocateFreePoolPage()
    {
        Span<bool> inUse = stackalloc bool[PoolPageCount];
        for (var i = 0; i < RingSlots; i++)
        {
            var p = ringPages[i];
            if (p >= PoolFirstPage && p < PoolFirstPage + PoolPageCount)
                inUse[p - PoolFirstPage] = true;
        }
        foreach (var staged in stagedChunks.Values)
        {
            if (staged.StorePage >= PoolFirstPage && staged.StorePage < PoolFirstPage + PoolPageCount)
                inUse[staged.StorePage - PoolFirstPage] = true;
        }
        for (var i = 0; i < PoolPageCount; i++)
        {
            if (inUse[i]) continue;
            var candidate = PoolFirstPage + i;
            if (!isStorePageMapped(candidate)) return (byte)candidate;
        }
        return UnloadedPage;
    }

    private (byte BlockId, byte SurfaceY, byte Resident, byte Light) ReadBlockFromStore(int wx, int wy, int wz)
    {
        if (!arena.HasStore) return (BlockAir, 0, 0, 0);
        var cx = (short)FloorDiv16(wx);
        var cz = (short)FloorDiv16(wz);
        if (!TryGetRingSlot(cx, cz, out var slot)) return (BlockAir, 0, 0, 0);
        var page = ringPages[slot];
        if (page == UnloadedPage) return (BlockAir, 0, 0, 0);

        var lx = wx & 15;
        var lz = wz & 15;
        var pageBytes = arena.StorePageBytes(page);
        var colIdx = lz * 16 + lx;
        var surfaceY = pageBytes[OffsetHeightMap + colIdx];
        var light = pageBytes[OffsetLightMap + colIdx];
        if (wy < 0) return (BlockBedrock, surfaceY, 1, light);
        if (wy >= ChunkHeight) return (BlockAir, surfaceY, 1, light);
        var block = pageBytes[(lz << 9) | (lx << 5) | wy];
        return (block, surfaceY, 1, light);
    }

    private void StageRaycastReply(int wx8, int wy8, int wz8, byte yaw, sbyte pitch, int maxDist)
    {
        // Deterministic integer fixed-point raycast (8.8 scale, yaw 0 = +Z, 64 = +X, pitch > 0 = up).
        var yawRad = yaw * (Math.PI * 2.0 / 256.0);
        var pitchRad = Math.Clamp((int)pitch, -48, 48) * (Math.PI / 128.0);
        var cosP = Math.Cos(pitchRad);
        int dx = (int)Math.Round(Math.Sin(yawRad) * cosP * 256.0);
        int dy = (int)Math.Round(Math.Sin(pitchRad) * 256.0);
        int dz = (int)Math.Round(Math.Cos(yawRad) * cosP * 256.0);

        // Position in 1/256-block fixed point (wx8 is 1/8 block -> << 5).
        int px = wx8 << 5;
        int py = wy8 << 5;
        int pz = wz8 << 5;
        int prevBx = px >> 8;
        int prevBy = py >> 8;
        int prevBz = pz >> 8;

        byte hit = 0, hitMat = 0;
        int hitBx = prevBx, hitBy = prevBy, hitBz = prevBz;
        int placeBx = prevBx, placeBy = prevBy, placeBz = prevBz;

        var steps = maxDist * 8;
        for (var s = 1; s <= steps; s++)
        {
            px += dx >> 3; // step by 1/8 block
            py += dy >> 3;
            pz += dz >> 3;
            var bx = px >> 8;
            var by = py >> 8;
            var bz = pz >> 8;
            if (bx == prevBx && by == prevBy && bz == prevBz) continue;

            var (blk, _, resident, _) = ReadBlockFromStore(bx, by, bz);
            if (resident == 0) break;
            if (blk != BlockAir && blk != BlockWater)
            {
                hit = 1;
                hitMat = blk;
                hitBx = bx; hitBy = by; hitBz = bz;
                placeBx = prevBx; placeBy = prevBy; placeBz = prevBz;
                break;
            }
            prevBx = bx; prevBy = by; prevBz = bz;
        }

        Span<byte> reply = stackalloc byte[14];
        reply[0] = hit;
        reply[1] = hitMat;
        BinaryPrimitives.WriteInt16LittleEndian(reply[2..4], (short)hitBx);
        BinaryPrimitives.WriteInt16LittleEndian(reply[4..6], (short)hitBy);
        BinaryPrimitives.WriteInt16LittleEndian(reply[6..8], (short)hitBz);
        BinaryPrimitives.WriteInt16LittleEndian(reply[8..10], (short)placeBx);
        BinaryPrimitives.WriteInt16LittleEndian(reply[10..12], (short)placeBy);
        BinaryPrimitives.WriteInt16LittleEndian(reply[12..14], (short)placeBz);
        StageReply(reply);
    }

    private void StageInfoReply()
    {
        Span<byte> buf = stackalloc byte[24];
        buf[0] = StatusByte;
        buf[1] = myPlayerId;
        buf[2] = (byte)activePlayers.Length;
        buf[3] = (byte)CountResidentChunks();
        buf[4] = RingRadius;
        BinaryPrimitives.WriteInt16LittleEndian(buf[5..7], ringCenterCx);
        BinaryPrimitives.WriteInt16LittleEndian(buf[7..9], ringCenterCz);
        BinaryPrimitives.WriteUInt32LittleEndian(buf[9..13], worldSeed);
        BinaryPrimitives.WriteInt16LittleEndian(buf[13..15], spawnX8);
        BinaryPrimitives.WriteInt16LittleEndian(buf[15..17], spawnY8);
        BinaryPrimitives.WriteInt16LittleEndian(buf[17..19], spawnZ8);
        BinaryPrimitives.WriteUInt32LittleEndian(buf[19..23], arrivalSeq);
        buf[23] = (byte)(stagedChunks.Count > 0 ? 1 : 0);
        StageReply(buf);
    }

    private void StageAddrReply()
    {
        var bytes = Encoding.ASCII.GetBytes(LocalAddress ?? "");
        var len = Math.Min(bytes.Length, MaxRxBytes - 1);
        rx[0] = (byte)len;
        bytes.AsSpan(0, len).CopyTo(rx.AsSpan(1));
        rxLength = 1 + len;
        rxCursor = 0;
    }

    private void StagePlayersReply()
    {
        var count = Math.Min(activePlayers.Length, MaxPlayers);
        rx[0] = (byte)count;
        var pos = 1;
        for (var i = 0; i < count; i++)
        {
            var p = activePlayers[i];
            rx[pos++] = p.PlayerId;
            rx[pos++] = (byte)(p.PlayerId & 7);
            BinaryPrimitives.WriteInt16LittleEndian(rx.AsSpan(pos, 2), p.Wx8); pos += 2;
            BinaryPrimitives.WriteInt16LittleEndian(rx.AsSpan(pos, 2), p.Wy8); pos += 2;
            BinaryPrimitives.WriteInt16LittleEndian(rx.AsSpan(pos, 2), p.Wz8); pos += 2;
            rx[pos++] = p.Yaw;
            rx[pos++] = unchecked((byte)p.Pitch);
        }
        rxLength = pos;
        rxCursor = 0;
    }

    private void StageDirectoryEntryReply(byte index)
    {
        if (index >= directorySnapshot.Count)
        {
            StageReply([0]);
            return;
        }
        var item = directorySnapshot[index];
        var seedBytes = Encoding.ASCII.GetBytes(item.SeedText ?? "");
        var nameBytes = Encoding.ASCII.GetBytes(item.Name ?? "");
        var addrBytes = Encoding.ASCII.GetBytes(item.Address ?? "");
        var seedLen = Math.Min(seedBytes.Length, 20);
        var nameLen = Math.Min(nameBytes.Length, 20);
        var addrLen = Math.Min(addrBytes.Length, 48);

        var pos = 0;
        rx[pos++] = (byte)(0x01 | (item.IsLocal ? 0x02 : 0));
        rx[pos++] = item.Players;
        rx[pos++] = item.MaxPlayers;
        rx[pos++] = (byte)(item.PingMs & 0xff);
        rx[pos++] = (byte)(item.PingMs >> 8);
        rx[pos++] = (byte)seedLen;
        seedBytes.AsSpan(0, seedLen).CopyTo(rx.AsSpan(pos)); pos += seedLen;
        rx[pos++] = (byte)nameLen;
        nameBytes.AsSpan(0, nameLen).CopyTo(rx.AsSpan(pos)); pos += nameLen;
        rx[pos++] = (byte)addrLen;
        addrBytes.AsSpan(0, addrLen).CopyTo(rx.AsSpan(pos)); pos += addrLen;
        rxLength = pos;
        rxCursor = 0;
    }

    private void StageReply(ReadOnlySpan<byte> data)
    {
        var len = Math.Min(data.Length, MaxRxBytes);
        data[..len].CopyTo(rx);
        rxLength = len;
        rxCursor = 0;
    }

    private bool TryGetRingSlot(short cx, short cz, out int slot)
    {
        var dx = cx - ringCenterCx;
        var dz = cz - ringCenterCz;
        if (dx >= -RingRadius && dx <= RingRadius && dz >= -RingRadius && dz <= RingRadius)
        {
            slot = (dz + RingRadius) * RingDim + (dx + RingRadius);
            return true;
        }
        slot = -1;
        return false;
    }

    private int CountResidentChunks()
    {
        var count = 0;
        for (var i = 0; i < RingSlots; i++)
            if (ringPages[i] != UnloadedPage) count++;
        return count;
    }

    public static int FloorDiv16(int value) => value >= 0 ? value >> 4 : -((-value + 15) >> 4);

    // --- Deterministic Snapshot State ---

    internal ExpansionWorldCardState? CaptureState()
    {
        // Additive: omit when card is at untouched power-on state so pre-existing snapshots remain byte-identical.
        if (!storeHeld && !connected && !hosting && !ringInitialized && frameSeq == 0 && arrivalSeq == 0 &&
            rxLength == 0 && txMode == 0 && activePlayers.Length == 0)
            return null;

        return new ExpansionWorldCardState(
            connected, hosting, streaming, frameSynced, editPending, worldChanged,
            myPlayerId, worldSeed, spawnX8, spawnY8, spawnZ8,
            lastPoseX8, lastPoseY8, lastPoseZ8, lastVelX, lastVelZ, lastYaw, lastPitch,
            ringCenterCx, ringCenterCz, ringInitialized,
            ringPages.ToArray(), ringFlags.ToArray(), ringRevisions.ToArray(),
            frameSeq, arrivalSeq, lastSwappedCount, lastEditsCount,
            activePlayers.ToArray(),
            rx.AsSpan(0, rxLength).ToArray(), rxCursor,
            txCmd, txMode, txExpected, tx.AsSpan(0, txCount).ToArray(), storeHeld);
    }

    internal void AdoptState(ExpansionWorldCardState? state)
    {
        stagedChunks.Clear();
        pendingEdits.Clear();
        pendingPlayers = null;
        directorySnapshot.Clear();

        if (state is null)
        {
            storeHeld = false;
            connected = hosting = streaming = frameSynced = editPending = worldChanged = false;
            myPlayerId = 0xff;
            worldSeed = 0;
            spawnX8 = spawnY8 = spawnZ8 = 0;
            lastPoseX8 = lastPoseY8 = lastPoseZ8 = 0;
            lastVelX = lastVelZ = 0;
            lastYaw = 0;
            lastPitch = 0;
            ringCenterCx = ringCenterCz = 0;
            ringInitialized = false;
            Array.Fill(ringPages, UnloadedPage);
            Array.Clear(ringFlags);
            Array.Clear(ringRevisions);
            frameSeq = arrivalSeq = 0;
            lastSwappedCount = lastEditsCount = 0;
            activePlayers = [];
            rxLength = rxCursor = 0;
            txCmd = txMode = 0;
            txExpected = txCount = 0;
            return;
        }

        if (!state.Valid) throw new ArgumentException("Invalid WorldCard snapshot state.");
        storeHeld = state.StoreHeld;
        connected = state.Connected;
        hosting = state.Hosting;
        streaming = state.Streaming;
        frameSynced = state.FrameSynced;
        editPending = state.EditPending;
        worldChanged = state.WorldChanged;
        myPlayerId = state.MyPlayerId;
        worldSeed = state.WorldSeed;
        spawnX8 = state.SpawnX8;
        spawnY8 = state.SpawnY8;
        spawnZ8 = state.SpawnZ8;
        lastPoseX8 = state.LastPoseX8;
        lastPoseY8 = state.LastPoseY8;
        lastPoseZ8 = state.LastPoseZ8;
        lastVelX = state.LastVelX;
        lastVelZ = state.LastVelZ;
        lastYaw = state.LastYaw;
        lastPitch = state.LastPitch;
        ringCenterCx = state.RingCenterCx;
        ringCenterCz = state.RingCenterCz;
        ringInitialized = state.RingInitialized;
        state.RingPages.CopyTo(ringPages, 0);
        state.RingFlags.CopyTo(ringFlags, 0);
        state.RingRevisions.CopyTo(ringRevisions, 0);
        frameSeq = state.FrameSeq;
        arrivalSeq = state.ArrivalSeq;
        lastSwappedCount = state.LastSwappedCount;
        lastEditsCount = state.LastEditsCount;
        activePlayers = state.Players.ToArray();
        Array.Clear(rx);
        state.Rx.CopyTo(rx, 0);
        rxLength = state.Rx.Length;
        rxCursor = state.RxCursor;
        txCmd = state.TxCmd;
        txMode = state.TxMode;
        txExpected = state.TxExpected;
        Array.Clear(tx);
        state.Tx.CopyTo(tx, 0);
        txCount = state.Tx.Length;
    }
}

public sealed record WorldPoseReport(
    short Wx8, short Wy8, short Wz8, sbyte Vx, sbyte Vz, byte Yaw, sbyte Pitch, short CenterCx, short CenterCz);

public sealed record WorldRemotePlayer(byte PlayerId, string Name, short Wx8, short Wy8, short Wz8, byte Yaw, sbyte Pitch);

public sealed record WorldDirectoryItem(
    string SeedText, string Name, string Address, byte Players, byte MaxPlayers, ushort PingMs, bool IsLocal);

internal sealed record ExpansionWorldCardState(
    bool Connected, bool Hosting, bool Streaming, bool FrameSynced, bool EditPending, bool WorldChanged,
    byte MyPlayerId, uint WorldSeed, short SpawnX8, short SpawnY8, short SpawnZ8,
    short LastPoseX8, short LastPoseY8, short LastPoseZ8, sbyte LastVelX, sbyte LastVelZ, byte LastYaw, sbyte LastPitch,
    short RingCenterCx, short RingCenterCz, bool RingInitialized,
    byte[] RingPages, byte[] RingFlags, uint[] RingRevisions,
    uint FrameSeq, uint ArrivalSeq, ushort LastSwappedCount, ushort LastEditsCount,
    WorldRemotePlayer[] Players,
    byte[] Rx, int RxCursor,
    byte TxCmd, byte TxMode, int TxExpected, byte[] Tx, bool StoreHeld = false)
{
    internal bool Valid =>
        RingPages is { Length: ExpansionWorldCard.RingSlots } &&
        RingFlags is { Length: ExpansionWorldCard.RingSlots } &&
        RingRevisions is { Length: ExpansionWorldCard.RingSlots } &&
        RingPages.All(p => p == ExpansionWorldCard.UnloadedPage || (p >= ExpansionWorldCard.PoolFirstPage && p < ExpansionWorldCard.PoolFirstPage + ExpansionWorldCard.PoolPageCount)) &&
        Players is not null && Players.Length <= ExpansionWorldCard.MaxPlayers && Players.All(p => p is not null) &&
        Rx is not null && Rx.Length <= ExpansionWorldCard.MaxRxBytes &&
        RxCursor >= 0 && RxCursor <= Rx.Length &&
        Tx is not null && TxFits;

    /// <summary>The command being collected and its bytes so far: none when idle; HOST or JOIN waiting for the length;
    /// HOST or JOIN collecting 1..64 bytes, or a fixed-payload command its exact count, fewer so far. A peer's snapshot
    /// must not make CommitTx read past a short payload.</summary>
    private bool TxFits => TxMode switch
    {
        0 => Tx.Length <= ExpansionWorldCard.MaxTxBytes,
        1 => (TxCmd is ExpansionWorldCard.CmdHost or ExpansionWorldCard.CmdJoin) && Tx.Length == 0,
        2 => (TxCmd is ExpansionWorldCard.CmdHost or ExpansionWorldCard.CmdJoin
                ? TxExpected is >= 1 and <= ExpansionWorldCard.MaxTxBytes
                : TxExpected == ExpansionWorldCard.FixedTxBytes(TxCmd) && TxExpected > 0) &&
             Tx.Length < TxExpected,
        _ => false,
    };
}
