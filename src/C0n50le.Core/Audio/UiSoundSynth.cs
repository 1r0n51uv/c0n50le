namespace C0n50le.Core.Audio;

/// <summary>The interface sounds.</summary>
public enum UiSound
{
    /// <summary>Focus moved to another item.</summary>
    Move,
    /// <summary>Something was picked, opened or started.</summary>
    Confirm,
    /// <summary>Went back or closed a panel.</summary>
    Back,
    /// <summary>A panel opened over the home (System, a card's options).</summary>
    Open,
    /// <summary>The opening, under the name.</summary>
    Boot
}

/// <summary>
/// c0n50le's own interface sounds, made in code: glassy bell tones (a sine with soft inharmonic partials, the way a
/// struck glass rings), a tiny noise transient for the touch, and a short room so nothing sounds dry. Each is a
/// 16-bit mono WAV.
/// </summary>
public static class UiSoundSynth
{
    public const int SampleRate = 44100;

    /// <summary>One struck note: when it starts, its pitch (gliding to <see cref="To"/>), how long it rings, how loud.</summary>
    private readonly record struct Strike(double At, double Hz, double To, double Ring, double Gain, double Brightness = 1);

    private static (Strike[] Strikes, double Seconds, double Room, double Click) Design(UiSound sound) => sound switch
    {
        // A light glass tick, high and short: moving must never tire the ear.
        UiSound.Move => ([new(0, 1760, 1720, 0.07, 0.20, 0.6)], 0.16, 0.10, 0.05),
        // Two rising notes, a fifth apart: something opens.
        UiSound.Open => ([new(0, 880, 880, 0.18, 0.20), new(0.055, 1318.5, 1318.5, 0.32, 0.22)], 0.55, 0.22, 0.04),
        // A bright major third with a low warm root: a confident "yes".
        UiSound.Confirm => ([new(0, 659.25, 659.25, 0.45, 0.16, 0.7), new(0, 1318.5, 1318.5, 0.30, 0.18),
                             new(0.045, 1661.2, 1661.2, 0.42, 0.20)], 0.75, 0.25, 0.06),
        // Falling and softer: going back.
        UiSound.Back => ([new(0, 1174.7, 1100, 0.14, 0.18, 0.7), new(0.06, 880, 830, 0.24, 0.17, 0.6)], 0.45, 0.18, 0.03),
        // The opening: a rising arpeggio of Dmaj9 that blooms into a held chord.
        _ => ([new(0, 293.66, 293.66, 2.4, 0.11, 0.5), new(0.12, 440, 440, 2.1, 0.11, 0.6), new(0.24, 554.37, 554.37, 1.9, 0.12),
               new(0.36, 659.25, 659.25, 1.8, 0.12), new(0.48, 880, 880, 1.7, 0.13), new(0.62, 1318.5, 1318.5, 1.6, 0.12),
               new(0.62, 146.83, 146.83, 2.4, 0.12, 0.3)], 3.2, 0.45, 0.0)
    };

    public static float[] Samples(UiSound sound)
    {
        var (strikes, seconds, room, click) = Design(sound);
        var total = (int)(seconds * SampleRate);
        var dry = new double[total];
        foreach (var strike in strikes)
        {
            var start = (int)(strike.At * SampleRate);
            double phase = 0, phase2 = 0, phase3 = 0;
            for (var i = start; i < total; i++)
            {
                var t = (i - start) / (double)SampleRate;
                var glide = strike.Hz + (strike.To - strike.Hz) * Math.Min(1, t / 0.05);
                phase += 2 * Math.PI * glide / SampleRate;
                phase2 += 2 * Math.PI * glide * 2.76 / SampleRate;
                phase3 += 2 * Math.PI * glide * 5.40 / SampleRate;
                // Struck glass: the fundamental rings longest, the inharmonic partials fade fast and give the shimmer.
                var tone = Math.Sin(phase)
                           + 0.35 * strike.Brightness * Math.Sin(phase2) * Math.Exp(-t / (strike.Ring * 0.35))
                           + 0.12 * strike.Brightness * Math.Sin(phase3) * Math.Exp(-t / (strike.Ring * 0.15));
                var envelope = Math.Min(1, t / 0.0025) * Math.Exp(-t / strike.Ring);
                dry[i] += tone * envelope * strike.Gain;
            }
        }
        // The touch: a few milliseconds of soft, filtered noise.
        if (click > 0)
        {
            var random = new Random(7);
            double low = 0;
            for (var i = 0; i < Math.Min(total, SampleRate / 120); i++)
            {
                low += (random.NextDouble() * 2 - 1 - low) * 0.35;
                dry[i] += low * click * Math.Exp(-i / (SampleRate * 0.002));
            }
        }
        return Fade(Limit(Room(dry, room), 0.45f));
    }

    /// <summary>Scales the whole sound down when its loudest moment is above <paramref name="peak"/>.</summary>
    private static float[] Limit(float[] samples, float peak)
    {
        var loudest = samples.Length == 0 ? 0 : samples.Max(Math.Abs);
        if (loudest <= peak) return samples;
        var scale = peak / loudest;
        for (var i = 0; i < samples.Length; i++) samples[i] *= scale;
        return samples;
    }

    /// <summary>A small room: a few delayed, damped echoes (a Schroeder-style comb bank) mixed under the dry sound.</summary>
    internal static float[] Room(double[] dry, double amount)
    {
        if (amount <= 0) return [.. dry.Select(sample => (float)sample)];
        int[] delays = [1116, 1356, 1557, 1617];
        var wet = new double[dry.Length];
        foreach (var delay in delays)
        {
            var buffer = new double[delay];
            double damped = 0;
            for (var i = 0; i < dry.Length; i++)
            {
                var echo = buffer[i % delay];
                damped += (echo - damped) * 0.4;
                buffer[i % delay] = dry[i] + damped * 0.72;
                wet[i] += echo / delays.Length;
            }
        }
        var result = new float[dry.Length];
        for (var i = 0; i < dry.Length; i++) result[i] = (float)(dry[i] * (1 - amount * 0.4) + wet[i] * amount);
        return result;
    }

    /// <summary>The last few milliseconds fade out, so no sound ends with a click.</summary>
    private static float[] Fade(float[] samples)
    {
        var tail = Math.Min(samples.Length, SampleRate / 100);
        for (var i = 0; i < tail; i++) samples[samples.Length - 1 - i] *= (float)i / tail;
        return samples;
    }

    public static byte[] Wav(UiSound sound) => Wave.Encode(Samples(sound), SampleRate);
}

/// <summary>Writes samples (-1 to 1) as a 16-bit mono PCM WAV.</summary>
public static class Wave
{
    public static byte[] Encode(float[] samples, int sampleRate)
    {
        var dataLength = samples.Length * 2;
        using var stream = new MemoryStream(44 + dataLength);
        using var writer = new BinaryWriter(stream);
        writer.Write("RIFF"u8);
        writer.Write(36 + dataLength);
        writer.Write("WAVEfmt "u8);
        writer.Write(16);
        writer.Write((short)1);
        writer.Write((short)1);
        writer.Write(sampleRate);
        writer.Write(sampleRate * 2);
        writer.Write((short)2);
        writer.Write((short)16);
        writer.Write("data"u8);
        writer.Write(dataLength);
        foreach (var sample in samples)
            writer.Write((short)Math.Round(Math.Clamp(sample, -1f, 1f) * short.MaxValue));
        writer.Flush();
        return stream.ToArray();
    }
}
