namespace SampleLib;

// Fundamental-frequency estimate for short tonal one-shots, used only when the name and WAV
// chunks give no root note. YIN (de Cheveigné & Kawahara 2002) over several windows after the
// attack; the estimate is kept only when the windows agree and the periodicity is clear.
public static class Pitch
{
    private const int Window = 2048;
    private const double Threshold = 0.12;

    public static double? Detect(string path)
    {
        try
        {
            if (Audio.Read(path, 3.0) is not { } audio || audio.Rate < 8000)
                return null;
            // Work near 11–24 kHz: enough for fundamentals up to ~2 kHz, and fast.
            var (signal, rate) = Audio.Reduce(audio.Signal, audio.Rate, 16000);
            return Estimate(signal, rate, 0, signal.Length, Window, rate / 25, Window * 2);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or EndOfStreamException)
        {
            return null;
        }
    }

    // A part of a signal, such as one slice of a loop (times in seconds). Slices are short, so the
    // attack skipped is shorter and the windows halve when two of the usual would not fit: notes of
    // about a tenth of a second or more are measured. Chords and noise give no clear pitch: null.
    public static double? Detect(float[] signal, int rate, double start, double end)
    {
        int from = Math.Clamp((int)(start * rate), 0, signal.Length),
            to = Math.Clamp((int)(end * rate), from, signal.Length);
        int skip = rate / 40,
            window = Window;
        // The largest window that two half-overlapping estimates fit in.
        while (window > Window / 4 && to - from < skip + window / 2 + window + Math.Min(window, rate / 30) + 1)
            window /= 2;
        double? yin = Estimate(signal, rate, from, to, window, skip, window + Math.Min(window, rate / 30) + 1);
        // Two notes at once (a melody over a drone) share a long period, so YIN hears one low note
        // that is not there: D2 under F#4 and D4. A real note has energy at its own frequency or the
        // octave above; without it, the strongest note that is in the sound wins.
        var spectrum = Spectrum(signal, rate, from + skip, to);
        if (spectrum == null)
            return yin;
        if (yin is { } f && Strength(spectrum, rate, f) >= 0.25)
            return yin;
        // With no period at all, only a note that stands well clear of the rest counts: drum hits
        // often have a peak, but rarely one sixty times the spectrum's median.
        return Predominant(spectrum, rate, yin != null ? 15 : 60);
    }

    private const int Fft = 16384;

    // Magnitudes of the segment (up to a second), windowed and zero-padded so peaks can be read to
    // about a hertz; normalised to the strongest between 50 Hz and 2 kHz.
    private static double[]? Spectrum(float[] signal, int rate, int from, int to)
    {
        int length = Math.Min(Math.Min(to, signal.Length) - from, Fft);
        if (length < 256)
            return null;
        var buffer = new System.Numerics.Complex[Fft];
        for (int i = 0; i < length; i++)
            buffer[i] = signal[from + i] * (0.5 - 0.5 * Math.Cos(2 * Math.PI * i / length));
        Audio.Fft(buffer);
        var m = new double[Fft / 2];
        for (int k = 0; k < m.Length; k++)
            m[k] = buffer[k].Magnitude;
        double top = 0;
        for (int k = Bin(50, rate); k <= Bin(2000, rate); k++)
            top = Math.Max(top, m[k]);
        if (top <= 0)
            return null;
        for (int k = 0; k < m.Length; k++)
            m[k] /= top;
        return m;
    }

    private static int Bin(double hz, int rate) => Math.Clamp((int)Math.Round(hz * Fft / rate), 0, Fft / 2 - 1);

    // The strongest magnitude within a quarter tone of hz.
    private static double Near(double[] m, int rate, double hz)
    {
        double best = 0;
        for (int k = Bin(hz * 0.9715, rate); k <= Bin(hz * 1.0293, rate); k++)
            best = Math.Max(best, m[k]);
        return best;
    }

    // How much of the sound sits at a note's own frequency or the octave above.
    private static double Strength(double[] m, int rate, double hz) => Math.Max(Near(m, rate, hz), Near(m, rate, 2 * hz));

    // The note heard most: among the strongest peaks, the one whose own harmonics add up the most
    // (so a note beats its own octave above). Only a peak clear of the median by clarity counts.
    private static double? Predominant(double[] m, int rate, double clarity)
    {
        int lo = Bin(50, rate), hi = Bin(2000, rate);
        var peaks = new List<int>();
        for (int k = lo + 1; k < hi; k++)
            if (m[k] >= 0.2 && m[k] > m[k - 1] && m[k] >= m[k + 1])
                peaks.Add(k);
        var floor = m[lo..hi].Order().ElementAt((hi - lo) / 2);
        double? best = null;
        double score = 0;
        foreach (var k in peaks.OrderByDescending(k => m[k]).Take(8))
        {
            // Parabolic interpolation for the peak's frequency.
            double a = m[k - 1], b = m[k], c = m[k + 1];
            double shift = a - 2 * b + c != 0 ? 0.5 * (a - c) / (a - 2 * b + c) : 0;
            double hz = (k + shift) * rate / Fft;
            if (m[k] < floor * clarity)
                continue;
            double sum = 0;
            double[] weights = [1, 0.8, 0.6, 0.5, 0.4, 0.35];
            for (int h = 1; h <= weights.Length && h * hz < rate / 2.0; h++)
                sum += weights[h - 1] * Near(m, rate, h * hz);
            if (sum > score)
                (score, best) = (sum, hz);
        }
        return best;
    }

    // YIN over up to four half-overlapping windows after the attack (the loudest point of the first
    // second, plus skip): kept only when at least two windows agree within a quarter tone. Reach:
    // the samples one window needs after its start.
    private static double? Estimate(float[] signal, int rate, int from, int to, int window, int skip, int reach)
    {
        if (to - from <= 0)
            return null;
        int peak = from;
        for (int i = from + 1; i < Math.Min(to, from + rate); i++)
            if (Math.Abs(signal[i]) > Math.Abs(signal[peak]))
                peak = i;
        if (Math.Abs(signal[peak]) < 1e-3)
            return null;

        int start = peak + skip;
        var estimates = new List<double>();
        for (int w = 0; w < 4; w++)
        {
            int offset = start + w * window / 2;
            if (offset + reach > to)
                break;
            if (Yin(signal, offset, rate, window) is { } f)
                estimates.Add(f);
        }

        if (estimates.Count < 2)
            return null;

        estimates.Sort();
        double median = estimates[estimates.Count / 2];
        // All windows within a quarter tone of the median.
        if (estimates.Any(f => Math.Abs(12 * Math.Log2(f / median)) > 0.5))
            return null;

        return median;
    }

    public static int Note(double hz) => (int)Math.Round(69 + 12 * Math.Log2(hz / 440));

    private static double? Yin(float[] x, int offset, int rate, int window)
    {
        int maxLag = Math.Min(window, rate / 30); // down to 30 Hz, or what the window allows
        int minLag = Math.Max(2, rate / 2000); // up to 2 kHz
        var d = new double[maxLag + 1];
        for (int tau = 1; tau <= maxLag; tau++)
        {
            double sum = 0;
            for (int i = 0; i < window; i++)
            {
                double delta = x[offset + i] - x[offset + i + tau];
                sum += delta * delta;
            }
            d[tau] = sum;
        }

        // Cumulative mean normalised difference.
        double running = 0;
        var cmnd = new double[maxLag + 1];
        cmnd[0] = 1;
        for (int tau = 1; tau <= maxLag; tau++)
        {
            running += d[tau];
            cmnd[tau] = running > 0 ? d[tau] * tau / running : 1;
        }

        for (int tau = minLag; tau < maxLag; tau++)
        {
            if (cmnd[tau] >= Threshold)
                continue;
            while (tau + 1 < maxLag && cmnd[tau + 1] < cmnd[tau])
                tau++;

            // Parabolic interpolation around the minimum.
            double a = cmnd[tau - 1], b = cmnd[tau], c = cmnd[tau + 1];
            double shift = (a - 2 * b + c) != 0 ? 0.5 * (a - c) / (a - 2 * b + c) : 0;
            double hz = rate / (tau + shift);
            return hz is >= 30 and <= 2000 ? hz : null;
        }

        return null;
    }
}
