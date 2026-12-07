using System.Globalization;
using System.Text.Json;

namespace Hc2000.App.Settings;

/// <summary>Detached draft: invalid edits or Cancel never change the saved preferences.</summary>
public sealed class SettingsEditor
{
    public string Theme { get; set; }
    public string Profile { get; set; }
    public string MainCpuTarget { get; set; }
    public string RomSet { get; set; }
    public string SpeedPercent { get; set; }
    public string Scale { get; set; }
    public string Border { get; set; }
    public string AudioPreference { get; set; }
    public string KeyMapJson { get; set; }
    public string DiskHome { get; set; }
    public string TapeHome { get; set; }
    public string SnapshotHome { get; set; }
    public string SoundDump { get; set; }
    public bool TurboCore { get; set; }
    public bool ParallelSlices { get; set; }
    public string GameLinkPeers { get; set; }
    public bool GameLinkLanDiscovery { get; set; }
    public string GameLinkPort { get; set; }
    private readonly Configuration.WorkspaceSettings? workspace;

    public SettingsEditor(AppSettings settings)
    {
        workspace = settings.Workspace;
        Theme = settings.Theme;
        Profile = settings.Profile;
        MainCpuTarget = settings.MainCpuTarget;
        RomSet = settings.RomSet;
        SpeedPercent = settings.SpeedPercent.ToString(CultureInfo.InvariantCulture);
        Scale = settings.Scale.ToString(CultureInfo.InvariantCulture);
        Border = settings.Border;
        AudioPreference = settings.AudioPreference;
        DiskHome = settings.DiskHome ?? "";
        TapeHome = settings.TapeHome ?? "";
        SnapshotHome = settings.SnapshotHome ?? "";
        SoundDump = settings.SoundDump ?? "";
        TurboCore = settings.TurboCore;
        ParallelSlices = settings.ParallelSlices;
        GameLinkPeers = settings.GameLinkPeers is { Length: > 0 } peers ? string.Join(", ", peers) : "";
        GameLinkLanDiscovery = settings.GameLinkLanDiscovery;
        GameLinkPort = settings.GameLinkPort.ToString(CultureInfo.InvariantCulture);
        KeyMapJson = JsonSerializer.Serialize(settings.KeyMap, AppSettings.JsonOptions);
    }

    public AppSettings Build()
    {
        if (!int.TryParse(SpeedPercent, NumberStyles.Integer, CultureInfo.InvariantCulture, out var speed)
            || !int.TryParse(Scale, NumberStyles.Integer, CultureInfo.InvariantCulture, out var scale))
            throw new ArgumentException("Speed and scale must be integers.");
        if (!int.TryParse(GameLinkPort, NumberStyles.Integer, CultureInfo.InvariantCulture, out var gameLinkPort))
            throw new ArgumentException("The game-link port must be a number.");
        var parsedPeers = ParsePeers(GameLinkPeers);
        var settings = new AppSettings
        {
            Workspace = workspace,
            Theme = Theme.Trim(),
            Profile = Profile.Trim(),
            MainCpuTarget = MainCpuTarget.Trim(),
            RomSet = RomSet.Trim(),
            SpeedPercent = speed,
            Scale = scale,
            Border = Border.Trim(),
            AudioPreference = AudioPreference.Trim(),
            DiskHome = Home(DiskHome),
            TapeHome = Home(TapeHome),
            SnapshotHome = Home(SnapshotHome),
            SoundDump = Home(SoundDump),
            TurboCore = TurboCore,
            ParallelSlices = ParallelSlices,
            GameLinkPeers = parsedPeers.Length > 0 ? parsedPeers : null,
            GameLinkLanDiscovery = GameLinkLanDiscovery,
            GameLinkPort = gameLinkPort,
            KeyMap = JsonSerializer.Deserialize<Dictionary<string, string>>(KeyMapJson)
                ?? throw new ArgumentException("Key mapping must be a JSON object.")
        };
        settings.Validate();
        return settings;
    }

    private static string[] ParsePeers(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return [];
        var parts = text.Split([',', ';', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return parts.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
    }

    // A blank field clears the home: null (absent), never an empty string.
    private static string? Home(string value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
