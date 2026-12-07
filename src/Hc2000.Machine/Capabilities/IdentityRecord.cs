using Hc2000.Machine.Io;
using Hc2000.Machine.Memory;

namespace Hc2000.Machine.Capabilities;

/// <summary>The machine identity record, decision hc2000-machine-identity-bank-v1 (doc contract v2): sixteen read-only
/// bytes a guest reads with IN A,(C), byte n at port 0x609D + 0x100*n (0x609D..0x6F9D). Every extended profile
/// answers it; the faithful hc2000-v1 and hc2000-v2 never get the mapping and read 0xFF there. The 0x..9D family is
/// also safe on a COBRA, which decodes the low byte only and reads its 8255 port B there.
/// <para>Record v1: 0-3 'H','C','2','K'; 4 layout version 1; 5 model id (1 HC2000); 6 revision code (1 HC2000
/// extended v1); 7-10 capability bits 0-31, low byte first (<see cref="Bits"/>, each one a
/// <see cref="CapabilityCatalog"/> row); 11 HDD drive count (C: to F:); 12 paged RAM beyond the 64K map as log2
/// bytes, 0 for none; 13-14 M: drive size in 1024-byte blocks, low byte first; 15 the low byte of the sum of bytes
/// 0-14. A reader trusts the record only when the four signature bytes and the checksum match.</para></summary>
public sealed class IdentityRecord : IPortDevice
{
    public const ushort FirstPort = 0x609d;
    public const ushort PortMask = 0xf0ff;
    public const byte LayoutVersion = 1;
    public const byte ModelHc2000 = 1;
    public const byte RevisionHc2000ExtendedV1 = 1;
    /// <summary>Capability bit 28: the main CPU is a Zilog Z180 (HD64180).</summary>
    public const int CpuZ180Bit = 28;
    /// <summary>Capability bit 29: the main CPU is a Zilog eZ80 (24-bit ADL).</summary>
    public const int CpuEz80Bit = 29;

    /// <summary>Capability bit n is set when the catalog row has the value (null: when the row is present at all).
    /// The X0 mailbox and the fixed sixteen compute units come with the side Z80s, so their bits follow that row;
    /// X1 is the text overlay; X5 is the driver roster, which the catalog lists for the X5 profile only.</summary>
    public static IReadOnlyList<(int Bit, string Name, string Row, string? Value)> Bits { get; } =
    [
        (0, "hdd", "hdd", "true"),
        (1, "paged-ram", "memory", "paged"),
        (2, "m-drive", "m-view", "true"),
        (3, "tape", "tape-control", "true"),
        (4, "cpnet", "c-net", "true"),
        (5, "x0", "side-z80", "16"),
        (6, "x1", "text-overlay", "true"),
        (7, "x2", "x2-vga", "true"),
        (8, "x3", "x3-sound", "true"),
        (9, "x4", "x4-math", "true"),
        (10, "x5", "driver-z80", null),
        (11, "side-z80", "side-z80", "16"),
        (12, "expansion-fixed-16", "side-z80", "16"),
        (13, "ram-banks", "memory", "banks"),
        (14, "blockport", "block-disk", "true"),
        (15, "x6", "x6-net", "true"),
        // hc2000-3d-engine (doc spec-hardware): the X2 card raises the row's frame-shown source (0xA0) when a
        // Presented frame reaches the screen; the controller takes MAIL SEND SET (op 20), one mail to a set of the
        // sixteen compute units. They come with the card and with the side Z80s.
        (16, "x2-shown", "x2-vga", "true"),
        (17, "mail-set", "side-z80", "16"),
        (18, "unit-math", "side-z80", "16"),
        // and the level store (256 pages every compute unit may show in a slot, read-only; STORE WRITE/READ, ops 21/22)
        (19, "unit-memory", "side-z80", "16"),
        // hc2000-mouse: the mouse on the expansion row, fitted wherever the row is (the side Z80s' row). Bits 16-19
        // are the 3D engine's hardware (hc2000-3d-engine: frame-shown, MAIL SEND SET, the units' math port, the level
        // store), agreed between the two lines of work; the mouse takes the next one.
        (20, "mouse", "side-z80", "16"),
        // hc2000-3d-engine step 9 (doc spec-hardware): the X2's span engine, DrawSpans (opcode 13): it fills textured,
        // lit spans from the render units' span programs into its frame; it comes with the card.
        (21, "x2-spans", "x2-vga", "true"),
        // hc2000-3d-engine step 10 (doc spec-sharing): STORE GATHER (op 23): between two rounds of a frame the
        // controller copies a table the compute units shared out round-robin from their own memory into the level store.
        (22, "unit-gather", "side-z80", "16"),
        // hc2000-3d-engine step 12 (doc spec-hardware): each unit's cycle counter, the T-states its own Z80 has run since
        // a point it sets (low byte 0xx11011), so a program can size its work by what it measured.
        (23, "unit-cycles", "side-z80", "16"),
        // hc2000-mouse-cursor-driver: the X2's pointer, laid over its output and following the mouse. The pointer takes the
        // bit after the 3D engine's 21-23.
        (24, "x2-cursor", "x2-vga", "true"),
        // hc2000-game-link: the game link on the expansion row takes bit 25.
        (25, "game-link", "side-z80", "16"),
        // hc2000-display-polish: X2 Mode 5 polished ULA (once-per-frame ULA DMA copy drawn polished at 1280x960).
        (26, "x2-polished-ula", "x2-vga", "true"),
        // hc2000-open-world: the world card on the expansion row (host-side DMA streaming into level store) takes bit 27.
        (27, "world-card", "side-z80", "16")
    ];

    private readonly byte[] bytes;

    private IdentityRecord(byte[] bytes) => this.bytes = bytes;

    /// <summary>The sixteen bytes in port order.</summary>
    public ReadOnlySpan<byte> Bytes => bytes;

    /// <summary>The record a composed machine answers, or null for a faithful profile. X2, X3 and X4 are composition
    /// choices, not profile fields, so the caller names the cards it fitted. Bit 15 is the X6 network card
    /// (decision hc2000-x6-net-device-v1).</summary>
    public static IdentityRecord? FromProfile(MachineProfile profile, bool x2 = false, bool x3 = false, bool x4 = false, bool x6 = false)
    {
        ArgumentNullException.ThrowIfNull(profile);
        if (profile.Name is "hc2000-v1" or "hc2000-v2") return null;
        // These profiles report the same HDD hardware; their ROM identities are not interchangeable at launch.
        // The CP/M 3 workstation is the full workstation's hardware with another ROM map.
        var name = profile.Name is "hc2000-v2-hdd-guest-v1" or "hc2000-v2-hdd-cpm3-v1" ? "hc2000-v2-hdd-v1"
            : MachineProfile.IsFullWorkstation(profile.Name) ? MachineProfile.FullWorkstationName : profile.Name;
        var set = CapabilityCatalog.FromProfile(name, profile.Video.TextOverlay, profile.CpuTurboMultiplier,
            profile.ExpansionDriverCount, x2, x3, x4, x6)
            ?? throw new ArgumentException($"{profile.Name} has no capability catalog entry.", nameof(profile));
        // The CP/M 3 CP/NET workstation (hc2000-cpm3-cpnet) adds the CP/NET card to the workstation's row.
        if (profile.CpNet) set = set.With("c-net", "true");
        var capabilities = 0u;
        foreach (var (bit, _, row, value) in Bits)
            if (value is null ? set.Has(row) : set.Get(row) == value)
                capabilities |= 1u << bit;
        if (profile.MainCpuArchitecture == Z80.CpuArchitecture.Z180)
            capabilities |= 1u << CpuZ180Bit;
        else if (profile.MainCpuArchitecture == Z80.CpuArchitecture.Ez80)
            capabilities |= 1u << CpuEz80Bit;
        var memory = set.Get("memory");
        var extraBytes = memory == "paged" ? (long)PagedRamPolicy.ExtraBytes
            : memory == "banks" ? (long)BankPolicy.BankCount * BankPolicy.BankBytes : 0;
        var mBytes = set.Get("m-view") != "true" ? 0
            : long.Parse(set.Get("m-drive-bytes") ?? "4194304", System.Globalization.CultureInfo.InvariantCulture);
        var record = new byte[16];
        "HC2K"u8.CopyTo(record);
        record[4] = LayoutVersion;
        record[5] = ModelHc2000;
        record[6] = RevisionHc2000ExtendedV1;
        for (var i = 0; i < 4; i++) record[7 + i] = (byte)(capabilities >> (8 * i));
        record[11] = (byte)(set.Get("hdd") == "true" ? 4 : 0);
        record[12] = (byte)(extraBytes == 0 ? 0 : System.Numerics.BitOperations.Log2((ulong)extraBytes));
        record[13] = (byte)(mBytes / 1024);
        record[14] = (byte)(mBytes / 1024 >> 8);
        var sum = 0;
        for (var i = 0; i < 15; i++) sum += record[i];
        record[15] = (byte)sum;
        return new(record);
    }

    /// <summary>The one mapping extended profiles add: read-only, 0x609D..0x6F9D.</summary>
    public PortMapping Mapping() => new(FirstPort, PortMask, this, PortAccess.Read);

    public byte Read(ushort port, long masterTick) => bytes[(port >> 8) - 0x60];

    public void Write(ushort port, byte value, long masterTick) { }
}
