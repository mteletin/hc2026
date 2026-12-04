using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Hc2000.Machine.Expansion;

namespace Hc2000.App.Network.Agent;

/// <summary>The machine agent's brain on the X6 card (hc2000-machine-agent): the conversation, the model, the tool
/// calls and the screen's text. AGENT.COM on the machine is its hands and face; it talks to the card with the ops below,
/// through the X6 driver as SSH does. Every request is answered at once; the model works on in the PC while AGENT asks
/// NEXT once a frame.
/// <list type="bullet">
/// <item>0x20 START: columns, rows, flags (bit 0 colours, bit 1 back from run-and-come-back), drive, user, console.
/// Reply: state (0 ready, 1 a request runs, 2 a tool waits for AGENT), context %, the model's name. Result 8: no model;
/// 4: the gateway is off.</item>
/// <item>0x21 SAY: flags (bit 0 the last piece, which starts the request), up to 59 bytes of the request. Result 2
/// while a request runs.</item>
/// <item>0x22 NEXT: the next event: kind 0 wait (what: 0 thinking, 1 the model, 2 compacting, 3 trying again, 4
/// nothing runs), 1 text (ASCII, wrapped, CR LF), 2 tool (its letter, then its small arguments), 3 done (tokens u16,
/// context %), 4 error (text).</item>
/// <item>0x23 GIVE: flags (bit 0 last, bit 1 the tool failed), up to 59 bytes of the tool's answer. Reply: 0 go on, 1
/// enough (the card keeps no more).</item>
/// <item>0x24 TAKE: the tool's input, in pieces: flags (bit 0 last), up to 59 bytes; strings 0-separated.</item>
/// <item>0x25 STOP, 0x26 NEW, 0x27 STATE (tokens u16, window u16, compactions, the model's name).</item>
/// </list></summary>
public sealed class X6Agent : IDisposable
{
    public const byte Start = 0x20, Say = 0x21, Next = 0x22, Give = 0x23, Take = 0x24, Stop = 0x25, New = 0x26, State = 0x27;
    public const byte WaitEvent = 0, TextEvent = 1, ToolEvent = 2, DoneEvent = 3, ErrorEvent = 4;
    public const byte Thinking = 0, Model = 1, Compacting = 2, Retrying = 3, Idle = 4;
    public const int Window = 32000, CompactAt = 24000, KeepTokens = 6000, ReplyTokens = 2048, SummaryTokens = 1500;
    public const int MaxCallsPerReply = 8, MaxModelCalls = 30, MaxAnswer = 8000, Piece = 59;
    private readonly Func<IAgentModel?> models;
    private readonly OutboundGateway gateway;
    private readonly object sync = new();
    private readonly List<AgentMessage> history = [];
    private readonly HashSet<string> known = new(StringComparer.Ordinal);   // the files read or written
    // The text of the sources the model wrote (and edited since) in this conversation, by name: hcasm's loop warnings
    // read them (AgentLint).
    private readonly Dictionary<string, string> written = new(StringComparer.Ordinal);
    private readonly Queue<byte[]> events = new();
    private readonly List<byte> request = [];
    private readonly AgentScreenText screen = new(64);
    private Task? running;
    private CancellationTokenSource? stopping;
    private PendingTool? tool;
    private bool colours;
    private byte waiting = Idle;
    private int promptTokens, addedChars, compactions, lastTokens;

    public X6Agent(Func<IAgentModel?> models, OutboundGateway gateway)
    {
        this.models = models ?? throw new ArgumentNullException(nameof(models));
        this.gateway = gateway ?? throw new ArgumentNullException(nameof(gateway));
    }

    /// <summary>The drive (0-15) and user area AGENT works in, as START gave them.</summary>
    public int Drive { get; private set; }
    public int User { get; private set; }

    /// <summary>A model call or a tool round trip is under way: the machine holds live state (no snapshot).</summary>
    public bool Busy { get { lock (sync) return running is { IsCompleted: false }; } }

    /// <summary>The conversation, for tests and the App's view.</summary>
    public IReadOnlyList<AgentMessage> History { get { lock (sync) return history.ToArray(); } }

    public int Compactions { get { lock (sync) return compactions; } }

    public byte[] Handle(byte op, ReadOnlySpan<byte> payload)
    {
        switch (op)
        {
            case Start:
            {
                if (models() is not { } model) return ExpansionX6NetCard.Reply(op, X6NetResult.NoModel, []);
                if (!gateway.Enabled) return ExpansionX6NetCard.Reply(op, X6NetResult.GatewayOff, []);
                if (payload.Length < 6) return ExpansionX6NetCard.Reply(op, X6NetResult.Invalid, []);
                lock (sync)
                {
                    // One column short of the console's width: a line that fills it would wrap twice on consoles that
                    // move on by themselves at the last column.
                    screen.Columns = Math.Max(payload[0], (byte)16) - 1;
                    colours = (payload[2] & 1) != 0;
                    Drive = payload[3] & 15;
                    User = payload[4] & 15;
                    var state = (byte)(tool is { Taken: false } or { Answered: false } ? 2 : running is { IsCompleted: false } ? 1 : 0);
                    return ExpansionX6NetCard.Reply(op, X6NetResult.Ok, [state, Percent(), .. Name(model.Name, 57)]);
                }
            }
            case Say:
            {
                if (payload.Length < 1) return ExpansionX6NetCard.Reply(op, X6NetResult.Invalid, []);
                lock (sync)
                {
                    if (running is { IsCompleted: false }) return ExpansionX6NetCard.Reply(op, X6NetResult.Busy, []);
                    request.AddRange(payload[1..].ToArray());
                    if ((payload[0] & 1) == 0) return ExpansionX6NetCard.Reply(op, X6NetResult.Ok, []);
                    if (models() is not { } model) { request.Clear(); return ExpansionX6NetCard.Reply(op, X6NetResult.NoModel, []); }
                    var text = Encoding.ASCII.GetString(request.ToArray()).Trim();
                    request.Clear();
                    stopping = new CancellationTokenSource();
                    var token = stopping.Token;
                    running = Task.Run(() => RunAsync(model, text, token));
                    return ExpansionX6NetCard.Reply(op, X6NetResult.Ok, []);
                }
            }
            case Next:
                lock (sync)
                {
                    if (events.TryDequeue(out var next)) return ExpansionX6NetCard.Reply(op, X6NetResult.Ok, next);
                    return ExpansionX6NetCard.Reply(op, X6NetResult.Ok,
                        [WaitEvent, running is { IsCompleted: false } ? waiting : Idle]);
                }
            case Take:
                lock (sync)
                {
                    if (tool is null) return ExpansionX6NetCard.Reply(op, X6NetResult.Invalid, []);
                    var count = Math.Min(Piece, tool.Input.Length - tool.Given);
                    var last = tool.Given + count >= tool.Input.Length;
                    var piece = tool.Input.AsSpan(tool.Given, count).ToArray();
                    tool.Given += count;
                    if (last) tool.Taken = true;
                    return ExpansionX6NetCard.Reply(op, X6NetResult.Ok, [(byte)(last ? 1 : 0), .. piece]);
                }
            case Give:
            {
                if (payload.Length < 1) return ExpansionX6NetCard.Reply(op, X6NetResult.Invalid, []);
                lock (sync)
                {
                    if (tool is null) return ExpansionX6NetCard.Reply(op, X6NetResult.Invalid, []);
                    var room = MaxAnswer - tool.Answer.Count;
                    var bytes = payload[1..];
                    if (bytes.Length > room) { tool.Cut = true; bytes = bytes[..Math.Max(room, 0)]; }
                    tool.Answer.AddRange(bytes.ToArray());
                    var enough = (byte)(tool.Answer.Count >= MaxAnswer ? 1 : 0);
                    if ((payload[0] & 1) != 0)
                    {
                        tool.Answered = true;
                        tool.Failed = (payload[0] & 2) != 0;
                        tool.Done.TrySetResult();
                    }
                    return ExpansionX6NetCard.Reply(op, X6NetResult.Ok, [enough]);
                }
            }
            case Stop:
                lock (sync) stopping?.Cancel();
                return ExpansionX6NetCard.Reply(op, X6NetResult.Ok, []);
            case New:
                lock (sync)
                {
                    stopping?.Cancel();
                    history.Clear();
                    known.Clear();
                    written.Clear();
                    events.Clear();
                    promptTokens = addedChars = compactions = lastTokens = 0;
                }
                return ExpansionX6NetCard.Reply(op, X6NetResult.Ok, []);
            case State:
                lock (sync)
                {
                    var tokens = Math.Min(Estimate(), 65535);
                    return ExpansionX6NetCard.Reply(op, X6NetResult.Ok,
                        [(byte)tokens, (byte)(tokens >> 8), Window & 0xFF, Window >> 8, (byte)Math.Min(compactions, 255),
                            .. Name(models()?.Name ?? "", 54)]);
                }
            default:
                return ExpansionX6NetCard.Reply(op, X6NetResult.Unsupported, []);
        }
    }

    public void Dispose()
    {
        lock (sync) stopping?.Cancel();
    }

    // ---------------------------------------------------------------------------------------------------------
    // The request: turns of the model, each with its tool calls run on the machine, until a reply calls none.

    private async Task RunAsync(IAgentModel model, string text, CancellationToken cancellation)
    {
        lock (sync)
        {
            history.Add(AgentMessage.User(text));
            addedChars += text.Length;
        }
        var previous = "";
        int repeats = 0, refusals = 0;
        try
        {
            for (var calls = 0; ; calls++)
            {
                if (calls >= MaxModelCalls) { Error($"stopped: {MaxModelCalls} model calls for one request"); return; }
                await CompactAsync(model, cancellation).ConfigureAwait(false);
                var reply = await CallAsync(model, Messages(), AgentTools.Specs, ReplyTokens, true, cancellation).ConfigureAwait(false);
                lock (sync)
                {
                    history.Add(AgentMessage.Assistant(reply.Text, reply.Calls));
                    addedChars = 0;
                    if (reply.PromptTokens > 0) promptTokens = reply.PromptTokens + reply.CompletionTokens;
                    else addedChars += reply.Text.Length;
                }
                if (reply.Calls.Count == 0) break;
                var batch = string.Join("\n", reply.Calls.Select(call => call.Name + call.Arguments));
                repeats = batch == previous ? repeats + 1 : 0;
                previous = batch;
                for (var index = 0; index < reply.Calls.Count; index++)
                {
                    var call = reply.Calls[index];
                    string result;
                    if (repeats >= 2) result = "refused: the same calls a third time running; do something else";
                    else if (index >= MaxCallsPerReply) result = $"refused: at most {MaxCallsPerReply} tool calls in one reply";
                    else result = await RunToolAsync(call, cancellation).ConfigureAwait(false);
                    lock (sync)
                    {
                        history.Add(AgentMessage.Tool(call.Id, result));
                        addedChars += result.Length;
                    }
                }
                if (repeats >= 2 && ++refusals >= 3) { Error("stopped: the same calls kept coming"); return; }
            }
            lock (sync)
            {
                Queue([TextEvent], Encoding.ASCII.GetBytes(screen.NewLine()));
                var tokens = Math.Min(Estimate(), 65535);
                lastTokens = tokens;
                events.Enqueue([DoneEvent, (byte)tokens, (byte)(tokens >> 8), Percent()]);
            }
        }
        catch (OperationCanceledException)
        {
            lock (sync)
            {
                Queue([TextEvent], Encoding.ASCII.GetBytes(screen.Line("(stopped)")));
                var tokens = Math.Min(Estimate(), 65535);
                events.Enqueue([DoneEvent, (byte)tokens, (byte)(tokens >> 8), Percent()]);
            }
        }
        catch (Exception error) when (error is HttpRequestException or IOException or JsonException or InvalidOperationException)
        {
            Error(error.Message);
        }
        finally
        {
            lock (sync) tool = null;
        }
    }

    private sealed record Reply(string Text, List<AgentToolCall> Calls, int PromptTokens, int CompletionTokens);

    /// <summary>One model call; with <paramref name="shown"/>, its text goes to the screen as it streams.</summary>
    private async Task<Reply> CallAsync(IAgentModel model, IReadOnlyList<AgentMessage> messages, IReadOnlyList<AgentToolSpec> tools,
        int maxTokens, bool shown, CancellationToken cancellation)
    {
        var text = new StringBuilder();
        var calls = new List<AgentToolCall>();
        int prompt = 0, completion = 0;
        lock (sync) if (shown) waiting = Model;
        await foreach (var chunk in model.StreamAsync(new AgentCall(messages, tools, maxTokens), cancellation).ConfigureAwait(false))
        {
            switch (chunk)
            {
                case AgentChunk.Text piece:
                    text.Append(piece.Value);
                    if (shown) lock (sync) { waiting = Thinking; Queue([TextEvent], Encoding.ASCII.GetBytes(screen.Add(piece.Value))); }
                    break;
                case AgentChunk.Call call:
                    calls.Add(call.ToolCall);
                    break;
                case AgentChunk.Retrying:
                    lock (sync) waiting = Retrying;
                    break;
                case AgentChunk.Done done:
                    prompt = done.PromptTokens;
                    completion = done.CompletionTokens;
                    break;
            }
        }
        if (shown) lock (sync) Queue([TextEvent], Encoding.ASCII.GetBytes(screen.End()));
        return new Reply(text.ToString(), calls, prompt, completion);
    }

    /// <summary>Keeps the text a write gave a file, and applies an edit to it, for the hcasm warnings. A file whose text
    /// is not known whole (read, or edited before any write) is forgotten.</summary>
    private void Remember(AgentToolCall call, AgentTools.Prepared prepared, string? file)
    {
        if (file is null || prepared.Letter == (byte)'R') return;
        try
        {
            var arguments = System.Text.Json.Nodes.JsonNode.Parse(call.Arguments)?.AsObject();
            static string Text(System.Text.Json.Nodes.JsonNode? node) => ((string?)node ?? "").Replace("\r\n", "\n");
            if (prepared.Letter == (byte)'W') { written[file] = Text(arguments?["content"]); return; }
            if (!written.TryGetValue(file, out var text)) return;
            var old = Text(arguments?["old"]);
            var at = old.Length == 0 ? -1 : text.IndexOf(old, StringComparison.Ordinal);
            if (at < 0) { written.Remove(file); return; }
            written[file] = text[..at] + Text(arguments?["new"]) + text[(at + old.Length)..];
        }
        catch (System.Text.Json.JsonException) { written.Remove(file); }
    }

    /// <summary>One tool call: to the machine as a tool event and its input, back as AGENT's answer.</summary>
    private async Task<string> RunToolAsync(AgentToolCall call, CancellationToken cancellation)
    {
        if (!AgentTools.TryPrepare(call, out var prepared, out var refusal)) return "error: " + refusal;
        // af-agent's guard: a file is edited only once the model has read it (or written it) in this conversation.
        var file = prepared.Letter is (byte)'R' or (byte)'W' or (byte)'E' ? prepared.Shown.ToUpperInvariant() : null;
        lock (sync)
            if (prepared.Letter == (byte)'E' && !known.Contains(file!))
                return "refused: read " + prepared.Shown + " before you edit it";
        var pending = new PendingTool(prepared.Input);
        lock (sync)
        {
            tool = pending;
            events.Enqueue([ToolEvent, prepared.Letter, .. prepared.Arguments]);
            waiting = Thinking;
        }
        using (cancellation.Register(() => pending.Done.TrySetCanceled()))
            await pending.Done.Task.ConfigureAwait(false);
        string answer;
        lock (sync)
        {
            tool = null;
            answer = Encoding.ASCII.GetString(pending.Answer.ToArray());
            if (prepared.Letter is (byte)'X' or (byte)'A') answer = AgentTools.Stopped(answer, prepared.Arguments[^1]);
            var outcome = answer.Split('\n', 2)[0].TrimEnd('\r');
            var line = $" {prepared.Label,-6} {prepared.Shown}";
            if (outcome.Length > 0) line += "  " + outcome;
            var width = screen.Columns;
            if (line.Length > width) line = line[..Math.Max(width - 3, 1)] + "...";
            var shown = screen.Line(line);
            // Cyan, or red when the tool failed, then the console's green again (hc-term ink).
            if (colours) shown = "\u001bI" + (pending.Failed ? '2' : '5') + shown + "\u001bI4";
            Queue([TextEvent], Encoding.ASCII.GetBytes(shown));
        }
        if (file is not null && !pending.Failed) lock (sync) known.Add(file);
        if (!pending.Failed) lock (sync) Remember(call, prepared, file);
        var result = (pending.Failed ? "failed: " : "") + answer;
        // hcasm: the loops that lose their count or their test to CALL 5, from the source as the model wrote it.
        if (prepared.Letter == (byte)'A')
            lock (sync)
                if (written.TryGetValue(prepared.Shown.ToUpperInvariant(), out var source))
                    foreach (var warning in AgentLint.Loops(source)) result += "\nwarning: " + warning;
        if (pending.Cut) result += "\n[the answer was longer; it is cut here]";
        return result;
    }

    // ---------------------------------------------------------------------------------------------------------
    // The context: estimated from the server's own count of the last prompt plus what came since, at four
    // characters a token; past CompactAt the older part becomes a summary by the same model.

    private int Estimate() => promptTokens > 0 ? promptTokens + addedChars / 4 : (history.Sum(message => message.Size) + AgentTools.SystemPrompt.Length) / 4;

    private byte Percent() => (byte)Math.Min(100, Estimate() * 100 / Window);

    private List<AgentMessage> Messages()
    {
        lock (sync) return [AgentMessage.System(AgentTools.SystemPrompt), .. history];
    }

    private async Task CompactAsync(IAgentModel model, CancellationToken cancellation)
    {
        List<AgentMessage> older;
        int cut;
        lock (sync)
        {
            if (Estimate() <= CompactAt) return;
            // Keep the newest KeepTokens, cut where a user or assistant message starts (never between a call and its
            // result); summarize the rest, with the previous summary in it.
            var kept = 0;
            cut = history.Count;
            for (var index = history.Count - 1; index > 0; index--)
            {
                kept += history[index].Size / 4;
                if (history[index].Role != "tool") cut = index;
                if (kept >= KeepTokens) break;
            }
            if (cut <= 0 || cut >= history.Count) return;
            older = history.GetRange(0, cut);
            waiting = Compacting;
        }
        var transcript = new StringBuilder();
        foreach (var message in older)
        {
            transcript.Append('[').Append(message.Role).Append("] ").AppendLine(message.Text.Length > 4000 ? message.Text[..4000] + " ..." : message.Text);
            foreach (var call in message.ToolCalls ?? []) transcript.Append("  calls ").Append(call.Name).Append(' ').AppendLine(call.Arguments);
        }
        var summary = await CallAsync(model,
            [AgentMessage.System(AgentTools.SummaryPrompt), AgentMessage.User(transcript.ToString())], [], SummaryTokens, false, cancellation)
            .ConfigureAwait(false);
        lock (sync)
        {
            history.RemoveRange(0, cut);
            history.Insert(0, AgentMessage.User("[The summary of the conversation before this point]\n" + summary.Text.Trim()));
            promptTokens = 0;
            addedChars = 0;
            compactions++;
        }
    }

    private void Error(string text)
    {
        lock (sync)
        {
            Queue([TextEvent], Encoding.ASCII.GetBytes(screen.NewLine()));
            var bytes = Encoding.ASCII.GetBytes(AgentScreenText.Ascii(text));
            events.Enqueue([ErrorEvent, .. bytes.AsSpan(0, Math.Min(bytes.Length, Piece))]);
        }
    }

    /// <summary>Text events of at most 59 bytes. Called with the lock held.</summary>
    private void Queue(byte[] head, byte[] bytes)
    {
        for (var at = 0; at < bytes.Length; at += Piece)
            events.Enqueue([.. head, .. bytes.AsSpan(at, Math.Min(Piece, bytes.Length - at))]);
    }

    private static byte[] Name(string name, int most)
    {
        var bytes = Encoding.ASCII.GetBytes(AgentScreenText.Ascii(name));
        return bytes.Length > most ? bytes[..most] : bytes;
    }

    private sealed class PendingTool(byte[] input)
    {
        public byte[] Input { get; } = input;
        public int Given { get; set; }
        public bool Taken { get; set; }
        public bool Answered { get; set; }
        public bool Failed { get; set; }
        public bool Cut { get; set; }
        public List<byte> Answer { get; } = [];
        public TaskCompletionSource Done { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }
}
