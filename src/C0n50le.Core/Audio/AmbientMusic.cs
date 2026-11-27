namespace C0n50le.Core.Audio;

/// <summary>
/// The music under the home, c0n50le's own, made in code: a slow loop in D (Dmaj9, Bm11, Gmaj7♯11, A6sus2) with a warm
/// pad, a deep round bass, a glassy arpeggio with a dotted echo, a breath of air and a soft room. It is rendered over
/// two turns and the second kept, so echoes and room carry across the seam and the loop never clicks.
/// </summary>
public static class AmbientMusic
{
    public const int SampleRate = 22050;
    public const double ChordSeconds = 8.0;

    private static readonly double[][] Chords =
    [
        [146.83, 220.00, 277.18, 329.63, 369.99],   // Dmaj9
        [123.47, 185.00, 220.00, 293.66, 329.63],   // Bm11
        [98.00, 146.83, 246.94, 277.18, 369.99],    // Gmaj7#11
        [110.00, 164.81, 246.94, 277.18, 369.99]    // A6sus2
    ];

    private static readonly double[] Roots = [73.42, 61.74, 49.00, 55.00];

    // The arpeggio: per chord, the notes of its eight eighths (0 = rest), climbing and turning.
    private static readonly double[][] Arpeggio =
    [
        [587.33, 739.99, 880.00, 1108.73, 880.00, 739.99, 659.25, 0],
        [493.88, 587.33, 739.99, 987.77, 880.00, 739.99, 587.33, 0],
        [493.88, 587.33, 739.99, 1108.73, 987.77, 739.99, 554.37, 0],
        [554.37, 659.25, 739.99, 987.77, 880.00, 739.99, 659.25, 493.88]
    ];

    public static double LoopSeconds => Chords.Length * ChordSeconds;

    public static float[] Samples()
    {
        var loop = (int)(LoopSeconds * SampleRate);
        var total = loop * 2;
        var dry = new double[total];
        var chordLength = ChordSeconds * SampleRate;

        for (var i = 0; i < total; i++)
        {
            var t = (double)i / SampleRate;
            var at = i % loop;
            double pad = 0, bass = 0;
            for (var c = 0; c < Chords.Length; c++)
            {
                // Each chord swells in and out, overlapping the next, on the circle of the loop.
                var weight = Swell(at, c * chordLength + chordLength / 2, chordLength * 1.6, loop);
                if (weight <= 0) continue;
                foreach (var f in Chords[c])
                {
                    // Two slightly detuned voices and a soft third harmonic: warm, slowly beating.
                    pad += weight * (Math.Sin(2 * Math.PI * Whole(f) * t) + 0.7 * Math.Sin(2 * Math.PI * Whole(f * 1.004) * t + 0.7)
                                     + 0.12 * Math.Sin(2 * Math.PI * Whole(f * 3) * t));
                }
                bass += weight * (Math.Sin(2 * Math.PI * Whole(Roots[c]) * t) + 0.3 * Math.Sin(2 * Math.PI * Whole(Roots[c] * 2) * t));
            }
            // A slow breath across the whole loop.
            var breathe = 0.82 + 0.18 * Math.Sin(2 * Math.PI * t / LoopSeconds * 2);
            dry[i] = (pad * 0.030 + bass * 0.055) * breathe;
        }

        // The arpeggio: struck glass notes on the eighths, each with a dotted-eighth echo that fades.
        var eighth = chordLength / 8;
        foreach (var turn in new[] { 0, 1 })
            for (var c = 0; c < Chords.Length; c++)
                for (var n = 0; n < 8; n++)
                {
                    var hz = Arpeggio[c][n];
                    if (hz <= 0) continue;
                    var start = turn * loop + (int)(c * chordLength + n * eighth);
                    var gain = n % 2 == 0 ? 0.050 : 0.038;
                    for (var echo = 0; echo < 4; echo++)
                        Pluck(dry, start + (int)(echo * eighth * 1.5), hz, gain * Math.Pow(0.42, echo), echo == 0 ? 1 : 0.6);
                }

        // Air: filtered noise that rises and falls with the chords.
        var random = new Random(11);
        double air = 0;
        for (var i = 0; i < total; i++)
        {
            air += (random.NextDouble() * 2 - 1 - air) * 0.02;
            var swell = 0.5 + 0.5 * Math.Sin(2 * Math.PI * (i % chordLength) / chordLength - Math.PI / 2);
            dry[i] += air * 0.05 * swell;
        }

        var wet = UiSoundSynth.Room(dry, 0.35);
        // The second turn: echoes and room from the first carry into it, exactly as they will when it loops.
        var samples = new float[loop];
        Array.Copy(wet, loop, samples, 0, loop);
        return samples;
    }

    /// <summary>A soft glass pluck: fundamental and a quiet octave, a quick attack and a two-second ring.</summary>
    private static void Pluck(double[] target, int start, double hz, double gain, double brightness)
    {
        var length = Math.Min(target.Length - start, SampleRate * 2);
        for (var i = 0; i < length; i++)
        {
            var t = (double)i / SampleRate;
            var tone = Math.Sin(2 * Math.PI * hz * t) + 0.3 * brightness * Math.Sin(2 * Math.PI * hz * 2.01 * t) * Math.Exp(-t * 6);
            target[start + i] += tone * gain * Math.Min(1, t / 0.004) * Math.Exp(-t * 2.2);
        }
    }

    /// <summary>The nearest frequency with a whole number of cycles in the loop, so the end meets the start without a click.</summary>
    private static double Whole(double frequency) => Math.Max(1, Math.Round(frequency * LoopSeconds)) / LoopSeconds;

    private static double Swell(int i, double centre, double width, int total)
    {
        var distance = Math.Abs(i - centre);
        distance = Math.Min(distance, total - distance);
        return distance >= width / 2 ? 0 : 0.5 + 0.5 * Math.Cos(Math.PI * distance / (width / 2));
    }

    public static byte[] Wav() => Wave.Encode(Samples(), SampleRate);
}
