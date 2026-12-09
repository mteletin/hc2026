using System.Net;
using System.Net.Http.Headers;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Hc2000.App.Network.Agent;

/// <summary>One message of the machine agent's conversation, in the OpenAI chat shape (hc2000-machine-agent).</summary>
public sealed record AgentMessage(string Role, string Text, IReadOnlyList<AgentToolCall>? ToolCalls = null, string? ToolCallId = null)
{
    public static AgentMessage System(string text) => new("system", text);
    public static AgentMessage User(string text) => new("user", text);
    public static AgentMessage Assistant(string text, IReadOnlyList<AgentToolCall> calls) => new("assistant", text, calls);
    public static AgentMessage Tool(string id, string text) => new("tool", text, null, id);

    /// <summary>The characters it brings to the context, for the estimate at four a token.</summary>
    public int Size => Text.Length + (ToolCalls?.Sum(call => call.Name.Length + call.Arguments.Length + 16) ?? 0) + 8;
}

/// <summary>A tool call of the model's: its id, the tool's name and its arguments as JSON text.</summary>
public sealed record AgentToolCall(string Id, string Name, string Arguments);

/// <summary>A tool the model may call: its name, what it does, and its parameters as a JSON schema.</summary>
public sealed record AgentToolSpec(string Name, string Description, JsonObject Parameters);

/// <summary>One model call: the messages, the tools offered (none for a summary), the reply's cap in tokens.</summary>
public sealed record AgentCall(IReadOnlyList<AgentMessage> Messages, IReadOnlyList<AgentToolSpec> Tools, int MaxTokens);

/// <summary>A piece of a streamed reply.</summary>
public abstract record AgentChunk
{
    public sealed record Text(string Value) : AgentChunk;
    public sealed record Reasoning(string Value) : AgentChunk;
    public sealed record Call(AgentToolCall ToolCall) : AgentChunk;
    /// <summary>The reply's end: the prompt's tokens as the server counted them (0 when it did not say).</summary>
    public sealed record Done(int PromptTokens, int CompletionTokens, string FinishReason) : AgentChunk;
    /// <summary>The call is being tried again (a 429 or 5xx), after the delay.</summary>
    public sealed record Retrying(TimeSpan Delay) : AgentChunk;
}

/// <summary>The machine agent's model: one streamed reply per call. The card does not know which kind it is.</summary>
public interface IAgentModel
{
    string Name { get; }
    IAsyncEnumerable<AgentChunk> StreamAsync(AgentCall call, CancellationToken cancellation);
}

/// <summary>An OpenAI-compatible chat completions endpoint (the house router's qwen3.8-27b, or any other), streamed
/// with server-sent events, through the machine's outbound gateway so its switch and its log cover the agent. Two
/// retries on 408, 409, 429 and 5xx (Retry-After honoured up to 30 s); 10 s to connect; 120 s with no byte ends the
/// call. Qwen's thinking is off unless asked for.</summary>
public sealed class OpenAiChatModel : IAgentModel, IDisposable
{
    private static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(10), IdleTimeout = TimeSpan.FromSeconds(120);
    private readonly Uri endpoint;
    private readonly string? key;
    private readonly bool? thinking;
    private readonly HttpClient http;

    public OpenAiChatModel(Uri endpoint, string model, string? key, OutboundGateway gateway, bool? thinking = null)
    {
        ArgumentNullException.ThrowIfNull(gateway);
        this.endpoint = new Uri(endpoint.ToString().TrimEnd('/') + "/chat/completions");
        Name = model;
        this.key = key;
        this.thinking = thinking;
        var handler = new SocketsHttpHandler
        {
            ConnectTimeout = ConnectTimeout,
            ConnectCallback = async (context, cancellation) =>
            {
                var connection = await gateway.ConnectAsync(context.DnsEndPoint.Host, context.DnsEndPoint.Port, "machine agent",
                    ConnectTimeout, cancellation).ConfigureAwait(false);
                if (!connection.Connected) throw new HttpRequestException("the gateway " + connection.Refusal);
                return new GatewayStream(connection);
            },
        };
        http = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
    }

    public string Name { get; }

    public void Dispose() => http.Dispose();

    public async IAsyncEnumerable<AgentChunk> StreamAsync(AgentCall call, [EnumeratorCancellation] CancellationToken cancellation)
    {
        var body = Body(call);
        HttpResponseMessage? response = null;
        for (var attempt = 0; ; attempt++)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, endpoint) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
            if (key is not null) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
            response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellation).ConfigureAwait(false);
            var status = (int)response.StatusCode;
            if (response.IsSuccessStatusCode) break;
            if (status is 401 or 403)
            {
                response.Dispose();
                throw new HttpRequestException(key is null
                    ? "no key set: the model wants one; enter it in the App's Network panel, Machine agent"
                    : "the model refused the key; check it in the App's Network panel, Machine agent");
            }
            if (attempt >= 2 || status is not (408 or 409 or 429 or >= 500))
            {
                var text = await response.Content.ReadAsStringAsync(cancellation).ConfigureAwait(false);
                response.Dispose();
                throw new HttpRequestException($"the model answered {status}: {(text.Length > 200 ? text[..200] : text)}");
            }
            var delay = response.Headers.RetryAfter?.Delta ?? TimeSpan.FromSeconds(2 << attempt);
            if (delay > TimeSpan.FromSeconds(30)) delay = TimeSpan.FromSeconds(30);
            response.Dispose();
            yield return new AgentChunk.Retrying(delay);
            await Task.Delay(delay, cancellation).ConfigureAwait(false);
        }
        using (response)
        {
            await using var stream = await response.Content.ReadAsStreamAsync(cancellation).ConfigureAwait(false);
            using var reader = new StreamReader(stream, Encoding.UTF8);
            var calls = new SortedDictionary<int, (string Id, string Name, StringBuilder Arguments)>();
            int prompt = 0, completion = 0;
            var finish = "";
            while (true)
            {
                using var idle = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
                idle.CancelAfter(IdleTimeout);
                string? line;
                try { line = await reader.ReadLineAsync(idle.Token).ConfigureAwait(false); }
                catch (OperationCanceledException) when (!cancellation.IsCancellationRequested)
                {
                    throw new HttpRequestException("the model sent nothing for 120 s");
                }
                if (line is null) break;
                if (!line.StartsWith("data:", StringComparison.Ordinal)) continue;
                var data = line[5..].Trim();
                if (data == "[DONE]") break;
                JsonNode? chunk;
                try { chunk = JsonNode.Parse(data); } catch (JsonException) { continue; }
                if (chunk?["usage"] is JsonObject usage)
                {
                    prompt = (int?)usage["prompt_tokens"] ?? prompt;
                    completion = (int?)usage["completion_tokens"] ?? completion;
                }
                if (chunk?["choices"] is not JsonArray { Count: > 0 } choices) continue;
                var choice = choices[0]!;
                if ((string?)choice["finish_reason"] is { } reason) finish = reason;
                if (choice["delta"] is not JsonObject delta) continue;
                if ((string?)delta["reasoning_content"] is { Length: > 0 } reasoning) yield return new AgentChunk.Reasoning(reasoning);
                if ((string?)delta["content"] is { Length: > 0 } content) yield return new AgentChunk.Text(content);
                if (delta["tool_calls"] is JsonArray toolCalls)
                    foreach (var part in toolCalls)
                    {
                        var index = (int?)part?["index"] ?? 0;
                        if (!calls.TryGetValue(index, out var gathered)) calls[index] = gathered = ("", "", new StringBuilder());
                        if ((string?)part?["id"] is { Length: > 0 } id) gathered.Id = id;
                        if ((string?)part?["function"]?["name"] is { Length: > 0 } name) gathered.Name = name;
                        if ((string?)part?["function"]?["arguments"] is { } arguments) gathered.Arguments.Append(arguments);
                        calls[index] = gathered;
                    }
            }
            foreach (var (index, gathered) in calls)
                yield return new AgentChunk.Call(new AgentToolCall(gathered.Id.Length > 0 ? gathered.Id : "call" + index, gathered.Name,
                    gathered.Arguments.Length > 0 ? gathered.Arguments.ToString() : "{}"));
            yield return new AgentChunk.Done(prompt, completion, finish);
        }
    }

    private string Body(AgentCall call)
    {
        var messages = new JsonArray();
        foreach (var message in call.Messages)
        {
            var item = new JsonObject { ["role"] = message.Role, ["content"] = message.Text };
            if (message.ToolCalls is { Count: > 0 } toolCalls)
                item["tool_calls"] = new JsonArray(toolCalls.Select(toolCall => (JsonNode)new JsonObject
                {
                    ["id"] = toolCall.Id,
                    ["type"] = "function",
                    ["function"] = new JsonObject { ["name"] = toolCall.Name, ["arguments"] = toolCall.Arguments },
                }).ToArray());
            if (message.ToolCallId is not null) item["tool_call_id"] = message.ToolCallId;
            messages.Add(item);
        }
        var body = new JsonObject
        {
            ["model"] = Name,
            ["messages"] = messages,
            ["stream"] = true,
            ["stream_options"] = new JsonObject { ["include_usage"] = true },
            ["max_tokens"] = call.MaxTokens,
        };
        if (thinking is { } enableThinking)
            body["chat_template_kwargs"] = new JsonObject { ["enable_thinking"] = enableThinking };
        if (call.Tools.Count > 0)
            body["tools"] = new JsonArray(call.Tools.Select(tool => (JsonNode)new JsonObject
            {
                ["type"] = "function",
                ["function"] = new JsonObject
                {
                    ["name"] = tool.Name,
                    ["description"] = tool.Description,
                    ["parameters"] = tool.Parameters.DeepClone(),
                },
            }).ToArray());
        return body.ToJsonString();
    }

    /// <summary>The gateway's connection as the HTTP handler's stream; closing it closes the connection in the log.</summary>
    private sealed class GatewayStream(OutboundConnection connection) : Stream
    {
        private readonly Stream inner = connection.Stream!;
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() => inner.Flush();
        public override Task FlushAsync(CancellationToken cancellation) => inner.FlushAsync(cancellation);
        public override int Read(byte[] buffer, int offset, int count) => inner.Read(buffer, offset, count);
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellation = default) => inner.ReadAsync(buffer, cancellation);
        public override void Write(byte[] buffer, int offset, int count) => inner.Write(buffer, offset, count);
        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellation = default) => inner.WriteAsync(buffer, cancellation);
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        protected override void Dispose(bool disposing)
        {
            if (disposing) connection.Dispose();
            base.Dispose(disposing);
        }
    }
}
