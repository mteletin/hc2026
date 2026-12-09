using System.Buffers.Binary;

namespace Hc2000.Asm;

/// <summary>Prepares the opt-in CP/M 3 reset media with the linked system, pinned CCP, and dated directory support.</summary>
/// <summary>A file for <see cref="Cpm3BootVolume.Build"/>'s <c>files</c>: its 8.3 name, bytes, user area, and whether it is
/// a system file.</summary>
public sealed record Cpm3VolumeFile(string Name, byte[] Bytes, int User, bool System = false);

public static class Cpm3BootVolume
{
    private const int BlockSize = 0x4000;

    /// <param name="deviceCom">DRI's DEVICE.COM, which assigns the BIOS's character devices; left off when empty.</param>
    /// <param name="extras">More user-0 files, each of at most one block, in the next directory entries and blocks
    /// (the CP/NET programs for CP/M 3 on the shipped C:).</param>
    /// <param name="systemDir">Mark CCP.COM, LST.COM and the extras system files (t2'), which CP/M 3's BDOS opens from
    /// user 0 in every user area: on CP/M 3.9 a warm boot in any folder loads the shell (CCP.COM), the shell runs
    /// LST.COM for DIR with options (DIR [FULL]), and the extras run from any folder.</param>
    /// <param name="files">More files after the extras, each in its own user area (CP/M 3.9's folders: 1 /bin, 5 /sbin)
    /// and of any size: each 128K (eight blocks) of it in a directory entry of its own, a system file where asked.</param>
    public static byte[] Build(ReadOnlySpan<byte> system, ReadOnlySpan<byte> ccp, ReadOnlySpan<byte> dirCom,
        ReadOnlySpan<byte> deviceCom = default, IReadOnlyList<(string Name, byte[] Bytes)>? extras = null,
        bool systemDir = false, IReadOnlyList<Cpm3VolumeFile>? files = null)
    {
        if (deviceCom.Length > BlockSize)
            throw new ArgumentException("Expected a DEVICE.COM of at most one block.", nameof(deviceCom));
        if (system.Length != 0x10000) throw new ArgumentException("Expected CPM3-RAM.BIN.", nameof(system));
        if (ccp.IsEmpty || ccp.Length > BlockSize || ccp.Length % 128 != 0)
            throw new ArgumentException("Expected a record-aligned CCP.COM of at most one block.", nameof(ccp));
        if (dirCom.IsEmpty || dirCom.Length > BlockSize || dirCom.Length % 128 != 0)
            throw new ArgumentException("Expected a record-aligned DIR.COM of at most one block.", nameof(dirCom));
        var volume = new byte[8 * 1024 * 1024];
        volume.AsSpan(0, BlockSize).Fill(0xe5);
        for (var slot = 3; slot < BlockSize / 32; slot += 4)
        {
            var sfcb = volume.AsSpan(slot * 32, 32);
            sfcb.Clear();
            sfcb[0] = 0x21;
        }
        var label = volume.AsSpan(0, 32);
        label.Clear();
        label[0] = 0x20;
        "HC2000CPM3 "u8.CopyTo(label[1..]);
        label[12] = 0x31; // Enable creation and update stamps, with a valid label.
        var payload = volume.AsSpan(BlockSize, 3 * BlockSize);
        "HC2KCPM3"u8.CopyTo(payload);
        BinaryPrimitives.WriteUInt16LittleEndian(payload[8..], 1);
        BinaryPrimitives.WriteUInt16LittleEndian(payload[10..], 2);
        BinaryPrimitives.WriteUInt32LittleEndian(payload[12..], 0x6660);
        BinaryPrimitives.WriteUInt16LittleEndian(payload[16..], Checksum(payload[..16]));
        ReadOnlySpan<byte> table = [0x00, 0x78, 0x00, 0x63, 0xa0, 0xdb, 0x60, 0x03];
        table.CopyTo(payload[0x40..]);
        system[0x7800..0xdb00].CopyTo(payload[0x4000..]);
        system[0xdba0..0xdf00].CopyTo(payload[0xa300..]);
        BinaryPrimitives.WriteUInt16LittleEndian(payload[18..], Checksum(payload[0x4000..0xa660]));
        // One physical extent (EXM=7), ending in logical extent 2 with 128 records.
        Entry(volume.AsSpan(32, 32), "CPM3IMG 000"u8, 2, 128, [1, 2, 3]);
        Entry(volume.AsSpan(64, 32), "CCP     COM"u8, 0, (byte)(ccp.Length / 128), [4]);
        ccp.CopyTo(volume.AsSpan(4 * BlockSize));
        // Run the unmodified DRI DIR.COM as LST, avoiding the CCP built-in DIR.
        Entry(volume.AsSpan(4 * 32, 32), "LST     COM"u8, 0, (byte)(dirCom.Length / 128), [5]);
        if (systemDir)
        {
            volume[2 * 32 + 10] |= 0x80;
            volume[4 * 32 + 10] |= 0x80;
        }
        dirCom.CopyTo(volume.AsSpan(5 * BlockSize));
        if (!deviceCom.IsEmpty)
        {
            // Whole records, the last padded with ^Z as CP/M stores a file.
            var records = (deviceCom.Length + 127) / 128;
            Entry(volume.AsSpan(5 * 32, 32), "DEVICE  COM"u8, 0, (byte)records, [6]);
            volume.AsSpan(6 * BlockSize, records * 128).Fill(0x1a);
            deviceCom.CopyTo(volume.AsSpan(6 * BlockSize));
        }
        // Directory entries from 6 on, past every fourth (the SFCBs), and blocks from 7 on.
        var extraSlot = 6;
        var extraBlock = 7;
        foreach (var (name, bytes) in extras ?? [])
        {
            if (bytes.Length == 0 || bytes.Length > BlockSize)
                throw new ArgumentException($"Expected {name} of one block at most.", nameof(extras));
            if (extraSlot % 4 == 3) extraSlot++;
            var records = (bytes.Length + 127) / 128;
            Entry(volume.AsSpan(extraSlot * 32, 32), FcbName(name), 0, (byte)records, [(ushort)extraBlock]);
            if (systemDir) volume[extraSlot * 32 + 10] |= 0x80;
            volume.AsSpan(extraBlock * BlockSize, records * 128).Fill(0x1a);
            bytes.CopyTo(volume.AsSpan(extraBlock * BlockSize));
            extraSlot++;
            extraBlock++;
        }
        PutFiles(volume, ref extraSlot, ref extraBlock, files ?? []);
        return volume;
    }

    /// <summary>A data volume for C:-F: on the same DPB as the bootable C: (16 KiB blocks, one directory block, every
    /// fourth entry an SFCB, a label with stamps on): no system, the files from block 1, each in its user area and of any
    /// size as in <see cref="Build"/> (CP/M 3.9's D:, the documents and the house library).</summary>
    public static byte[] BuildData(string label, IReadOnlyList<Cpm3VolumeFile> files)
    {
        ArgumentNullException.ThrowIfNull(label);
        ArgumentNullException.ThrowIfNull(files);
        if (label.Length is 0 or > 11 || label.Any(c => c is < ' ' or > '~'))
            throw new ArgumentException("Expected a label of 1-11 printable characters.", nameof(label));
        var volume = new byte[8 * 1024 * 1024];
        volume.AsSpan(0, BlockSize).Fill(0xe5);
        for (var slot = 3; slot < BlockSize / 32; slot += 4)
        {
            var sfcb = volume.AsSpan(slot * 32, 32);
            sfcb.Clear();
            sfcb[0] = 0x21;
        }
        var entry = volume.AsSpan(0, 32);
        entry.Clear();
        entry[0] = 0x20;
        System.Text.Encoding.ASCII.GetBytes(label.ToUpperInvariant().PadRight(11)).CopyTo(entry[1..]);
        entry[12] = 0x31;
        var slotAt = 1;
        var blockAt = 1;
        PutFiles(volume, ref slotAt, ref blockAt, files);
        return volume;
    }

    private static void PutFiles(byte[] volume, ref int extraSlot, ref int extraBlock, IReadOnlyList<Cpm3VolumeFile> files)
    {
        foreach (var file in files)
        {
            if (file.User is < 0 or > 15) throw new ArgumentException($"{file.Name}: user {file.User} is not 0-15.", nameof(files));
            if (file.Bytes.Length == 0) throw new ArgumentException($"{file.Name} is empty.", nameof(files));
            var records = (file.Bytes.Length + 127) / 128;
            var blocks = (records * 128 + BlockSize - 1) / BlockSize;
            if ((extraBlock + blocks) * BlockSize > volume.Length) throw new ArgumentException("The volume is full.", nameof(files));
            volume.AsSpan(extraBlock * BlockSize, records * 128).Fill(0x1a);
            file.Bytes.CopyTo(volume.AsSpan(extraBlock * BlockSize));
            // A directory entry (EXM=7) per eight blocks: its last logical extent (EX, the high bits in S2), and that
            // extent's records.
            for (var first = 0; first < records; first += 8 * BlockSize / 128)
            {
                if (extraSlot % 4 == 3) extraSlot++;
                if (extraSlot >= BlockSize / 32) throw new ArgumentException("The directory is full.", nameof(files));
                var held = Math.Min(records - first, 8 * BlockSize / 128);
                var extent = (first + held - 1) / 128;
                var pointers = new ushort[(held * 128 + BlockSize - 1) / BlockSize];
                for (var i = 0; i < pointers.Length; i++) pointers[i] = (ushort)(extraBlock + first * 128 / BlockSize + i);
                var entry = volume.AsSpan(extraSlot * 32, 32);
                Entry(entry, FcbName(file.Name), (byte)(extent & 0x1F), (byte)(first + held - extent * 128), pointers);
                entry[14] = (byte)(extent >> 5);
                entry[0] = (byte)file.User;
                if (file.System) entry[10] |= 0x80;
                extraSlot++;
            }
            extraBlock += blocks;
        }
    }

    private static byte[] FcbName(string name)
    {
        var dot = name.IndexOf('.');
        var stem = dot < 0 ? name : name[..dot];
        var type = dot < 0 ? "" : name[(dot + 1)..];
        if (stem.Length is 0 or > 8 || type.Length > 3)
            throw new ArgumentException($"{name} is not an 8.3 name.", nameof(name));
        return System.Text.Encoding.ASCII.GetBytes(stem.ToUpperInvariant().PadRight(8) + type.ToUpperInvariant().PadRight(3));
    }

    private static void Entry(Span<byte> entry, ReadOnlySpan<byte> name, byte extent, byte records, ReadOnlySpan<ushort> blocks)
    {
        entry.Clear();
        name.CopyTo(entry[1..]);
        entry[12] = extent;
        entry[15] = records;
        for (var i = 0; i < blocks.Length; i++)
            BinaryPrimitives.WriteUInt16LittleEndian(entry[(16 + i * 2)..], blocks[i]);
    }

    private static ushort Checksum(ReadOnlySpan<byte> bytes)
    {
        byte first = 0, second = 0;
        foreach (var value in bytes)
        {
            first = unchecked((byte)(first + value));
            second = unchecked((byte)(second + first));
        }
        return (ushort)(first | (second << 8));
    }
}
