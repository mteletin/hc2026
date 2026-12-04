using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Hc2000.App.Network.Agent;

/// <summary>The machine agent's tools (hc2000-machine-agent): what the model is offered, and how a call becomes a
/// tool event for AGENT.COM: its letter, its small arguments, and its input (strings, 0-separated) that AGENT TAKEs.</summary>
public static class AgentTools
{
    /// <summary>A call made ready for the machine.</summary>
    public sealed record Prepared(byte Letter, byte[] Arguments, byte[] Input, string Label, string Shown);

    /// <summary>The time limits of a command the machine runs for the model, in seconds of machine time: a program,
    /// a build (TPC, HCASM), and the most the model may ask for (CP/M 2.9 stops the command there).</summary>
    public const int RunSeconds = 10, BuildSeconds = 120, MostSeconds = 240;

    public static IReadOnlyList<AgentToolSpec> Specs { get; } =
    [
        Spec("ls", "List a folder: its subfolders, and its files with their sizes. Path like C:/prog/z80, /src, or empty for the folder you work in.",
            ("path", "string", "the folder", false)),
        Spec("read", "Read a text file's lines, numbered. At most 200 lines at a time; read on with first.",
            ("path", "string", "the file, e.g. C:/prog/z80/HELLO.ASM or HELLO.ASM", true),
            ("first", "integer", "the first line, from 1", false), ("count", "integer", "how many lines", false)),
        Spec("write", "Write a whole text file (it replaces the file). The folder must exist. ASCII only, CR LF lines.",
            ("path", "string", "the file", true), ("content", "string", "the whole text", true)),
        Spec("edit", "Change a file you have read: each old text must occur exactly once; all are found in the file as it was. Answers with the changed lines.",
            ("path", "string", "the file", true), ("old", "string", "the exact text to replace", true), ("new", "string", "its replacement", true)),
        Spec("grep", "Find a text in files: answers file(line): the line, at most 60 lines.",
            ("text", "string", "what to find (plain text, case ignored)", true), ("where", "string", "a folder or drive, e.g. D:/lib", false),
            ("files", "string", "which files, e.g. *.ASM", false)),
        Spec("find", "Find files by name across folders: answers their paths.",
            ("name", "string", "a name, wildcards * and ?", true), ("where", "string", "a drive or folder", false)),
        Spec("hcasm", "Assemble a Z80 source with HCASM on the machine, in the folder you work in: answers the program's size, or file(line): error for each error.",
            ("path", "string", "the .ASM source in the folder you work in, a name alone, e.g. HELLO.ASM", true), ("target", "integer", "1 the HC2000, 2 the extended HC2000 (default)", false),
            ("seconds", "integer", $"its time limit in seconds of machine time ({BuildSeconds} by default, at most {MostSeconds})", false)),
        Spec("undo", "Put back the text a file had before your last write or edit of it.", ("path", "string", "the file", true)),
        Spec("run", "Run a command on the machine (a program, TPC to compile Pascal, anything the shell runs) and answer its output and status. A program that does not end within its time limit, or waits for the keyboard, is stopped and you are told so.",
            ("command", "string", "one command line of the folder shell, run in the folder you work in, e.g. HELLO, or TPC HELLO to compile HELLO.PAS; paths use /, never \\", true),
            ("seconds", "integer", $"its time limit in seconds of machine time ({RunSeconds} by default, {BuildSeconds} for TPC and HCASM, at most {MostSeconds})", false)),
    ];

    public static bool TryPrepare(AgentToolCall call, out Prepared prepared, out string refusal)
    {
        (var ready, refusal) = Prepare(call);
        prepared = ready!;
        return ready is not null;
    }

    private static (Prepared? Ready, string Refusal) Prepare(AgentToolCall call)
    {
        JsonObject? args;
        try { args = JsonNode.Parse(call.Arguments is { Length: > 0 } text ? text : "{}") as JsonObject; }
        catch (JsonException) { args = null; }
        if (args is null) return (null, "the arguments are not a JSON object");
        string Text(string name) => args[name] is JsonValue value && value.TryGetValue(out string? text) ? AgentScreenText.Ascii(text) : "";
        int Number(string name, int otherwise) => args[name] is JsonValue value && value.TryGetValue(out int number) ? number
            : args[name] is JsonValue texty && texty.TryGetValue(out string? digits) && int.TryParse(digits, out var parsed) ? parsed : otherwise;
        static byte[] Strings(params string[] parts) => Encoding.ASCII.GetBytes(string.Join('\0', parts));
        static (Prepared?, string) Missing(string name) => (null, name + " is missing");
        var path = Text("path");
        switch (call.Name)
        {
            case "ls":
                return (new((byte)'L', [], Strings(path), "ls", path.Length > 0 ? path : "."), "");
            case "read":
            {
                if (path.Length == 0) return Missing("path");
                var first = Math.Clamp(Number("first", 1), 1, 65535);
                var count = Math.Clamp(Number("count", 200), 1, 200);
                return (new((byte)'R', [(byte)first, (byte)(first >> 8), (byte)count, (byte)(count >> 8)], Strings(path), "read", path), "");
            }
            case "write":
                if (path.Length == 0) return Missing("path");
                return (new((byte)'W', [], Strings(path, Lines(Text("content"))), "write", path), "");
            case "edit":
            {
                if (path.Length == 0) return Missing("path");
                var old = Lines(Text("old"));
                if (old.Length == 0) return Missing("old");
                return (new((byte)'E', [], Strings(path, old, Lines(Text("new"))), "edit", path), "");
            }
            case "grep":
            {
                var text = Text("text");
                if (text.Length == 0) return Missing("text");
                return (new((byte)'G', [], Strings(text, Text("where"), Text("files")), "grep", text), "");
            }
            case "find":
            {
                var name = Text("name");
                if (name.Length == 0) return Missing("name");
                return (new((byte)'F', [], Strings(name, Text("where")), "find", name), "");
            }
            case "hcasm":
                if (path.Length == 0) return Missing("path");
                // HCASM builds in the folder AGENT works in (run and come back runs it there): a source elsewhere is not
                // found, so the model is told where to put it instead of being sent a puzzling "not there".
                if (path.IndexOfAny(['/', ':', '\\']) >= 0)
                    return (null, "hcasm builds a source in the folder you work in: write it there under a name alone (e.g. HELLO.ASM), then hcasm HELLO.ASM and run HELLO");
                return (new((byte)'A', [(byte)(Number("target", 2) == 1 ? 1 : 2), Seconds(Number("seconds", BuildSeconds))],
                    Strings(path), "hcasm", path), "");
            case "undo":
                if (path.Length == 0) return Missing("path");
                return (new((byte)'U', [], Strings(path), "undo", path), "");
            case "run":
            {
                var command = Text("command").Trim();
                if (command.Length == 0) return Missing("command");
                if (command.Length > 120) return (null, "the command is longer than CP/M's 120 characters");
                if (command.Contains('\\'))
                    return (null, "the folder shell writes paths with /, not \\ (e.g. DIR C:/prog), and a run is one command in the folder you work in");
                var build = command.StartsWith("TPC", StringComparison.OrdinalIgnoreCase) || command.StartsWith("HCASM", StringComparison.OrdinalIgnoreCase);
                return (new((byte)'X', [Seconds(Number("seconds", build ? BuildSeconds : RunSeconds))], Strings(command), "run", command), "");
            }
            default:
                return (null, "no tool " + call.Name);
        }
    }

    private static byte Seconds(int asked) => (byte)Math.Clamp(asked, 1, MostSeconds);

    /// <summary>What the model is told when CP/M 2.9 stopped a command at its time limit (status FEh) or while it
    /// waited for the keyboard (FDh): that, and the last 20 lines of its output. Other answers as they are.</summary>
    public static string Stopped(string answer, int seconds)
    {
        var why = answer.EndsWith("status 254", StringComparison.Ordinal)
            ? $"the program did not end within {seconds} s of machine time and was stopped"
            : answer.EndsWith("status 253", StringComparison.Ordinal)
                ? "the program waited for keyboard input, which nobody gives here, and was stopped"
                : null;
        if (why is null) return answer;
        var all = answer.Replace("\r\n", "\n").Split('\n');
        // AGENT keeps only the end of an output too long to hold, and says how long it was.
        var kept = all.FirstOrDefault(line => line.StartsWith("... (", StringComparison.Ordinal) && line.Contains(" records of output", StringComparison.Ordinal));
        if (kept is not null) why += $", after {new string(kept.Skip(5).TakeWhile(char.IsAsciiDigit).ToArray())} records (128 bytes each) of output";
        var lines = all.Where(line => !line.StartsWith("... (", StringComparison.Ordinal)).ToList();
        lines.RemoveAt(lines.Count - 1);   // the status line
        var last = lines.Skip(Math.Max(0, lines.Count - 20)).ToList();
        return why + (last.Any(line => line.Length > 0) ? "; the last lines of its output:\n" + string.Join("\n", last) : "; it wrote nothing");
    }

    /// <summary>Lines ended with CR LF, as CP/M's text files are.</summary>
    private static string Lines(string text) => text.Replace("\r\n", "\n").Replace('\r', '\n').Replace("\n", "\r\n");

    private static AgentToolSpec Spec(string name, string description, params (string Name, string Type, string Description, bool Required)[] fields)
    {
        var properties = new JsonObject();
        foreach (var field in fields) properties[field.Name] = new JsonObject { ["type"] = field.Type, ["description"] = field.Description };
        var parameters = new JsonObject
        {
            ["type"] = "object",
            ["properties"] = properties,
            ["required"] = new JsonArray(fields.Where(field => field.Required).Select(field => (JsonNode)field.Name).ToArray()),
        };
        return new AgentToolSpec(name, description, parameters);
    }

    /// <summary>What the model knows about the machine before the first request.</summary>
    public const string SystemPrompt = """
        You are AGENT, a coding agent that lives on an HC2000, a Z80 computer running CP/M 2.9 (compatible with CP/M 2.2).
        You write, assemble, compile, run and fix programs on the machine's own disks with the tools you are given. Be brief:
        the person reads you on a 64 or 80 column screen. Plain ASCII, no Markdown tables.

        The machine: Z80 (3.5 MHz, or 140 MHz), 64K of memory, CP/M 2.9 with folders. Programs load at 0100h; the TPA ends
        below the BDOS (about 0B000h on this machine). Drives: C: system and programs, D: the libraries and documents
        (D:/lib, D:/docs), E: disassemblies, M: a RAM disk. Folders: C:/bin, C:/sbin, C:/prog, C:/prog/z80, C:/prog/pas,
        C:/src, C:/etc, C:/docs. Paths are written C:/prog/z80/HELLO.ASM; a name alone is in the folder you work in. File
        names are 8.3, upper case. Build in the folder you work in: write the source under a name alone (HELLO.ASM), then
        hcasm HELLO.ASM and run HELLO; TPC NAME compiles NAME.PAS there. A run is one command of the folder shell, with
        paths written with / (DIR C:/prog), never a backslash, and no CD.

        BDOS (CALL 5, function in C): 1 read a key (echo), 2 write the character in E, 6 direct console (E=0FFh: a key or
        0), 9 write the text at DE up to '$', 10 read a line into the buffer at DE (max, count, text), 11 a key waiting?,
        15 open, 16 close, 19 delete, 20 read a record, 21 write a record, 22 make, 26 set the DMA, 32 the user area.
        After CALL 5 the registers A, BC, DE, HL and the flags hold nothing you put there. So a loop around a BDOS
        call keeps its count in memory, or saves it: PUSH BC before CALL 5 and POP BC after it, then DJNZ; it loads
        DE and C again before every call; and it never tests the flags CALL 5 left (compare first). A program that
        never ends is stopped: make sure every loop ends, and end the program with RET or JP 0. The console
        understands hc-term: CR LF, ESC A row+20h col+20h moves the cursor, ESC I n ink, ESC P n paper (0-7), CAN
        clears the screen.

        HCASM (the hcasm tool): Z80 mnemonics, ORG, EQU, DB, DW, DS, INCLUDE, IF/ELSE/ENDIF, MACRO/ENDM, labels with a
        colon, numbers 0x1A or 1Ah, 'A' for a character, $ for here. Its errors read FILE.ASM(line): message, and a
        loop that loses its count or its test to CALL 5 is warned about. A program that prints a line three times:

                ORG 0x100
                LD B,3
        Again:  PUSH BC
                LD DE,Msg
                LD C,9
                CALL 5
                POP BC
                DJNZ Again
                RET
        Msg:    DB "HI",13,10,"$"

        Turbo Pascal 3 (TPC, through the run tool: TPC NAME compiles NAME.PAS in the folder you work in to NAME.COM):
        program, var, procedures, Writeln, Readln, strings up to 255, integer is 16 bits, real; no units.

        How you work: read a file before you edit it; prefer edit to write for a change; assemble or compile after each
        change and fix what it reports; run what you built to check it; keep programs small. When the work is done, say
        in one or two lines what you made and how to run it.
        """;

    /// <summary>The instruction for a summary of the older conversation (compaction).</summary>
    public const string SummaryPrompt = """
        Summarize this conversation between a person and a coding agent on an HC2000 (CP/M) so the agent can go on from it.
        Use these headings: Task, Done, Open, Decisions, Failed attempts, Pointers (files and folders, exact error lines),
        Next step. Quote the person's instructions exactly. Do not copy file contents; they can be read again. At most
        1500 tokens, plain ASCII.
        """;
}
