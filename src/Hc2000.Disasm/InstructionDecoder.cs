using Hc2000.Z80;

namespace Hc2000.Disasm;

internal sealed record DecodedInstruction(
    int Offset,
    int Address,
    int Length,
    OpcodeEntry? Entry,
    int ExtraPrefixes,
    bool Exact,
    string? Ez80Suffix = null,
    bool LongWordOperand = false)
{
    public int OperandOffset(OperandSlot slot) => Offset + ExtraPrefixes + slot.ByteOffset;
}

/// <summary>Prefix stream selection only; encoding definitions remain in Hc2000.Z80.Opcodes.</summary>
internal sealed class InstructionDecoder(Opcodes catalog, bool adlMode = false)
{
    public CpuArchitecture Architecture => catalog.Architecture;
    public bool AdlMode => adlMode;

    public DecodedInstruction Decode(byte[] bytes, int offset, int address, int available)
    {
        var end = Math.Min(bytes.Length, offset + available);
        var cursor = offset;
        var index = (byte)0;
        var prefixes = 0;
        string? ez80Suffix = null;
        var effectiveIl = catalog.Architecture == CpuArchitecture.Ez80 && adlMode;
        var ez80PrefixBytes = 0;

        if (catalog.Architecture == CpuArchitecture.Ez80 && cursor < end && bytes[cursor] is 0x40 or 0x49 or 0x52 or 0x5B)
        {
            var pfx = bytes[cursor++];
            ez80PrefixBytes = 1;
            ez80Suffix = pfx switch { 0x40 => ".SIS", 0x49 => ".LIS", 0x52 => ".SIL", _ => ".LIL" };
            effectiveIl = pfx is 0x52 or 0x5B;
            if (cursor == end) return new(offset, address, end - offset, null, 0, false);
        }

        while (cursor < end && bytes[cursor] is 0xdd or 0xfd) { index = bytes[cursor++]; prefixes++; }
        if (cursor == end) return new(offset, address, end - offset, null, 0, false);
        var opcode = bytes[cursor++]; var family = PrefixFamily.Base; var extra = prefixes + ez80PrefixBytes;
        if (opcode == 0xcb)
        {
            if (index != 0)
            {
                family = index == 0xdd ? PrefixFamily.DDCB : PrefixFamily.FDCB;
                if (cursor + 1 >= end) return new(offset, address, end - offset, null, 0, false);
                cursor++; extra = prefixes - 1 + ez80PrefixBytes; // indexed CB displacement precedes opcode
            }
            else family = PrefixFamily.CB;
            if (cursor == end) return new(offset, address, end - offset, null, 0, false);
            opcode = bytes[cursor++];
        }
        else if (opcode == 0xed)
        {
            family = PrefixFamily.ED; // DD/FD are ignored before ED
            if (cursor == end) return new(offset, address, end - offset, null, 0, false);
            opcode = bytes[cursor++];
        }
        else if (index != 0) { family = index == 0xdd ? PrefixFamily.DD : PrefixFamily.FD; extra = prefixes - 1 + ez80PrefixBytes; }
        if (!catalog.TryGet(new(family, opcode), out var entry) || entry is null)
            return new(offset, address, cursor - offset, null, 0, false);
        var longWord = catalog.Architecture == CpuArchitecture.Ez80 && effectiveIl && entry.Operands.Any(s => s.Kind == OperandKind.WordLE);
        var length = entry.Length + extra + (longWord ? 1 : 0);
        if (offset + length > end) return new(offset, address, end - offset, null, 0, false);
        var redundantPrefixes = extra - ez80PrefixBytes;
        return new(offset, address, length, entry, extra, redundantPrefixes == 0 && entry.CanonicalForAssembly, ez80Suffix, longWord);
    }
}
