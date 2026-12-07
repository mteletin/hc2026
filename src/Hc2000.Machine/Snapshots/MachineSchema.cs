using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Hc2000.Machine.Expansion;
using Hc2000.Machine.Tape;
using Hc2000.Machine.Tape.Snapshots;

namespace Hc2000.Machine.Snapshots;

/// <summary>The compiled HC2000 machine schema: the exact rosters of
/// stores, components and state tables the logical .hcs file carries, plus their field and value
/// checks. Composition-dependent consistency (rom binding, event/state pairing, device rosters)
/// is enforced by <see cref="MachineSnapshot.Load"/> against the live machine.</summary>
public sealed partial class MachineSchema(MachineProfile profile, HcsWavPolicy? wavPolicy = null)
    : HcsSchema(profile.Name, checked((uint)profile.Version), Definition(profile))
{
    // Both frontier identities validate CPU frontier events and admit the expansion components;
    // the full-X5 file additionally requires the expansion-x5 component, admitted after the loop.
    protected override bool UsesCpuFrontiers => ExpansionSchema.Enabled(profile) || ExpansionSchema.X5(profile);
    private static readonly string[] Components =
        ["drive-a", "drive-b", "fdc", "frame-clock", "keyboard", "memory", "tape", "ula"];

    private static readonly Dictionary<string, string[]> Tables = new(StringComparer.Ordinal)
    {
        ["frame-clock"] = ["completedFrames", "intAsserted"],
        ["ula"] = ["feLatch", "flashInverted", "beeperTick", "beeperSpeaker", "beeperMicrophone", "tapeIn"],
        ["keyboard"] = ["pressed", "joysticks"],
        ["memory"] = ["port7e", "cpm", "shadow"],
        ["tape"] = ["state", "blockIndex", "stage", "pilotConsumed", "nextBit", "half",
            "waveformLevel", "idealTarget", "remaining", "mediaIdentity", "pendingToken"],
        ["fdc"] = ["phase", "mainStatus", "specify1", "specify2", "pcn", "latch", "motorTimerRunning",
            "lastCommand", "lastSt0", "lastSt1", "lastSt2", "lastSt3", "instant", "timing",
            "driveB80TrackJumper", "headLoadedUnits", "pendingInterrupts"],
        ["drive-a"] = ["headPosition", "headLoaded", "motorOn", "rotationOrigin", "writeProtected",
            "diskChanged", "dirtySectors"],
        ["drive-b"] = ["headPosition", "headLoaded", "motorOn", "rotationOrigin", "writeProtected",
            "diskChanged", "dirtySectors"],
    };

    /// <summary>The deterministic profile definition embedded in the file and bound by its
    /// fingerprint: machine identity, turbo, IO policy, memory and video choices.
    /// A file built for a different machine profile fails here with ProfileMismatch.</summary>
    public static JsonElement Definition(MachineProfile p)
    {
        var palette = new JsonArray();
        foreach (var v in p.Video.Palette) palette.Add(JsonValue.Create(v));
        var o = new JsonObject
        {
            ["name"] = p.Name,
            ["version"] = p.Version,
            ["cpuTurboMultiplier"] = p.CpuTurboMultiplier,
            ["io"] = Kebab(p.Io),
            ["memory"] = new JsonObject
            {
                ["romLayout"] = Kebab(p.Memory.RomLayout),
                ["ramBytes"] = p.Memory.RamBytes,
                ["romBytes"] = p.Memory.RomBytes,
                ["shadowRomBytes"] = p.Memory.ShadowRomBytes,
                ["shadowRamBytes"] = p.Memory.ShadowRamBytes,
                ["romProvenance"] = p.Memory.RomProvenance
            },
            ["video"] = new JsonObject
            {
                ["fullRaster"] = p.Video.FullRaster,
                ["palette"] = palette,
                ["flashPeriodNumerator"] = p.Video.FlashPeriodNumerator,
                ["flashPeriodDenominator"] = p.Video.FlashPeriodDenominator
            }
        };
        if (p.Memory.RamPaged is { } paged) o["memory"]!["pagedPolicy"] = paged.PolicyId;
        if (ExpansionSchema.X5(p))
            o["expansionDriverCount"] = p.ExpansionDriverCount;
        if (p.MainCpuArchitecture != Z80.CpuArchitecture.Z80)
            o["mainCpuArchitecture"] = Kebab(p.MainCpuArchitecture);
        if (p.SideCpuArchitecture != Z80.CpuArchitecture.Z80)
            o["sideCpuArchitecture"] = Kebab(p.SideCpuArchitecture);
        return JsonDocument.Parse(o.ToJsonString()).RootElement.Clone();
    }

    private static JsonElement[] Arr(JsonElement e)
    {
        if (e.ValueKind != JsonValueKind.Array) Error(HcsError.InvalidFormat, "array");
        return e.EnumerateArray().ToArray();
    }

    private static string Kebab(System.Enum e)
    {
        string s = e.ToString();
        var sb = new StringBuilder(s.Length + 4);
        for (int i = 0; i < s.Length; i++)
        {
            char c = s[i];
            if (i > 0 && char.IsUpper(c)) sb.Append('-');
            sb.Append(char.ToLowerInvariant(c));
        }
        return sb.ToString();
    }

    protected override void ValidateModels(JsonElement manifest)
    {
        ValidateHddModel(manifest);
        var isX5 = ExpansionSchema.X5(profile);
        ExpansionX5State? x5State = null;
        if (profile.CpNet && !Arr(manifest.GetProperty("components")).Any(c => Id(c.GetProperty("id")) == CpNetStagingSchema.ComponentId))
            Error(HcsError.StateUnsupported, "legacy cpnet staging layout");
        foreach (var o in Arr(manifest.GetProperty("components")))
        {
            string id = Id(o.GetProperty("id"));
            if (!Components.Contains(id)
                && !(HasHdd(profile) && id == HddComponentId)
                && !(profile.CpNet && id == CpNetStagingSchema.ComponentId)
                && !(UsesCpuFrontiers && (id == ExpansionSchema.ComponentId || id == ExpansionX0Schema.ComponentId
                     || (isX5 && (id == ExpansionX5Schema.ComponentId || id == ExpansionX2Schema.ComponentId || id == ExpansionX3Schema.ComponentId || id == ExpansionX4Schema.ComponentId)))))
                Error(HcsError.UnsupportedVersion, "component");
            if (Id(o.GetProperty("modelId")) != id)
                Error(HcsError.UnsupportedVersion, "component");
            var mv = UInt(o.GetProperty("modelVersion"));
            if (id == "fdc" ? mv != 2 : id == "tape" ? mv is not (1 or 2) : mv != 1)
                Error(HcsError.UnsupportedVersion, "component");
            var s = o.GetProperty("state");
            if (id == HddComponentId) continue;
            if (id == CpNetStagingSchema.ComponentId)
            {
                if (!CpNetStagingSchema.Matches(s)) Error(HcsError.StateInconsistent, "cpnet staging layout");
                continue;
            }
            if (id == ExpansionSchema.ComponentId)
            {
                // The compatibility profile validates the step-1 state at the component's position
                // so a malformed state is refused before later components are examined; a full-X5
                // file validates both expansion components together after the loop.
                if (!isX5) _ = ExpansionSchema.Read(manifest);
                continue;
            }
            if (id == ExpansionX5Schema.ComponentId)
            {
                x5State = ExpansionX5Schema.Read(s);
                continue;
            }
            if (id == ExpansionX0Schema.ComponentId)
            {
                _ = ExpansionX0Schema.Read(s);
                continue;
            }
            if (id == ExpansionX2Schema.ComponentId)
            {
                // The console's cells and MODE 1-2's planes are in the card's buffer asset, read at load.
                ExpansionX2Schema.CheckShape(s);
                continue;
            }
            if (id == ExpansionX3Schema.ComponentId)
            {
                _ = ExpansionX3Schema.Read(s);
                continue;
            }
            if (id == ExpansionX4Schema.ComponentId)
            {
                _ = ExpansionX4Schema.Read(s);
                continue;
            }
            if (id == "tape" && mv == 2)
            {
                try { TapeComponentCodec.Read(s); }
                catch (Exception e) when (e is JsonException or ArgumentException or OverflowException)
                { Error(HcsError.InvalidFormat, "tape2"); }
                continue;
            }
            if (id == "memory")
            {
                var memoryFields = Tables[id].ToList();
                if (s.TryGetProperty("paged", out _)) memoryFields.Add("paged");
                if (s.TryGetProperty("z180ExtRamAsset", out var z180Ram))
                {
                    if (z180Ram.ValueKind != JsonValueKind.String) Error(HcsError.InvalidFormat, "z180ExtRamAsset");
                    memoryFields.Add("z180ExtRamAsset");
                }
                if (s.TryGetProperty("ez80ExtRamAsset", out var ez80Ram))
                {
                    if (ez80Ram.ValueKind != JsonValueKind.String) Error(HcsError.InvalidFormat, "ez80ExtRamAsset");
                    memoryFields.Add("ez80ExtRamAsset");
                }
                if (s.TryGetProperty("tapeVolume", out var volumeState))
                {
                    memoryFields.Add("tapeVolume");
                    try
                    {
                        var state = volumeState.Deserialize<TapeVolumeState>() ?? throw new ArgumentException("volume state");
                        if (state.Mounted is { } mounted) TapeVolumeSession.ValidateMetadata(mounted);
                    }
                    catch (Exception e) when (e is JsonException or ArgumentException or OverflowException)
                    { Error(HcsError.InvalidFormat, "tape volume metadata"); }
                }
                Fields(s, memoryFields.ToArray());
            }
            else Fields(s, [.. Tables[id]]);
            switch (id)
            {
                case "frame-clock":
                    Counter(s.GetProperty("completedFrames"));
                    CheckBool(s, "intAsserted");
                    break;
                case "ula":
                    UInt(s.GetProperty("feLatch"), 31); CheckBool(s, "flashInverted");
                    Counter(s.GetProperty("beeperTick"));
                    CheckBool(s, "beeperSpeaker"); CheckBool(s, "beeperMicrophone"); CheckBool(s, "tapeIn");
                    break;
                case "keyboard":
                    CheckKeyArray(s, "pressed", 50, 1);
                    CheckKeyArray(s, "joysticks", 2, 31);
                    break;
                case "memory":
                    UInt(s.GetProperty("port7e"), 15);
                    CheckBool(s, "cpm"); CheckBool(s, "shadow");
                    ValidatePagedState(s);
                    break;
                case "tape":
                    if (Text(s.GetProperty("state")) is not
                        ("unloaded" or "stopped" or "playing" or "at-end"))
                        Error(HcsError.InvalidFormat, "state");
                    UInt(s.GetProperty("blockIndex")); UInt(s.GetProperty("stage"), 6);
                    UInt(s.GetProperty("pilotConsumed")); UInt(s.GetProperty("nextBit"));
                    UInt(s.GetProperty("half"), 1); CheckBool(s, "waveformLevel");
                    Decimal64(s, "idealTarget"); Decimal64(s, "remaining");
                    Counter(s.GetProperty("mediaIdentity")); Counter(s.GetProperty("pendingToken"));
                    break;
                case "fdc":
                    var phase = Text(s.GetProperty("phase"));
                    if (phase is not ("reset" or "command")) Error(HcsError.StateUnsupported, "phase");
                    UInt(s.GetProperty("mainStatus"), 255);
                    UInt(s.GetProperty("specify1"), 255); UInt(s.GetProperty("specify2"), 255);
                    CheckIdArray(s, "pcn", 4);
                    UInt(s.GetProperty("latch"), 31); CheckBool(s, "motorTimerRunning");
                    CheckIdArray(s, "lastCommand", 9);
                    for (int i = 0; i < 4; i++) CheckNullableSt(s, $"lastSt{i}");
                    CheckBool(s, "instant"); CheckBool(s, "driveB80TrackJumper");
                    var timing = s.GetProperty("timing");
                    Fields(timing, "masterHz", "fdcz", "mfmBitsPerSecond", "rpm", "indexPulseMicroseconds");
                    foreach (var p in timing.EnumerateObject()) UInt(p.Value);
                    var units = Arr(s.GetProperty("headLoadedUnits"));
                    long prior = -1;
                    foreach (var u in units) { uint v = UInt(u, 3); if (v <= prior) Error(HcsError.StateInconsistent, "units"); prior = v; }
                    var pi = s.GetProperty("pendingInterrupts");
                    foreach (var p in pi.EnumerateArray()) { UInt(p.GetProperty("s"), 255); UInt(p.GetProperty("c"), 255); }
                    break;
                case "drive-a":
                case "drive-b":
                    UInt(s.GetProperty("headPosition")); CheckBool(s, "headLoaded");
                    CheckBool(s, "motorOn"); Counter(s.GetProperty("rotationOrigin"));
                    CheckBool(s, "writeProtected"); CheckBool(s, "diskChanged");
                    foreach (var d in Arr(s.GetProperty("dirtySectors")))
                    {
                        Fields(d, "c", "s", "i");
                        UInt(d.GetProperty("c"), 101); UInt(d.GetProperty("s"), 1); UInt(d.GetProperty("i"), 28);
                    }
                    break;
            }
        }
        var step1Present = Arr(manifest.GetProperty("components")).Any(c => Id(c.GetProperty("id")) == ExpansionSchema.ComponentId);
        if (UsesCpuFrontiers && !step1Present)
            Error(HcsError.StateInconsistent, "expansion component");
        if (UsesCpuFrontiers && step1Present && isX5)
        {
            // The full-X5 file is admitted only once BOTH components pass: the step-1
            // component with the X5 context (main event bound to the main map's fault,
            // driver events excluded, root pending checked against the driver roster) and
            // the cross-component ownership/timing admission. The compatibility profile
            // already validated the step-1 state at the component's position above.
            if (x5State is null) Error(HcsError.StateInconsistent, "expansion-x5 component");
            if (x5State!.Drivers.Length != profile.ExpansionDriverCount)
                Error(HcsError.StateInconsistent, "expansion-x5 roster");
            try
            {
                var step1 = ExpansionSchema.Read(manifest, true, x5State);
                ExpansionX5Schema.ValidateHcs(step1, x5State!, manifest);
            }
            catch (HcsException e) { Error(e.Error, "expansion-x5 admission"); }
        }
        if (Arr(manifest.GetProperty("pendingOutput")).Length != 0)
            Error(HcsError.StateUnsupported, "pendingOutput");
    }

    private static void CheckBool(JsonElement e, string k)
    {
        if (e.GetProperty(k).ValueKind is not (JsonValueKind.True or JsonValueKind.False))
            Error(HcsError.InvalidFormat, k);
    }

    private static void CheckKeyArray(JsonElement e, string k, int count, uint max)
    {
        var items = Arr(e.GetProperty(k));
        if (items.Length != count) Error(HcsError.InvalidFormat, k);
        foreach (var item in items) UInt(item, max);
    }

    private static void CheckIdArray(JsonElement e, string k, int maxCount)
    {
        var items = Arr(e.GetProperty(k));
        if (items.Length > maxCount) Error(HcsError.InvalidFormat, k);
        foreach (var item in items) UInt(item, 255);
    }

    private static void CheckNullableSt(JsonElement e, string k)
    {
        var p = e.GetProperty(k);
        if (p.ValueKind == JsonValueKind.Null) return;
        UInt(p, 255);
    }

    /// <summary>Signed decimal64 string (the tape ideal position and remaining numerator may be negative).</summary>
    private static void Decimal64(JsonElement e, string k)
    {
        string v = Text(e.GetProperty(k));
        if (System.Text.RegularExpressions.Regex.IsMatch(v, "\\A-?(?:0|[1-9][0-9]*)\\z", System.Text.RegularExpressions.RegexOptions.CultureInvariant)
            && long.TryParse(v, NumberStyles.None, CultureInfo.InvariantCulture, out _)) return;
        Error(HcsError.InvalidFormat, k);
    }
}
