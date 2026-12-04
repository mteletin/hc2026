namespace Hc2000.App.Configuration;

/// <summary>Per-machine App display polish choice (display stage only; never changes the machine's frame).</summary>
public enum DisplayPolishMode
{
    /// <summary>Original machine pixels with no upscaler, colour calibration or CRT look.</summary>
    PixelExact = 0,
    /// <summary>Calibrated HC2000 period-monitor colours with xBR pixel-art edge smoothing (default).</summary>
    Smooth = 1,
    /// <summary>Calibrated HC2000 period-monitor colours with CRT scanlines, RGB shadow mask, slight curvature and glow.</summary>
    Crt = 2,
    /// <summary>Calibrated colours with both xBR pixel-art edge smoothing and the CRT look.</summary>
    SmoothCrt = 3
}

/// <summary>Per-machine CRT phosphor persistence (fade-out lag when lit pixels turn dark).</summary>
public enum PhosphorFadeMode
{
    /// <summary>No phosphor persistence; pixels turn off immediately (default).</summary>
    Off = 0,
    /// <summary>Short persistence (~2 frames, 128/256 per-frame decay) for subtle phosphor feel.</summary>
    Low = 1,
    /// <summary>Longer persistence (~4 frames, 181/256 per-frame decay, twice Low's half-life) like older screens.</summary>
    Heavy = 2
}

/// <summary>Canonical names, parsing, validation and decay constants for App display polish choices.</summary>
public static class DisplayPolishOptions
{
    public const string PixelExact = "pixel-exact";
    public const string Smooth = "smooth";
    public const string Crt = "crt";
    public const string SmoothCrt = "smooth-crt";
    public const string DefaultDisplay = Smooth;

    public const string PhosphorOff = "off";
    public const string PhosphorLow = "low";
    public const string PhosphorHeavy = "heavy";
    public const string DefaultPhosphorFade = PhosphorOff;

    public const int LowDecayNumerator = 128;   // 128/256 = 0.5000 (~1 frame half-life, ~2 frames to <25%)
    public const int HeavyDecayNumerator = 181; // 181/256 = 0.70703125 (~2 frames half-life, ~4 frames to <25%; 2x Low)

    public static bool IsDefaultDisplay(string? value) =>
        string.IsNullOrWhiteSpace(value) || string.Equals(value.Trim(), DefaultDisplay, StringComparison.Ordinal);

    public static bool IsDefaultPhosphorFade(string? value) =>
        string.IsNullOrWhiteSpace(value) || string.Equals(value.Trim(), DefaultPhosphorFade, StringComparison.Ordinal);

    public static void ValidateDisplay(string? value)
    {
        if (value is not (PixelExact or Smooth or Crt or SmoothCrt))
            throw new ArgumentException("Display choice must be pixel-exact, smooth, crt or smooth-crt.");
    }

    public static void ValidatePhosphorFade(string? value)
    {
        if (value is not (PhosphorOff or PhosphorLow or PhosphorHeavy))
            throw new ArgumentException("Phosphor fade must be off, low or heavy.");
    }

    public static DisplayPolishMode ParseDisplay(string? value) => value?.Trim() switch
    {
        PixelExact => DisplayPolishMode.PixelExact,
        Crt => DisplayPolishMode.Crt,
        SmoothCrt => DisplayPolishMode.SmoothCrt,
        _ => DisplayPolishMode.Smooth
    };

    public static string FormatDisplay(DisplayPolishMode mode) => mode switch
    {
        DisplayPolishMode.PixelExact => PixelExact,
        DisplayPolishMode.Crt => Crt,
        DisplayPolishMode.SmoothCrt => SmoothCrt,
        _ => Smooth
    };

    public static string DisplayLabel(DisplayPolishMode mode) => mode switch
    {
        DisplayPolishMode.PixelExact => "Pixel-exact",
        DisplayPolishMode.Crt => "CRT",
        DisplayPolishMode.SmoothCrt => "Smooth + CRT",
        _ => "Smooth"
    };

    public static PhosphorFadeMode ParsePhosphorFade(string? value) => value?.Trim() switch
    {
        PhosphorLow => PhosphorFadeMode.Low,
        PhosphorHeavy => PhosphorFadeMode.Heavy,
        _ => PhosphorFadeMode.Off
    };

    public static string FormatPhosphorFade(PhosphorFadeMode mode) => mode switch
    {
        PhosphorFadeMode.Low => PhosphorLow,
        PhosphorFadeMode.Heavy => PhosphorHeavy,
        _ => PhosphorOff
    };

    public static string PhosphorLabel(PhosphorFadeMode mode) => mode switch
    {
        PhosphorFadeMode.Low => "Low",
        PhosphorFadeMode.Heavy => "Heavy",
        _ => "Off"
    };

    public static int DecayNumerator(PhosphorFadeMode mode) => mode switch
    {
        PhosphorFadeMode.Low => LowDecayNumerator,
        PhosphorFadeMode.Heavy => HeavyDecayNumerator,
        _ => 0
    };

    public static float DecayFactor(PhosphorFadeMode mode) => DecayNumerator(mode) / 256f;
}
