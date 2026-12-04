using System.Text.RegularExpressions;

namespace Hc2000.App.Network.Agent;

/// <summary>
/// The hcasm tool's warnings (hc2000-machine-agent): the loops a model gets wrong around a BDOS call. After CALL 5 the
/// registers and the flags hold nothing the program put there, so a loop that branches back with DJNZ, or with JR/JP on a
/// condition, while its body calls the BDOS, loses its count or its test unless it saves the register around the call.
/// Each warning names the branch's line and the call's, and how to fix it. Text only: the source is the one the model
/// wrote or edited in this conversation, and nothing here assembles it.
/// </summary>
public static partial class AgentLint
{
    private static readonly string[] FlagSetters =
        ["CP", "OR", "AND", "XOR", "SUB", "SBC", "ADD", "ADC", "INC", "DEC", "NEG", "BIT", "CPI", "CPD", "RLA", "RRA",
         "RLCA", "RRCA", "RL", "RR", "RLC", "RRC", "SLA", "SRA", "SRL", "SCF", "CCF", "DAA", "IN"];

    /// <summary>The warnings for <paramref name="source"/>, one line each: "line N: ...".</summary>
    public static IReadOnlyList<string> Loops(string source)
    {
        var lines = source.Replace("\r\n", "\n").Split('\n');
        var labels = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var code = new string[lines.Length];
        var bdos = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "5", "05", "05H", "0005H", "0X5", "0X05", "0X0005", "0005" };
        for (var i = 0; i < lines.Length; i++)
        {
            var text = Uncomment(lines[i]).Trim();
            var label = Label().Match(text);
            if (label.Success)
            {
                labels.TryAdd(label.Groups[1].Value, i);
                text = text[label.Length..].Trim();
            }
            var equ = Equ().Match(Uncomment(lines[i]).Trim());
            if (equ.Success && bdos.Contains(equ.Groups[2].Value)) bdos.Add(equ.Groups[1].Value);
            code[i] = Spaces().Replace(text.ToUpperInvariant(), " ");
        }
        var warnings = new List<string>();
        for (var i = 0; i < code.Length; i++)
        {
            var branch = Branch().Match(code[i]);
            if (!branch.Success || !labels.TryGetValue(branch.Groups[3].Value, out var top) || top > i) continue;
            if (branch.Groups[1].Value != "DJNZ" && branch.Groups[2].Value.Length == 0) continue;   // an endless loop is the program's own business
            var calls = Enumerable.Range(top, i - top).Where(j => IsBdosCall(code[j], bdos)).ToList();
            if (calls.Count == 0) continue;
            var call = calls[^1] + 1;
            if (branch.Groups[1].Value == "DJNZ")
            {
                if (!Saves(code, top, i, "BC"))
                    warnings.Add($"line {i + 1}: DJNZ counts in B, but the CALL 5 on line {call} changes B: PUSH BC before the call and POP BC after it, or keep the count in memory");
                continue;
            }
            // JR/JP on a condition: what set the flags last before the branch?
            for (var j = i - 1; j >= top; j--)
            {
                if (IsBdosCall(code[j], bdos))
                {
                    warnings.Add($"line {i + 1}: {code[i]} tests the flags the CALL 5 on line {j + 1} left, which mean nothing: compare first (CP, OR A, DEC)");
                    break;
                }
                var op = code[j].Split(' ', 2)[0];
                if (!FlagSetters.Contains(op)) continue;
                // DEC r / INC r as the count: the call before it must not have taken r.
                var counter = Counter().Match(code[j]);
                if (counter.Success && calls.Any(c => c < j) && !Reloads(code, calls.Where(c => c < j).Max() + 1, j, counter.Groups[2].Value))
                {
                    var register = counter.Groups[2].Value;
                    warnings.Add($"line {i + 1}: the count in {register} is changed by the CALL 5 on line {calls.Where(c => c < j).Max() + 1}: PUSH {Pair(register)} before the call and POP {Pair(register)} after it, or keep the count in memory");
                }
                break;
            }
        }
        return warnings;
    }

    private static bool IsBdosCall(string code, HashSet<string> bdos)
    {
        var call = BdosCall().Match(code);
        return call.Success && bdos.Contains(call.Groups[1].Value);
    }

    /// <summary>A PUSH of <paramref name="pair"/> and a POP of it in the loop's body.</summary>
    private static bool Saves(string[] code, int top, int end, string pair) =>
        Enumerable.Range(top, end - top).Any(j => code[j] == "PUSH " + pair) &&
        Enumerable.Range(top, end - top).Any(j => code[j] == "POP " + pair);

    /// <summary>Whether <paramref name="register"/> is put back (POP of its pair, or a load into it) between a call and
    /// the count.</summary>
    private static bool Reloads(string[] code, int from, int to, string register) =>
        Enumerable.Range(from, to - from).Any(j => code[j] == "POP " + Pair(register) ||
            code[j].StartsWith("LD " + register + ",", StringComparison.Ordinal) ||
            code[j].StartsWith("LD " + Pair(register) + ",", StringComparison.Ordinal));

    private static string Pair(string register) => register switch
    {
        "B" or "C" => "BC", "D" or "E" => "DE", "H" or "L" => "HL", "A" => "AF", _ => register,
    };

    /// <summary>The line without its comment (a ';' outside quotes).</summary>
    private static string Uncomment(string line)
    {
        var quote = '\0';
        for (var i = 0; i < line.Length; i++)
        {
            var c = line[i];
            if (quote != '\0') { if (c == quote) quote = '\0'; }
            else if (c is '"' or '\'') quote = c;
            else if (c == ';') return line[..i];
        }
        return line;
    }

    [GeneratedRegex(@"^([A-Za-z_.$?@][\w.$?@]*):")]
    private static partial Regex Label();
    [GeneratedRegex(@"^([A-Za-z_][\w]*):?\s+EQU\s+(\S+)$", RegexOptions.IgnoreCase)]
    private static partial Regex Equ();
    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();
    [GeneratedRegex(@"^(DJNZ|JR|JP)\s*(?:(NZ|Z|NC|C|PO|PE|P|M)\s*,)?\s*([A-Z_.$?@][\w.$?@]*)$")]
    private static partial Regex Branch();
    [GeneratedRegex(@"^CALL\s+([\w]+)$")]
    private static partial Regex BdosCall();
    [GeneratedRegex(@"^(DEC|INC) (A|B|C|D|E|H|L)$")]
    private static partial Regex Counter();
}
