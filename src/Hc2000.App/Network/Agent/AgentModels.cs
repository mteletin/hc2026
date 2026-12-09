using System.Text.Json;

namespace Hc2000.App.Network.Agent;

/// <summary>Which model the machine agent talks to (hc2000-machine-agent): the App's settings (Network, Machine agent:
/// an endpoint, a model and a key kept beside settings.json), else the house build's agent-house.json beside the App
/// (put there by the house installers from deploy/emu-house: the house LAN's model server, its model and its key, so
/// the house build works with no settings step). With
/// neither, the card answers START with "no model".</summary>
public static class AgentModels
{
    public const string HouseFile = "agent-house.json";

    /// <summary>The App's own choice, when its settings name one (set by the main window).</summary>
    public static Func<AgentChoice?>? Configured { get; set; }

    /// <summary>An endpoint, a model's name, its key (or none) and an optional Qwen thinking override.</summary>
    public sealed record AgentChoice(string Endpoint, string Model, string? Key, bool? Thinking = null);
    private static readonly object Sync = new();
    private static (string Key, OpenAiChatModel Model)? cached;

    /// <summary>The configured model, through this machine's gateway; null when none is configured.</summary>
    public static IAgentModel? Current(OutboundGateway gateway, string? directory = null)
    {
        if ((Configured?.Invoke() ?? Read(Path.Combine(directory ?? AppContext.BaseDirectory, HouseFile))) is not { } house) return null;
        var key = $"{house.Endpoint}|{house.Model}|{house.Thinking}|{gateway.GetHashCode()}";
        lock (Sync)
        {
            if (cached is { } known && known.Key == key) return known.Model;
            cached?.Model.Dispose();
            var model = new OpenAiChatModel(new Uri(house.Endpoint), house.Model, house.Key, gateway, house.Thinking);
            cached = (key, model);
            return model;
        }
    }

    internal static AgentChoice? Read(string path)
    {
        try
        {
            if (!File.Exists(path)) return null;
            using var json = JsonDocument.Parse(File.ReadAllText(path));
            var root = json.RootElement;
            var endpoint = root.TryGetProperty("endpoint", out var e) ? e.GetString() : null;
            var model = root.TryGetProperty("model", out var m) ? m.GetString() : null;
            if (string.IsNullOrWhiteSpace(endpoint) || string.IsNullOrWhiteSpace(model) || !Uri.TryCreate(endpoint, UriKind.Absolute, out _)) return null;
            var key = root.TryGetProperty("key", out var k) ? k.GetString() : null;
            bool? thinking = root.TryGetProperty("thinking", out var t) && t.ValueKind is JsonValueKind.True or JsonValueKind.False
                ? t.ValueKind == JsonValueKind.True
                : null;
            return new AgentChoice(endpoint, model, string.IsNullOrEmpty(key) ? null : key, thinking);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException)
        {
            return null;
        }
    }
}
