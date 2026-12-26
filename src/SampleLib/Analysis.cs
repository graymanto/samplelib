using System.Collections.Concurrent;

namespace SampleLib;

// Opt-in audio analysis, stored per sample and file version: a feature vector for "sounds like"
// searches, a content fingerprint for duplicates, and a tempo and key for loops whose names and
// headers give none. Names, headers and manual values always win over what is detected here.
public static class Analysis
{
    public const int Version = 2;

    public sealed record Result(string Content, double[] Features, double? Bpm, string? Key);

    // Feature groups and their weights, so one large group cannot drown out the rest.
    private static readonly (int Count, double Weight)[] Groups = [(12, 1.0), (12, 0.5), (5, 1.4), (4, 1.6)];
    public static readonly double[] Weights = Groups.SelectMany(g => Enumerable.Repeat(g.Weight, g.Count)).ToArray();

    private const int Rate = 22050,
        Size = 2048,
        Hop = 512,
        Bands = 40;

    public static Result? Run(Sample sample)
    {
        if (sample.Resolved == null || Audio.Read(sample.Resolved, 30) is not { } audio || audio.Signal.Length == 0)
            return null;
        var (signal, rate) = Audio.Reduce(audio.Signal, audio.Rate, Rate);
        var spectra = Audio.Spectra(signal, Size, Hop);
        var features = Features(signal, rate, spectra, audio.Duration);

        double? bpm = null;
        string? key = null;
        // Detected values are measured again; values from names, headers or by hand are kept.
        bool Detected(string field) => sample.Detected?.Contains(field) == true;
        if (sample.Type == "loop" && (sample.Bpm == null || Detected("bpm")))
            bpm = Tempo(spectra, rate, audio.Duration);
        if (sample.Type == "loop" && (string.IsNullOrEmpty(sample.Key) || Detected("key")) && Jam.Role(sample) is "bass" or "music" or "vocal")
            key = Key(signal, rate);
        return new(audio.Content, features, bpm, key);
    }

    // Analyses the samples in parallel; the catalogue is written from the calling thread.
    public static List<(Sample Sample, Result? Result)> RunAll(IReadOnlyList<Sample> samples)
    {
        var results = new ConcurrentBag<(int, Sample, Result?)>();
        Parallel.For(0, samples.Count, new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, Environment.ProcessorCount - 1) }, i =>
        {
            Result? r = null;
            try
            {
                r = Run(samples[i]);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or OverflowException)
            {
                Console.Error.WriteLine($"{samples[i].Relative}: {ex.Message}");
            }
            results.Add((i, samples[i], r));
        });
        return results.OrderBy(x => x.Item1).Select(x => (x.Item2, x.Item3)).ToList();
    }

    // Timbre (mel-cepstrum mean and spread), spectral shape, and envelope/rhythm, 33 values.
    private static double[] Features(float[] signal, int rate, double[][] spectra, double duration)
    {
        int bins = Size / 2 + 1;
        var filters = MelFilters(rate, bins);
        var frames = spectra.Length;
        var mfcc = new double[frames][];
        var centroid = new double[frames];
        var flatness = new double[frames];
        var rolloff = new double[frames];
        var energy = new double[frames];
        for (int f = 0; f < frames; f++)
        {
            var p = spectra[f];
            var mel = new double[Bands];
            for (int b = 0; b < Bands; b++)
            {
                double sum = 0;
                foreach (var (k, w) in filters[b])
                    sum += w * p[k] * p[k];
                mel[b] = Math.Log(sum + 1e-10);
            }
            mfcc[f] = Dct(mel, 13);

            double total = 0,
                weighted = 0,
                logSum = 0;
            for (int k = 1; k < bins; k++)
            {
                double power = p[k] * p[k];
                total += power;
                weighted += power * Math.Log2((double)k * rate / Size);
                logSum += Math.Log(power + 1e-12);
            }
            energy[f] = total;
            centroid[f] = total > 0 ? weighted / total : 0;
            flatness[f] = total > 0 ? Math.Exp(logSum / (bins - 1)) / (total / (bins - 1)) : 0;
            double running = 0;
            int r = bins - 1;
            for (int k = 1; k < bins; k++)
            {
                running += p[k] * p[k];
                if (running >= total * 0.85)
                {
                    r = k;
                    break;
                }
            }
            rolloff[f] = Math.Log2(Math.Max(1, (double)r * rate / Size));
        }

        // Frames well below the loudest are silence or tails: leave them out of timbre averages.
        double loudest = energy.Max();
        var active = Enumerable.Range(0, frames).Where(f => energy[f] > loudest * 1e-4).ToList();
        if (active.Count == 0)
            active = Enumerable.Range(0, frames).ToList();

        double Mean(Func<int, double> v) => active.Average(v);
        double Spread(Func<int, double> v)
        {
            double m = Mean(v);
            return Math.Sqrt(active.Average(f => (v(f) - m) * (v(f) - m)));
        }

        var result = new List<double>();
        for (int c = 1; c <= 12; c++)
            result.Add(Mean(f => mfcc[f][c]));
        for (int c = 1; c <= 12; c++)
            result.Add(Spread(f => mfcc[f][c]));
        result.Add(Mean(f => centroid[f]));
        result.Add(Spread(f => centroid[f]));
        result.Add(Mean(f => flatness[f]));
        result.Add(Mean(f => rolloff[f]));
        int crossings = 0;
        for (int i = 1; i < signal.Length; i++)
            if ((signal[i - 1] >= 0) != (signal[i] >= 0))
                crossings++;
        result.Add(Math.Log(1 + crossings / Math.Max(1e-3, (double)signal.Length / rate)));

        // Envelope: attack, decay, how many hits per second, and length.
        int peak = Array.IndexOf(energy, loudest);
        double hop = (double)Hop / rate;
        int decay = peak;
        while (decay < frames - 1 && energy[decay] > loudest * 0.01)
            decay++;
        var onsets = Slicer.Onsets(new Decoded(signal, rate, duration, ""), 0.5).Count;
        result.Add(Math.Log(0.005 + peak * hop));
        result.Add(Math.Log(0.005 + (decay - peak) * hop));
        result.Add(Math.Log(1 + onsets / Math.Max(0.1, Math.Min(duration, 30))));
        result.Add(Math.Log(0.05 + duration));
        return result.Select(v => double.IsFinite(v) ? Math.Round(v, 4) : 0).ToArray();
    }

    private static List<(int Bin, double Weight)>[] MelFilters(int rate, int bins)
    {
        static double Mel(double hz) => 2595 * Math.Log10(1 + hz / 700);
        static double Hz(double mel) => 700 * (Math.Pow(10, mel / 2595) - 1);
        double lo = Mel(40),
            hi = Mel(Math.Min(10000, rate / 2.0));
        var edges = Enumerable.Range(0, Bands + 2).Select(i => Hz(lo + (hi - lo) * i / (Bands + 1))).ToArray();
        var filters = new List<(int, double)>[Bands];
        for (int b = 0; b < Bands; b++)
        {
            filters[b] = [];
            for (int k = 1; k < bins; k++)
            {
                double hz = (double)k * rate / Size;
                double w = hz < edges[b] || hz > edges[b + 2] ? 0
                    : hz <= edges[b + 1] ? (hz - edges[b]) / (edges[b + 1] - edges[b])
                    : (edges[b + 2] - hz) / (edges[b + 2] - edges[b + 1]);
                if (w > 0)
                    filters[b].Add((k, w));
            }
        }
        return filters;
    }

    private static double[] Dct(double[] x, int count)
    {
        var y = new double[count];
        for (int k = 0; k < count; k++)
        {
            double sum = 0;
            for (int n = 0; n < x.Length; n++)
                sum += x[n] * Math.Cos(Math.PI * k * (n + 0.5) / x.Length);
            y[k] = sum / x.Length;
        }
        return y;
    }

    // A loop is cut to whole bars, so its tempo is a power-of-two beat count over its length; of
    // those in a usual range, the one the hits repeat at most strongly. None when nothing fits.
    public static double? Tempo(double[][] spectra, int rate, double duration)
    {
        if (duration < 1 || spectra.Length < 8)
            return null;
        var novelty = new double[spectra.Length];
        for (int f = 1; f < spectra.Length; f++)
        {
            double sum = 0;
            for (int k = 1; k < spectra[f].Length; k++)
                sum += Math.Max(0, Math.Log(1 + 100 * spectra[f][k]) - Math.Log(1 + 100 * spectra[f - 1][k]));
            novelty[f] = sum;
        }
        double mean = novelty.Average();
        for (int f = 0; f < novelty.Length; f++)
            novelty[f] -= mean;

        double frame = (double)Hop / rate;
        double At(double lag)
        {
            int l = (int)Math.Round(lag);
            if (l < 1 || l >= novelty.Length / 2)
                return 0;
            double sum = 0,
                norm = 0;
            for (int f = 0; f < novelty.Length; f++)
            {
                if (f + l < novelty.Length)
                    sum += novelty[f] * novelty[f + l];
                norm += novelty[f] * novelty[f];
            }
            return norm > 0 ? sum / norm : 0;
        }
        // Repetition at the beat, and more weakly at two and four beats.
        double Periodicity(double bpm) => At(60 / bpm / frame) + 0.5 * At(120 / bpm / frame) + 0.25 * At(240 / bpm / frame);

        // Measured on the library's named loops: with these limits about nine in ten detected
        // tempos are exact and most of the rest are half or double, which still plays in time.
        var options = new[] { 2, 4, 8, 16, 32, 64, 128 }
            .Select(beats => beats * 60 / duration)
            .Where(bpm => bpm is >= 70 and <= 180)
            .Select(bpm => (bpm, score: Periodicity(bpm) + (bpm is >= 85 and <= 150 ? 0.2 : 0)))
            .OrderByDescending(x => x.score)
            .ToList();
        if (options.Count == 0 || options[0].score < 0.7 || (options.Count > 1 && options[0].score - options[1].score < 0.2))
            return null;
        double best = options[0].bpm;
        return Math.Abs(best - Math.Round(best)) < 0.05 ? Math.Round(best) : Math.Round(best, 2);
    }

    // Albrecht–Shanahan key profiles against the loop's pitch-class energy (spectral peaks of a
    // fine 8192-point analysis). A short loop often leans on one chord, so a key is given only when
    // it clearly beats every key that is not its relative: on the library's named loops about
    // nine in ten such keys fit, but only a few loops are clear enough.
    private static readonly double[] Major = [.238, .006, .111, .006, .137, .094, .016, .214, .009, .080, .008, .081];
    private static readonly double[] Minor = [.220, .006, .104, .123, .019, .103, .012, .214, .062, .022, .061, .052];
    private static readonly string[] Names = ["C", "C#", "D", "Eb", "E", "F", "F#", "G", "Ab", "A", "Bb", "B"];

    public static string? Key(float[] signal, int rate)
    {
        const int size = 8192;
        var chroma = new double[12];
        foreach (var p in Audio.Spectra(signal, size, size / 4))
            for (int k = 2; k < p.Length - 1; k++)
            {
                double hz = (double)k * rate / size;
                if (hz < 50 || hz > 2500 || p[k] < p[k - 1] || p[k] < p[k + 1])
                    continue;
                chroma[((int)Math.Round(12 * Math.Log2(hz / 440)) + 9 + 1200) % 12] += p[k];
            }
        if (chroma.Sum() <= 0)
            return null;
        for (int i = 0; i < 12; i++)
            chroma[i] = Math.Sqrt(chroma[i]);

        static double Correlation(double[] a, double[] b, int shift)
        {
            double ma = a.Average(),
                mb = b.Average(),
                num = 0,
                da = 0,
                db = 0;
            for (int i = 0; i < 12; i++)
            {
                double x = a[(i + shift) % 12] - ma,
                    y = b[i] - mb;
                num += x * y;
                da += x * x;
                db += y * y;
            }
            return num / Math.Sqrt(da * db + 1e-12);
        }

        var scores = new List<(int Pitch, bool Minor, double R)>();
        for (int t = 0; t < 12; t++)
        {
            scores.Add((t, false, Correlation(chroma, Major, t)));
            scores.Add((t, true, Correlation(chroma, Minor, t)));
        }
        scores = scores.OrderByDescending(s => s.R).ToList();
        var best = scores[0];
        var rival = scores.Skip(1).First(s => !Jam.Compatible((best.Pitch, best.Minor), (s.Pitch, s.Minor)));
        if (best.R - rival.R < 0.3)
            return null;
        return Names[best.Pitch] + (best.Minor ? " minor" : " major");
    }

    // Standardised feature vectors for distance: each value by the catalogue's mean and spread.
    public sealed class Space
    {
        private readonly double[] mean,
            spread;
        public readonly double Scale;

        public Space(IEnumerable<double[]> vectors)
        {
            var list = vectors.Where(v => v.Length == Weights.Length).ToList();
            int n = Weights.Length;
            mean = new double[n];
            spread = new double[n];
            if (list.Count == 0)
            {
                Array.Fill(spread, 1);
                Scale = 1;
                return;
            }
            for (int i = 0; i < n; i++)
            {
                mean[i] = list.Average(v => v[i]);
                spread[i] = Math.Sqrt(list.Average(v => (v[i] - mean[i]) * (v[i] - mean[i])));
                if (spread[i] < 1e-9)
                    spread[i] = 1;
            }
            // Two typical, unrelated samples sit about this far apart.
            Scale = Math.Sqrt(2 * Weights.Sum());
        }

        public double Distance(double[] a, double[] b)
        {
            if (a.Length != Weights.Length || b.Length != Weights.Length)
                return double.MaxValue;
            double sum = 0;
            for (int i = 0; i < a.Length; i++)
            {
                double d = (a[i] - b[i]) / spread[i];
                sum += Weights[i] * d * d;
            }
            return Math.Sqrt(sum);
        }
    }
}
