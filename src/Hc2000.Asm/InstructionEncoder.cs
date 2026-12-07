using System.Text.RegularExpressions;
using Hc2000.Z80;

namespace Hc2000.Asm;

/// <summary>Matches source operands to the core's catalog; never defines instruction encodings.</summary>
internal sealed class InstructionEncoder
{
    public CpuArchitecture Architecture { get; }
    private readonly Dictionary<string, OpcodeEntry[]> byMnemonic;
    private readonly HashSet<string> registers;

    public InstructionEncoder() : this(CpuArchitecture.Z80) { }

    public InstructionEncoder(CpuArchitecture architecture)
    {
        Architecture = architecture;
        registers = new HashSet<string>("A B C D E H L F AF AF' BC DE HL SP IX IY IXH IXL IYH IYL I R NZ Z NC PO PE P M".Split(' '), StringComparer.OrdinalIgnoreCase);
        if (architecture == CpuArchitecture.Ez80) registers.Add("MB");
        byMnemonic = new Opcodes(architecture).Entries.Where(e => e.CanonicalForAssembly)
            .GroupBy(e => e.Pattern.Split(' ')[0], StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.OrderBy(e => e.Operands.Count).ThenBy(e => e.Length).ToArray(), StringComparer.OrdinalIgnoreCase);
    }

    public bool HasMnemonic(string mnemonic)
    {
        if (byMnemonic.ContainsKey(mnemonic)) return true;
        if (Architecture == CpuArchitecture.Ez80 && TrySplitEz80Suffix(mnemonic, out var baseMnemonic, out _, out _))
            return byMnemonic.ContainsKey(baseMnemonic);
        return false;
    }

    private static bool TrySplitEz80Suffix(string mnemonic, out string baseMnemonic, out byte prefixByte, out bool ilMode)
    {
        var dot = mnemonic.IndexOf('.');
        if (dot <= 0) { baseMnemonic = mnemonic; prefixByte = 0; ilMode = false; return false; }
        baseMnemonic = mnemonic[..dot];
        var suffix = mnemonic[(dot + 1)..].ToUpperInvariant();
        switch (suffix)
        {
            case "SIS": prefixByte = 0x40; ilMode = false; return true;
            case "LIS": prefixByte = 0x49; ilMode = false; return true;
            case "SIL": prefixByte = 0x52; ilMode = true; return true;
            case "LIL": prefixByte = 0x5B; ilMode = true; return true;
            case "S":
                prefixByte = 0x40; ilMode = false; return true;
            case "IS":
                prefixByte = 0x40; ilMode = false; return true;
            case "IL":
                prefixByte = 0x52; ilMode = true; return true;
            case "L":
                if (baseMnemonic.Equals("CALL", StringComparison.OrdinalIgnoreCase) ||
                    baseMnemonic.Equals("JP", StringComparison.OrdinalIgnoreCase) ||
                    baseMnemonic.Equals("RST", StringComparison.OrdinalIgnoreCase))
                { prefixByte = 0x5B; ilMode = true; }
                else
                { prefixByte = 0x49; ilMode = false; }
                return true;
            default:
                prefixByte = 0; ilMode = false; return false;
        }
    }

    public byte[] Encode(string mnemonic, string[] operands, Func<string, int> evaluate, int address, bool strict, bool adlMode = false)
    {
        byte? ez80Prefix = null;
        var effectiveIl = Architecture == CpuArchitecture.Ez80 && adlMode;
        var lookupMnemonic = mnemonic;
        if (Architecture == CpuArchitecture.Ez80 && TrySplitEz80Suffix(mnemonic, out var baseMnem, out var pfx, out var suffixIl))
        {
            lookupMnemonic = baseMnem;
            ez80Prefix = pfx;
            effectiveIl = suffixIl;
        }
        if (!byMnemonic.TryGetValue(lookupMnemonic, out var entries)) throw new FormatException($"Unknown instruction '{mnemonic}'.");
        foreach (var entry in entries)
        {
            var space = entry.Pattern.IndexOf(' ');
            var patterns = space < 0 ? [] : Assembler.SplitArguments(entry.Pattern[(space + 1)..]);
            if (patterns.Length != operands.Length) continue;
            var captured = new Dictionary<string, string>();
            var matched = true;
            for (var i = 0; i < operands.Length && matched; i++)
                matched = Match(patterns[i], operands[i], entry, evaluate, captured);
            if (!matched) continue;
            var expandWordTo24 = Architecture == CpuArchitecture.Ez80 && effectiveIl && entry.Operands.Any(s => s.Kind == OperandKind.WordLE);
            var prefixLen = ez80Prefix.HasValue ? 1 : 0;
            var emittedLength = entry.Length + prefixLen + (expandWordTo24 ? 1 : 0);
            var bytes = new byte[emittedLength];
            if (ez80Prefix.HasValue) bytes[0] = ez80Prefix.Value;
            for (var bi = 0; bi < entry.Encoding.Count; bi++) bytes[prefixLen + bi] = entry.Encoding[bi];
            foreach (var slot in entry.Operands)
            {
                var value = evaluate(captured[slot.PatternToken]);
                if (slot.Kind == OperandKind.Relative)
                {
                    if (Architecture == CpuArchitecture.Ez80 && adlMode)
                        value = value - (address + emittedLength);
                    else
                        value = ((value - (address + emittedLength) + 32768) & 65535) - 32768;
                }
                if (strict)
                {
                    if (slot.Kind == OperandKind.Byte && value is < -128 or > 255)
                        throw new FormatException($"Byte operand {value} outside -128..255.");
                    if (slot.Kind is OperandKind.Displacement or OperandKind.Relative && value is < -128 or > 127)
                        throw new FormatException(slot.Kind == OperandKind.Relative
                            ? $"Relative jump out of range ({value}; expected -128..127)."
                            : $"Indexed displacement {value} outside -128..127.");
                }
                var dst = prefixLen + slot.ByteOffset;
                bytes[dst] = unchecked((byte)value);
                if (slot.Kind == OperandKind.WordLE)
                {
                    bytes[dst + 1] = unchecked((byte)(value >> 8));
                    if (expandWordTo24) bytes[dst + 2] = unchecked((byte)(value >> 16));
                }
            }
            return bytes;
        }
        throw new FormatException($"Invalid operands for {mnemonic}: {string.Join(',', operands)}.");
    }

    private bool Match(string pattern, string operand, OpcodeEntry entry, Func<string, int> evaluate, Dictionary<string, string> captured)
    {
        // Whitespace is insignificant outside quoted character constants.
        var text = Regex.Replace(operand, @"\s+(?=(?:[^']*'[^']*')*[^']*$)", "");
        foreach (var slot in entry.Operands)
        {
            var position = pattern.IndexOf(slot.PatternToken, StringComparison.Ordinal);
            if (position < 0) continue;
            var prefix = pattern[..position];
            var suffix = pattern[(position + slot.PatternToken.Length)..];
            if (slot.Kind == OperandKind.Displacement) prefix = prefix.TrimEnd('+');
            if (!text.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) || !text.EndsWith(suffix, StringComparison.OrdinalIgnoreCase) || text.Length < prefix.Length + suffix.Length) return false;
            var expression = text.Substring(prefix.Length, text.Length - prefix.Length - suffix.Length);
            if (slot.Kind == OperandKind.Displacement)
            {
                if (expression.Length == 0) expression = "0";
                else if (expression[0] is not '+' and not '-') return false;
            }
            else
            {
                if (expression.Length == 0 || registers.Contains(expression)) return false;
                if (prefix == "(" && Regex.IsMatch(expression, @"^(IX|IY)[+-]", RegexOptions.IgnoreCase)) return false;
                // Bare byte slots must not swallow an indirect-memory operand.
                if (prefix.Length == 0 && expression.StartsWith('(') && expression.EndsWith(')')) return false;
            }
            captured[slot.PatternToken] = expression;
            return true;
        }
        if (string.Equals(pattern, text, StringComparison.OrdinalIgnoreCase)) return true;
        // Concrete bit/IM/RST selectors accept any equivalent constant expression.
        if (pattern.Length > 0 && char.IsDigit(pattern[0]) && !registers.Contains(text))
            return evaluate(operand) == Expressions.Evaluate(pattern, _ => throw new FormatException("Invalid catalog selector."));
        return false;
    }
}
