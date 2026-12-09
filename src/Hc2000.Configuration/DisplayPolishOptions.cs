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
    SmoothCrt = 3,
    /// <summary>Calibrated colours upscaled 4x with ordered Bayer sub-pixel dithering between neighbouring pixels.</summary>
    Dithered4x = 4,
    /// <summary>Calibrated colours upscaled 8x with ordered Bayer sub-pixel dithering between neighbouring pixels.</summary>
    Dithered8x = 5,
    /// <summary>4x ordered Bayer sub-pixel dithering combined with the CRT look.</summary>
    Dithered4xCrt = 6,
    /// <summary>8x ordered Bayer sub-pixel dithering combined with the CRT look.</summary>
    Dithered8xCrt = 7
}

/// <summary>Per-machine CRT phosphor persistence (fade-out lag when lit pixels turn dark).</summary>
public enum PhosphorFadeMode
{
    /// <summary>No phosphor persistence; pixels turn off immediately (default).</summary>
    Off = 0,
    /// <summary>Short persistence (~2 frames, 128/256 per-frame decay) for subtle phosphor feel.</summary>
    Low = 1,
    /// <summary>Longer persistence (~4 frames, 181/256 per-frame decay, twice Low's half-life) like older screens.</summary>
    Heavy = 2,
    /// <summary>Medium persistence (~3 frames, 158/256 per-frame decay) between Low and Heavy.</summary>
    Medium = 3
}

/// <summary>Canonical names, parsing, validation and decay constants for App display polish choices.</summary>
public static class DisplayPolishOptions
{
    public const string PixelExact = "pixel-exact";
    public const string Smooth = "smooth";
    public const string Dithered4x = "dithered-4x";
    public const string Dithered8x = "dithered-8x";
    public const string Crt = "crt";
    public const string SmoothCrt = "smooth-crt";
    public const string Dithered4xCrt = "dithered-4x-crt";
    public const string Dithered8xCrt = "dithered-8x-crt";
    public const string DefaultDisplay = Smooth;

    public const string PhosphorOff = "off";
    public const string PhosphorLow = "low";
    public const string PhosphorMedium = "medium";
    public const string PhosphorHeavy = "heavy";
    public const string DefaultPhosphorFade = PhosphorOff;

    public const int LowDecayNumerator = 128;    // 128/256 = 0.5000 (~1 frame half-life, ~2 frames to <25%)
    public const int MediumDecayNumerator = 158; // 158/256 = 0.6172 (~1.44 frame half-life, ~3 frames to <25%)
    public const int HeavyDecayNumerator = 181;  // 181/256 = 0.70703125 (~2 frames half-life, ~4 frames to <25%; 2x Low)

    public static bool IsDefaultDisplay(string? value) =>
        string.IsNullOrWhiteSpace(value) || string.Equals(value.Trim(), DefaultDisplay, StringComparison.Ordinal);

    public static bool IsDefaultPhosphorFade(string? value) =>
        string.IsNullOrWhiteSpace(value) || string.Equals(value.Trim(), DefaultPhosphorFade, StringComparison.Ordinal);

    public static bool IsValidDisplay(string? value) =>
        value is PixelExact or Smooth or Dithered4x or Dithered8x or Crt or SmoothCrt or Dithered4xCrt or Dithered8xCrt;

    public static bool IsValidPhosphorFade(string? value) =>
        value is PhosphorOff or PhosphorLow or PhosphorMedium or PhosphorHeavy;

    public static void ValidateDisplay(string? value)
    {
        if (!IsValidDisplay(value))
            throw new ArgumentException("Display choice must be pixel-exact, smooth, dithered-4x, dithered-8x, crt, smooth-crt, dithered-4x-crt or dithered-8x-crt.");
    }

    public static void ValidatePhosphorFade(string? value)
    {
        if (!IsValidPhosphorFade(value))
            throw new ArgumentException("Phosphor fade must be off, low, medium or heavy.");
    }

    public static bool UsesSmooth(DisplayPolishMode mode) =>
        mode is DisplayPolishMode.Smooth or DisplayPolishMode.SmoothCrt;

    public static int DitherFactor(DisplayPolishMode mode) => mode switch
    {
        DisplayPolishMode.Dithered4x or DisplayPolishMode.Dithered4xCrt => 4,
        DisplayPolishMode.Dithered8x or DisplayPolishMode.Dithered8xCrt => 8,
        _ => 0
    };

    public static bool UsesCrt(DisplayPolishMode mode) =>
        mode is DisplayPolishMode.Crt or DisplayPolishMode.SmoothCrt or DisplayPolishMode.Dithered4xCrt or DisplayPolishMode.Dithered8xCrt;

    public static DisplayPolishMode ParseDisplay(string? value) => value?.Trim() switch
    {
        PixelExact => DisplayPolishMode.PixelExact,
        Dithered4x => DisplayPolishMode.Dithered4x,
        Dithered8x => DisplayPolishMode.Dithered8x,
        Crt => DisplayPolishMode.Crt,
        SmoothCrt => DisplayPolishMode.SmoothCrt,
        Dithered4xCrt => DisplayPolishMode.Dithered4xCrt,
        Dithered8xCrt => DisplayPolishMode.Dithered8xCrt,
        _ => DisplayPolishMode.Smooth
    };

    public static string FormatDisplay(DisplayPolishMode mode) => mode switch
    {
        DisplayPolishMode.PixelExact => PixelExact,
        DisplayPolishMode.Dithered4x => Dithered4x,
        DisplayPolishMode.Dithered8x => Dithered8x,
        DisplayPolishMode.Crt => Crt,
        DisplayPolishMode.SmoothCrt => SmoothCrt,
        DisplayPolishMode.Dithered4xCrt => Dithered4xCrt,
        DisplayPolishMode.Dithered8xCrt => Dithered8xCrt,
        _ => Smooth
    };

    public static string DisplayLabel(DisplayPolishMode mode) => mode switch
    {
        DisplayPolishMode.PixelExact => "Pixel-exact",
        DisplayPolishMode.Dithered4x => "Dithered 4x",
        DisplayPolishMode.Dithered8x => "Dithered 8x",
        DisplayPolishMode.Crt => "CRT",
        DisplayPolishMode.SmoothCrt => "Smooth + CRT",
        DisplayPolishMode.Dithered4xCrt => "Dithered 4x + CRT",
        DisplayPolishMode.Dithered8xCrt => "Dithered 8x + CRT",
        _ => "Smooth"
    };

    public static PhosphorFadeMode ParsePhosphorFade(string? value) => value?.Trim() switch
    {
        PhosphorLow => PhosphorFadeMode.Low,
        PhosphorMedium => PhosphorFadeMode.Medium,
        PhosphorHeavy => PhosphorFadeMode.Heavy,
        _ => PhosphorFadeMode.Off
    };

    public static string FormatPhosphorFade(PhosphorFadeMode mode) => mode switch
    {
        PhosphorFadeMode.Low => PhosphorLow,
        PhosphorFadeMode.Medium => PhosphorMedium,
        PhosphorFadeMode.Heavy => PhosphorHeavy,
        _ => PhosphorOff
    };

    public static string PhosphorLabel(PhosphorFadeMode mode) => mode switch
    {
        PhosphorFadeMode.Low => "Low",
        PhosphorFadeMode.Medium => "Medium",
        PhosphorFadeMode.Heavy => "Heavy",
        _ => "Off"
    };

    public static int DecayNumerator(PhosphorFadeMode mode) => mode switch
    {
        PhosphorFadeMode.Low => LowDecayNumerator,
        PhosphorFadeMode.Medium => MediumDecayNumerator,
        PhosphorFadeMode.Heavy => HeavyDecayNumerator,
        _ => 0
    };

    public static float DecayFactor(PhosphorFadeMode mode) => DecayNumerator(mode) / 256f;
}
