namespace Hc2000.Asm.Fraghold;

/// <summary>
/// FRAGHOLD's sounds (hc2000-3d-game, spec section 10): all our own, synthesized here from tones, sweeps, noise and
/// decays, never sampled from anything. Signed 8-bit at 11,025 bytes a second (the X3's period 1,608). The bank
/// (FRAGHOLD.SND) is what the game copies into the X3's sample pages from 896 on: a 256-byte table, then the sounds,
/// each starting on a 16-byte boundary. The table: "FHS", 1, the count, then 8 bytes a sound: its offset in the bank
/// (u32), its length (u16), 1 when it loops, its volume (0-64).
/// </summary>
public static class FragholdSounds
{
    public const int Rate = 11025, Period = 1608, TableBytes = 256;

    /// <summary>The sounds, in the game's order (SND_* in FRAGHOLD.ASM).</summary>
    public static readonly string[] Names =
    [
        "pistol", "shotgun", "nail", "grenade", "rocket", "lightning", "explosion", "bounce",
        "jump", "pain", "death", "item", "weapon", "power", "respawn", "frag",
    ];

    public static byte[] Bank()
    {
        var sounds = Names.Select(Make).ToList();
        var bank = new List<byte>(new byte[TableBytes]);
        var table = new List<byte> { (byte)'F', (byte)'H', (byte)'S', 1, (byte)sounds.Count };
        foreach (var (samples, loops, volume) in sounds)
        {
            while (bank.Count % 16 != 0) bank.Add(0);
            var at = bank.Count;
            table.AddRange(BitConverter.GetBytes(at));
            table.AddRange(BitConverter.GetBytes((ushort)samples.Length));
            table.Add((byte)(loops ? 1 : 0));
            table.Add((byte)volume);
            bank.AddRange(samples.Select(s => (byte)(sbyte)s));
        }
        if (table.Count > TableBytes) throw new InvalidOperationException("too many sounds for the table");
        for (var i = 0; i < table.Count; i++) bank[i] = table[i];
        return [.. bank];
    }

    private static (sbyte[] Samples, bool Loops, int Volume) Make(string name)
    {
        var noise = new Noise(name.Aggregate(17u, (h, c) => h * 31 + c));
        double[] s = name switch
        {
            "pistol" => Mix(Burst(noise, 0.07, 0.015), Tone(0.07, 140, 70, 0.02, 0.6)),
            "shotgun" => Mix(Lowpass(Burst(noise, 0.22, 0.06), 0.5), Tone(0.2, 90, 50, 0.05, 0.7)),
            "nail" => Mix(Burst(noise, 0.035, 0.008, 0.5), Tone(0.035, 1300, 1100, 0.01, 0.4)),
            "grenade" => Mix(Tone(0.12, 160, 70, 0.04, 0.9), Burst(noise, 0.06, 0.02, 0.3)),
            "rocket" => Mix(Lowpass(Swell(noise, 0.3), 0.3), Tone(0.3, 70, 110, 0.15, 0.4)),
            "lightning" => Buzz(noise, 0.2, 110),
            "explosion" => Mix(Lowpass(Burst(noise, 0.8, 0.22), 0.25), Tone(0.5, 70, 35, 0.15, 0.9)),
            "bounce" => Tone(0.05, 900, 850, 0.012, 0.6),
            "jump" => Tone(0.09, 220, 420, 0.05, 0.35),
            "pain" => Saw(0.16, 170, 130, 0.08, 0.6),
            "death" => Saw(0.5, 220, 55, 0.25, 0.7),
            "item" => Concat(Tone(0.07, 880, 880, 0.05, 0.5), Tone(0.09, 1320, 1320, 0.05, 0.5)),
            "weapon" => Mix(Burst(noise, 0.05, 0.015, 0.6), Tone(0.14, 620, 600, 0.05, 0.5)),
            "power" => Concat(Tone(0.08, 440, 440, 0.06, 0.4), Tone(0.08, 554, 554, 0.06, 0.4), Tone(0.08, 659, 659, 0.06, 0.4),
                Tone(0.14, 880, 880, 0.08, 0.5)),
            "respawn" => Shimmer(0.4),
            "frag" => Concat(Tone(0.08, 988, 988, 0.06, 0.45), Tone(0.16, 1319, 1319, 0.1, 0.45)),
            _ => throw new ArgumentException(name),
        };
        var peak = Math.Max(1e-6, s.Max(Math.Abs));
        var samples = s.Select(v => (sbyte)Math.Clamp((int)Math.Round(v / peak * 110), -127, 127)).ToArray();
        return (samples, name == "lightning", name is "explosion" or "death" ? 64 : name == "lightning" ? 40 : 52);
    }

    // --- the pieces ---

    private sealed class Noise(uint state)
    {
        public double Next()
        {
            state ^= state << 13; state ^= state >> 17; state ^= state << 5;
            return (state & 0xFFFF) / 32768.0 - 1;
        }
    }

    private static int N(double seconds) => (int)(seconds * Rate);

    /// <summary>Noise, decaying over the time constant tau.</summary>
    private static double[] Burst(Noise noise, double seconds, double tau, double gain = 1) =>
        Enumerable.Range(0, N(seconds)).Select(i => gain * noise.Next() * Math.Exp(-i / (tau * Rate))).ToArray();

    /// <summary>Noise growing then falling (a rocket's whoosh).</summary>
    private static double[] Swell(Noise noise, double seconds) =>
        Enumerable.Range(0, N(seconds)).Select(i => noise.Next() * Math.Sin(Math.PI * i / N(seconds))).ToArray();

    /// <summary>A sine sweeping from f0 to f1, decaying over tau.</summary>
    private static double[] Tone(double seconds, double f0, double f1, double tau, double gain)
    {
        var n = N(seconds);
        var phase = 0.0;
        var result = new double[n];
        for (var i = 0; i < n; i++)
        {
            phase += 2 * Math.PI * (f0 + (f1 - f0) * i / n) / Rate;
            result[i] = gain * Math.Sin(phase) * Math.Exp(-i / (tau * Rate)) * Math.Min(1, i / 20.0);
        }
        return result;
    }

    /// <summary>A sawtooth sweeping from f0 to f1 with a slow wobble, decaying over tau (a voice's grunt).</summary>
    private static double[] Saw(double seconds, double f0, double f1, double tau, double gain)
    {
        var n = N(seconds);
        var phase = 0.0;
        var result = new double[n];
        for (var i = 0; i < n; i++)
        {
            var f = (f0 + (f1 - f0) * i / n) * (1 + 0.04 * Math.Sin(2 * Math.PI * 7 * i / Rate));
            phase = (phase + f / Rate) % 1;
            result[i] = gain * (2 * phase - 1) * Math.Exp(-i / (tau * Rate)) * Math.Min(1, i / 40.0);
        }
        return Lowpass(result, 0.4);
    }

    /// <summary>A buzz: a square at f, roughened by noise; whole cycles, so it loops cleanly.</summary>
    private static double[] Buzz(Noise noise, double seconds, double f)
    {
        var cycles = Math.Max(1, (int)Math.Round(seconds * f));
        var n = (int)Math.Round(cycles * Rate / f);
        return Lowpass(Enumerable.Range(0, n).Select(i => (Math.Sin(2 * Math.PI * f * i / Rate) >= 0 ? 0.6 : -0.6) + 0.4 * noise.Next()).ToArray(), 0.5);
    }

    /// <summary>Three sines climbing together, tremolo on them (a respawn's shimmer).</summary>
    private static double[] Shimmer(double seconds)
    {
        var n = N(seconds);
        var result = new double[n];
        double p1 = 0, p2 = 0, p3 = 0;
        for (var i = 0; i < n; i++)
        {
            var t = (double)i / n;
            p1 += 2 * Math.PI * (500 + 600 * t) / Rate;
            p2 += 2 * Math.PI * (750 + 900 * t) / Rate;
            p3 += 2 * Math.PI * (1000 + 1200 * t) / Rate;
            result[i] = (Math.Sin(p1) + Math.Sin(p2) + Math.Sin(p3)) / 3 * (0.6 + 0.4 * Math.Sin(2 * Math.PI * 18 * i / Rate)) *
                Math.Sin(Math.PI * t);
        }
        return result;
    }

    private static double[] Lowpass(double[] s, double k)
    {
        var result = new double[s.Length];
        double y = 0;
        for (var i = 0; i < s.Length; i++) result[i] = y += k * (s[i] - y);
        return result;
    }

    private static double[] Mix(params double[][] parts)
    {
        var n = parts.Max(p => p.Length);
        return Enumerable.Range(0, n).Select(i => parts.Sum(p => i < p.Length ? p[i] : 0)).ToArray();
    }

    private static double[] Concat(params double[][] parts) => parts.SelectMany(p => p).ToArray();
}
