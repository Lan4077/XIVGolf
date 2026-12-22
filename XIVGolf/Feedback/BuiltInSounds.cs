using System;

namespace XIVGolf.Feedback;

/// <summary>
/// Small sounds the plugin makes itself (no game file, no .wav): played through <see cref="CustomSoundPlayer"/> like a
/// sound pack file. Chosen per event like any other sound (Sounds debug tab), so a game sound can replace them.
/// One family: dry, short, made of wood, hands and paper, the sounds of a caddie's yardage book rather than of a UI.
/// </summary>
public static class BuiltInSounds
{
    /// <summary>A short, quiet wooden "tock" for locking the power.</summary>
    public const string Tick = "tick";

    /// <summary>One light hand clap for a good shot (not a crowd: the player's own caddie).</summary>
    public const string Clap = "clap";

    /// <summary>A pencil scratching a score into the card.</summary>
    public const string Pencil = "pencil";

    /// <summary>Every built-in sound, for the event table and the browser.</summary>
    public static readonly string[] All = { Tick, Clap, Pencil };

    /// <summary>The key the sound is cached under in <see cref="CustomSoundPlayer"/> (never a real file path).</summary>
    public static string Key(string name) => "builtin:" + name;

    /// <summary>The sound's samples (44.1 kHz stereo float, interleaved), or null for an unknown name.</summary>
    public static float[]? Render(string name) => name switch
    {
        Tick => RenderTick(),
        Clap => RenderClap(),
        Pencil => RenderPencil(),
        _ => null,
    };

    /// <summary>
    /// A single dry clap: a 1 ms crack then band-passed noise (about 1.1–2.4 kHz, the palm cavity) dying in ~25 ms,
    /// with a softer echo of the second hand 9 ms later. ~120 ms, peak about -8 dB.
    /// </summary>
    private static float[] RenderClap()
    {
        const int rate = 44100;
        var n = (int)(rate * 0.12f);
        var mono = new float[n];
        var random = new Random(11);
        float lp1 = 0f, lp2 = 0f;
        for (var i = 0; i < n; i++)
        {
            var t = i / (float)rate;
            var noise = ((float)random.NextDouble() * 2f) - 1f;

            // Band-pass by the difference of two one-pole low-passes (2.4 kHz and 1.1 kHz).
            lp1 += (noise - lp1) * 0.30f;
            lp2 += (noise - lp2) * 0.15f;
            var band = lp1 - lp2;
            var env = MathF.Exp(-t / 0.025f) + (t > 0.009f ? 0.45f * MathF.Exp(-(t - 0.009f) / 0.02f) : 0f);
            var crack = t < 0.001f ? noise * 0.6f : 0f;
            mono[i] = (band * 3f * env) + crack;
        }

        return ToStereo(mono, 0.4f);
    }

    /// <summary>
    /// A pencil writing a short number: three quick strokes of high, grainy noise (3–7 kHz, paper and graphite) with
    /// small gaps, ~300 ms, quiet (peak about -12 dB) so it sits under the score sound.
    /// </summary>
    private static float[] RenderPencil()
    {
        const int rate = 44100;
        var n = (int)(rate * 0.3f);
        var mono = new float[n];
        var random = new Random(23);
        float lp1 = 0f, lp2 = 0f;
        (float Start, float Length)[] strokes = { (0.00f, 0.07f), (0.10f, 0.05f), (0.18f, 0.09f) };
        for (var i = 0; i < n; i++)
        {
            var t = i / (float)rate;
            var noise = ((float)random.NextDouble() * 2f) - 1f;
            lp1 += (noise - lp1) * 0.65f;
            lp2 += (noise - lp2) * 0.35f;
            var band = lp1 - lp2;

            var env = 0f;
            foreach (var (start, length) in strokes)
            {
                if (t < start || t > start + length)
                    continue;
                var u = (t - start) / length;
                env = MathF.Sin(MathF.PI * u); // each stroke swells and fades
            }

            // Graphite grain: a fast, uneven flutter on the stroke.
            var grain = 0.6f + (0.4f * MathF.Abs(MathF.Sin(2f * MathF.PI * 63f * t * (1f + (0.3f * MathF.Sin(9f * t))))));
            mono[i] = band * env * grain;
        }

        return ToStereo(mono, 0.25f);
    }

    /// <summary>Normalises <paramref name="mono"/> to <paramref name="peakTarget"/> and interleaves it as stereo.</summary>
    private static float[] ToStereo(float[] mono, float peakTarget)
    {
        var peak = 0f;
        foreach (var v in mono)
            peak = MathF.Max(peak, MathF.Abs(v));
        var gain = peak > 0f ? peakTarget / peak : 0f;
        var samples = new float[mono.Length * 2];
        for (var i = 0; i < mono.Length; i++)
        {
            samples[2 * i] = mono[i] * gain;
            samples[(2 * i) + 1] = mono[i] * gain;
        }

        return samples;
    }

    /// <summary>
    /// Two damped partials (a small wooden block: 1.25 kHz body, 2.9 kHz knock) plus a 2 ms noise click for the
    /// attack, ~70 ms long, peak about -6 dB. Deterministic (fixed noise seed).
    /// </summary>
    private static float[] RenderTick()
    {
        const int rate = 44100;
        var n = (int)(rate * 0.07f);
        var samples = new float[n * 2];
        var random = new Random(7);
        var peak = 0f;
        var mono = new float[n];
        for (var i = 0; i < n; i++)
        {
            var t = i / (float)rate;
            var attack = MathF.Min(1f, t / 0.0008f);
            var body = MathF.Sin(2f * MathF.PI * 1250f * t) * MathF.Exp(-t / 0.016f);
            var knock = 0.45f * MathF.Sin(2f * MathF.PI * 2900f * t) * MathF.Exp(-t / 0.007f);
            var click = t < 0.002f ? 0.35f * ((float)random.NextDouble() * 2f - 1f) * (1f - (t / 0.002f)) : 0f;
            mono[i] = attack * (body + knock + click);
            peak = MathF.Max(peak, MathF.Abs(mono[i]));
        }

        var gain = peak > 0f ? 0.5f / peak : 0f;
        for (var i = 0; i < n; i++)
        {
            samples[2 * i] = mono[i] * gain;
            samples[(2 * i) + 1] = mono[i] * gain;
        }

        return samples;
    }
}
