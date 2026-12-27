using System.Numerics;

namespace SampleLib;

// Cuts a loop into hits without touching the file: each slice is a start and end time in the
// original, its pitch when it has a clear one, and a guess at what it is. A drum loop's slices are
// kinds of hit; a tonal loop's (one whose slices are mostly clear notes, and not a drum sound) are
// "note" or "other". Layout "order" puts every slice on its own note; "kit" keeps one or two
// distinct hits of each kind on General MIDI drum notes; "notes" puts each pitch found on its own
// MIDI note, so the slices play as an instrument; "sounds" puts each distinct sound on its own
// note from the start note, for percussion that General MIDI has no place for. Every slice says which note replays it (Plays,
// -1 for none) and, with a tempo, its beat, so a MIDI pattern can rebuild the loop.
public static class Slicer
{
    public sealed record Options(
        string Mode = "transients",
        double Sensitivity = 0.5,
        int Division = 16,
        List<double>? At = null,
        string Layout = "order",
        int Max = 64,
        int StartNote = 36,
        double? Bpm = null,
        double Distinct = 0.5
    );

    // Note: where this slice sits on the pads (null when a kit uses another hit of its kind instead).
    // Plays: the note that sounds this slice, or the kit's closest hit, in a pattern; -1 for none.
    // Hz and Pitch: its fundamental and nearest MIDI note, when it has one clear pitch.
    // Tail: where its sound ends, after which it is silent (48 dB below its peak) until the next cut.
    public sealed record Slice(
        int Index,
        double Start,
        double End,
        double? Beat,
        string Kind,
        int? Note,
        int Plays,
        double Level,
        double? Strength,
        double? Hz = null,
        int? Pitch = null,
        double? Tail = null
    );

    public sealed record Result(
        string Id,
        string Name,
        string? File,
        double Duration,
        double? Bpm,
        double? Beats,
        string Mode,
        double Sensitivity,
        int Division,
        string Layout,
        bool Truncated,
        bool Tonal,
        List<Slice> Slices
    );

    public static readonly string[] Kinds = ["kick", "snare", "hat", "open hat", "percussion", "note", "other"];

    private const int Rate = 22050,
        Size = 1024,
        Hop = 128;

    public static Result Run(Sample sample, Decoded audio, Options o)
    {
        if (o.Mode is not ("transients" or "grid"))
            throw new ArgumentException("Mode must be transients or grid");
        if (o.Layout is not ("order" or "kit" or "notes" or "sounds"))
            throw new ArgumentException("Layout must be order, kit, notes or sounds");
        if (o.Division is not (1 or 2 or 4 or 8 or 16 or 32))
            throw new ArgumentException("Division must be 1, 2, 4, 8, 16 or 32");
        if (o.Max is < 1 or > 128)
            throw new ArgumentException("Max must be 1–128");

        double? bpm = o.Bpm ?? sample.Bpm;
        if (bpm is <= 0)
            bpm = null;
        double duration = (double)audio.Signal.Length / audio.Rate;
        var strengths = new Dictionary<double, double>();
        List<double> starts;

        if (o.At is { Count: > 0 })
            starts = o.At.Where(t => t >= 0 && t < duration).Select(t => Math.Round(t, 4)).Distinct().Order().ToList();
        else if (o.Mode == "grid")
        {
            if (bpm == null)
                throw new ArgumentException("Grid slicing needs a tempo: the loop has none, so pass --bpm");
            double step = 60.0 / bpm.Value * 4 / o.Division;
            starts = [];
            for (int k = 0; k * step < duration - 0.01; k++)
                starts.Add(ZeroCrossing(audio, k * step));
        }
        else
        {
            starts = [];
            foreach (var (time, strength) in Onsets(audio, o.Sensitivity))
            {
                double start = Refine(audio, time);
                if (starts.Count > 0 && start - starts[^1] < 0.03)
                    continue;
                starts.Add(start);
                strengths[start] = strength;
            }
            // Sound before the first hit (a pickup or a hit cut at the loop start) is a slice too.
            if (starts.Count == 0 || (starts[0] > 0.02 && Rms(audio, 0, starts[0]) > Peak(audio) * 0.05))
                starts.Insert(0, 0);
            else if (starts[0] <= 0.02)
                starts[0] = 0;
        }

        if (starts.Count == 0)
            starts.Add(0);
        bool truncated = starts.Count > o.Max;
        if (truncated)
            starts = starts.Take(o.Max).ToList();

        var (reduced, rate) = Audio.Reduce(audio.Signal, audio.Rate, Rate);
        var (tonal16, rate16) = Audio.Reduce(audio.Signal, audio.Rate, 16000);
        double loudest = Math.Max(1e-9, Peak(audio));
        var (slices, shapes) = Measure(starts);
        string instrument = sample.Instrument ?? "";
        bool tonal = Tonal(slices);

        // A legato line has notes with no new attack: in a tonal loop found by its hits, a cut goes
        // where the pitch moves to another steady note too.
        if (tonal && o.Mode == "transients" && o.At is not { Count: > 0 })
        {
            var more = PitchChanges(tonal16, rate16, starts, duration).Select(t => ZeroCrossing(audio, t)).ToHashSet();
            if (more.Count > 0)
            {
                var all = starts.Concat(more).Order().Take(o.Max).ToList();
                var (cut, _) = Measure(all);
                // A cut stays only when the note after it is a clear one other than the note before.
                var kept = all.Where((t, k) => !more.Contains(t) || (k > 0 && cut[k].Pitch is { } p && cut[k - 1].Pitch is { } q && p != q)).ToList();
                if (kept.Count > starts.Count)
                {
                    starts = kept;
                    (slices, shapes) = Measure(starts);
                    tonal = Tonal(slices);
                }
            }
        }

        (List<Slice>, List<double[]>) Measure(List<double> starts)
        {
        var slices = new List<Slice>();
        var shapes = new List<double[]>();
        for (int i = 0; i < starts.Count; i++)
        {
            double start = starts[i],
                end = i + 1 < starts.Count ? starts[i + 1] : duration;
            double level = 20 * Math.Log10(Math.Max(1e-9, Peak(audio, start, end) / loudest));
            var (kind, shape) = Classify(reduced, rate, start, end);
            shapes.Add(shape);
            double? hz = Pitch.Detect(tonal16, rate16, start, end);
            slices.Add(
                new(
                    i,
                    Math.Round(start, 5),
                    Math.Round(end, 5),
                    bpm is { } b ? Math.Round(start * b / 60, 4) : null,
                    kind,
                    null,
                    0,
                    Math.Round(level, 1),
                    strengths.TryGetValue(start, out var s) ? Math.Round(s, 3) : null,
                    hz is { } f ? Math.Round(f, 2) : null,
                    hz is { } g ? Math.Clamp(Pitch.Note(g), 0, 127) : null,
                    Math.Round(Tail(audio, start, end), 5)
                )
            );
        }
        return (slices, shapes);
        }

        // Tonal: named as an instrument other than a drum sound (bass, piano, synth…: chord loops
        // give few clear notes), unless fewer than two in five slices hold a clear note and the hits
        // sound like a beat (two or more of kick, snare and hats); with no such name, at least two in
        // five slices hold one clear note. Its slices are then notes, or "other" for chords, noise and anything
        // without one pitch.
        bool Tonal(List<Slice> slices)
        {
            int pitched = slices.Count(x => x.Pitch != null);
            bool beat = pitched * 5 < slices.Count * 2 && slices.Select(x => x.Kind).Where(k => k is "kick" or "snare" or "hat" or "open hat").Distinct().Count() >= 2;
            return Metadata.IsUnpitched(instrument) ? false
                : instrument is not ("" or "unknown" or "fx") ? !beat
                : pitched * 5 >= slices.Count * 2;
        }
        // A kit treats every loop as drums, so a loop misjudged as tonal still makes one.
        if (tonal && o.Layout != "kit")
            slices = slices.Select(x => x with { Kind = x.Pitch != null ? "note" : "other" }).ToList();

        slices = o.Layout switch
        {
            "order" => slices.Select((x, i) => x with { Note = Math.Min(127, o.StartNote + i), Plays = Math.Min(127, o.StartNote + i) }).ToList(),
            "notes" => Notes(slices),
            "sounds" => Sounds(slices, shapes, o.StartNote, o.Distinct),
            _ => Kit(slices, shapes),
        };
        return new(
            sample.Id,
            sample.Name,
            sample.Resolved,
            Math.Round(audio.Duration, 5),
            bpm,
            bpm is { } t ? Math.Round(audio.Duration * t / 60, 3) : null,
            o.At is { Count: > 0 } ? "manual" : o.Mode,
            o.Sensitivity,
            o.Division,
            o.Layout,
            truncated,
            tonal,
            slices
        );
    }

    private static readonly (string Kind, int[] Notes)[] KitNotes =
    [
        ("kick", [36, 35]),
        ("snare", [38, 40]),
        ("hat", [42, 44]),
        ("open hat", [46]),
        ("percussion", [37, 39, 41, 43]),
    ];

    // One or more hits of each kind on General MIDI notes: the cleanest whole hit first, then others
    // only when they sound clearly different from those already chosen. Every slice plays the
    // chosen hit of its kind that sounds most like it.
    private static List<Slice> Kit(List<Slice> slices, List<double[]> shapes)
    {
        double Distance(int a, int b) => Math.Sqrt(shapes[a].Zip(shapes[b], (x, y) => (x - y) * (x - y)).Sum());
        // In a loop the loudest kick is usually one with a clap or snare on top, so the best hit is
        // the one whose new energy sits most in its own kind's bands (shape: low, low-mid, mid, high),
        // among those within 12 dB of the loudest. Hits cut short under 80 ms are a last resort.
        static double Purity(string kind, double[] shape) =>
            kind switch
            {
                "kick" => shape[0] - shape[2] - shape[3],
                "snare" => shape[1] + shape[2] - shape[0] - shape[3] / 2,
                "hat" or "open hat" => shape[3] - shape[0] - shape[1],
                _ => 1 - shape[0] - shape[3],
            };
        double Quality(Slice s, double loudest) =>
            Purity(s.Kind, shapes[s.Index]) - (s.Level < loudest - 12 ? 2 : 0) - (s.End - s.Start < 0.08 ? 4 : 0);

        var note = new int?[slices.Count];
        // Kinds with no drum notes (a tonal loop's notes) are left out.
        var plays = Enumerable.Repeat(-1, slices.Count).ToArray();
        foreach (var (kind, notes) in KitNotes)
        {
            var members = slices.Where(s => s.Kind == kind).Select(s => s.Index).ToList();
            if (members.Count == 0)
                continue;
            double loudest = members.Max(i => slices[i].Level);
            var chosen = new List<int> { members.MaxBy(i => Quality(slices[i], loudest)) };
            while (chosen.Count < notes.Length)
            {
                var next = members.Where(i => !chosen.Contains(i)).Select(i => (i, d: chosen.Min(c => Distance(i, c)))).Where(x => x.d > 0.3).OrderByDescending(x => x.d + Quality(slices[x.i], loudest) / 4).FirstOrDefault();
                if (next == default)
                    break;
                chosen.Add(next.i);
            }
            for (int k = 0; k < chosen.Count; k++)
                note[chosen[k]] = notes[k];
            foreach (var i in members)
                plays[i] = note[chosen.MinBy(c => Distance(i, c))]!.Value;
        }
        return slices.Select(s => s with { Note = note[s.Index], Plays = plays[s.Index] }).ToList();
    }

    // Each distinct sound on its own note from startNote, lowest sounding first. Whole, loud hits
    // are tried first; a slice becomes a new sound when it is far enough from every one chosen
    // (its bands, brightness, noise and ring, and its pitch when both have one). Distinct 0..1:
    // higher tells more sounds apart. Every slice plays the closest sound.
    private static List<Slice> Sounds(List<Slice> slices, List<double[]> shapes, int startNote, double distinct)
    {
        double apart = 0.6 - 0.5 * Math.Clamp(distinct, 0, 1);
        double Distance(Slice a, Slice b)
        {
            double d = Math.Sqrt(shapes[a.Index].Zip(shapes[b.Index], (x, y) => (x - y) * (x - y)).Sum());
            if (a.Pitch is { } pa && b.Pitch is { } pb)
                d += Math.Min(1.0, Math.Abs(pa - pb) / 12.0) * 0.5;
            else if (a.Pitch.HasValue != b.Pitch.HasValue)
                d += 0.15;
            return d;
        }
        var chosen = new List<Slice>();
        foreach (var x in slices.OrderByDescending(x => Math.Min(0.4, x.End - x.Start) * 2 + x.Level / 12))
        {
            if (chosen.Count >= 24)
                break;
            if (chosen.All(c => Distance(x, c) > apart))
                chosen.Add(x);
        }
        var order = chosen.OrderBy(c => shapes[c.Index][4]).Select(c => c.Index).ToList();
        int NoteOf(int index) => Math.Min(127, startNote + order.IndexOf(index));
        return slices
            .Select(x =>
            {
                var closest = chosen.MinBy(c => Distance(x, c))!;
                return x with { Note = order.Contains(x.Index) ? NoteOf(x.Index) : null, Plays = NoteOf(closest.Index) };
            })
            .ToList();
    }

    // Each pitch found on its own MIDI note: the longest take of it, then the loudest, is the sound
    // (a whole note rather than one cut short by the next); the other takes play it. Slices with no
    // clear pitch are left out.
    private static List<Slice> Notes(List<Slice> slices)
    {
        var sources = slices
            .Where(x => x.Pitch != null)
            .GroupBy(x => x.Pitch!.Value)
            .ToDictionary(g => g.Key, g => g.MaxBy(x => Math.Min(1.0, x.End - x.Start) + x.Level / 40)!.Index);
        return slices
            .Select(x =>
                x.Pitch is { } p
                    ? x with { Note = sources[p] == x.Index ? p : null, Plays = p }
                    : x with { Note = null, Plays = -1 }
            )
            .ToList();
    }

    // Spectral flux with log-compressed magnitudes, peaks above a moving median. Sensitivity 1
    // finds quiet ghost notes, 0 only the strongest hits.
    public static List<(double Time, double Strength)> Onsets(Decoded audio, double sensitivity)
    {
        var (signal, rate) = Audio.Reduce(audio.Signal, audio.Rate, Rate);
        if (signal.Length < Size)
            return [];
        var spectra = Audio.Spectra(signal, Size, Hop);
        // Log-spaced bands, so a kick's few low bins count as much as a hat's many high ones.
        const int bands = 24;
        var edges = Enumerable.Range(0, bands + 1).Select(b => Math.Max(1, (int)Math.Round(40.0 * Math.Pow(10000.0 / 40, (double)b / bands) * Size / rate))).ToArray();
        double[] Banded(double[] p)
        {
            var e = new double[bands];
            for (int b = 0; b < bands; b++)
            {
                int lo = edges[b],
                    hi = Math.Max(lo + 1, edges[b + 1]);
                for (int k = lo; k < hi && k < p.Length; k++)
                    e[b] += p[k];
                e[b] = Math.Log(1 + 100 * e[b] / (hi - lo));
            }
            return e;
        }
        var banded = spectra.Select(Banded).ToArray();
        var novelty = new double[spectra.Length];
        for (int f = 1; f < spectra.Length; f++)
        {
            double sum = 0;
            for (int b = 0; b < bands; b++)
                sum += Math.Max(0, banded[f][b] - banded[f - 1][b]);
            novelty[f] = sum;
        }
        double max = novelty.Max();
        if (max <= 0)
            return [];
        for (int f = 0; f < novelty.Length; f++)
            novelty[f] /= max;

        double delta = 0.02 + 0.4 * (1 - Math.Clamp(sensitivity, 0, 1));
        int wide = Math.Max(1, (int)(0.12 * rate / Hop)),
            near = Math.Max(1, (int)(0.03 * rate / Hop)),
            gap = Math.Max(1, (int)(0.045 * rate / Hop));
        var result = new List<(double, double)>();
        int last = -gap;
        for (int f = 1; f < novelty.Length - 1; f++)
        {
            double v = novelty[f];
            if (v < delta || f - last < gap)
                continue;
            bool peak = true;
            for (int k = Math.Max(0, f - near); k <= Math.Min(novelty.Length - 1, f + near) && peak; k++)
                if (novelty[k] > v || (novelty[k] == v && k < f))
                    peak = false;
            if (!peak)
                continue;
            var window = novelty[Math.Max(0, f - wide)..Math.Min(novelty.Length, f + wide + 1)].Order().ToArray();
            if (v < window[window.Length / 2] + delta)
                continue;
            // Log-compressed flux jumps as soon as a hit enters the window, at its end.
            result.Add(((f * Hop + Size - Hop / 2) / (double)rate, v));
            last = f;
        }
        return result;
    }

    // Moves a detected onset to just before the hit's rise, on a zero crossing, so it starts clean:
    // the steepest rise of the 1 ms envelope near it, then back to where that rise began.
    private static double Refine(Decoded audio, double time)
    {
        var x = audio.Signal;
        int rate = audio.Rate,
            ms = Math.Max(1, rate / 1000);
        int from = Math.Max(0, (int)((time - 0.05) * rate)),
            to = Math.Min(x.Length, (int)((time + 0.02) * rate));
        int count = (to - from) / ms;
        if (count < 8)
            return Math.Max(0, time);

        var env = new double[count];
        for (int b = 0; b < count; b++)
        {
            double peak = 0;
            for (int k = from + b * ms; k < from + (b + 1) * ms; k++)
                peak = Math.Max(peak, Math.Abs(x[k]));
            env[b] = peak;
        }
        int rise = 0;
        double steepest = double.MinValue;
        for (int b = 0; b + 2 < count; b++)
            if (env[b + 2] - env[b] > steepest)
                (steepest, rise) = (env[b + 2] - env[b], b);
        double top = env.Skip(rise).Take(10).Max(),
            floor = env.Skip(Math.Max(0, rise - 15)).Take(Math.Min(rise, 15) + 1).Min();
        int start = rise;
        while (start > 0 && env[start] > floor + (top - floor) * 0.1)
            start--;
        return ZeroCrossing(audio, Math.Max(0, (double)(from + start * ms) / rate));
    }

    private static double ZeroCrossing(Decoded audio, double time)
    {
        var x = audio.Signal;
        int i = (int)Math.Round(time * audio.Rate),
            reach = audio.Rate / 1000;
        if (i <= 0)
            return 0;
        for (int d = 0; d <= reach; d++)
            foreach (var k in new[] { i - d, i + d })
                if (k > 0 && k < x.Length && Math.Sign(x[k - 1]) != Math.Sign(x[k]))
                    return (double)k / audio.Rate;
        return Math.Min(time, (double)x.Length / audio.Rate);
    }

    // Where the sound between from and to ends: the last 5 ms that reaches 48 dB below its peak.
    private static double Tail(Decoded audio, double from, double to)
    {
        int a = Math.Max(0, (int)(from * audio.Rate)),
            b = Math.Min(audio.Signal.Length, (int)(to * audio.Rate)),
            step = Math.Max(1, audio.Rate / 200);
        double floor = Peak(audio, from, to) * Math.Pow(10, -48 / 20.0);
        for (int end = b; end > a; end -= step)
        {
            int start = Math.Max(a, end - step);
            for (int i = start; i < end; i++)
                if (Math.Abs(audio.Signal[i]) > floor)
                    return Math.Min(to, (double)end / audio.Rate);
        }
        return from;
    }

    // Times where a held note gives way to another held note (each steady for 160 ms) with no cut
    // near: the notes of a legato line. Pitch is read every 40 ms over 80 ms.
    private static List<double> PitchChanges(float[] signal, int rate, List<double> starts, double duration)
    {
        const double step = 0.04, span = 0.08, hold = 4;
        var found = new List<double>();
        for (int i = 0; i < starts.Count; i++)
        {
            double from = starts[i],
                to = i + 1 < starts.Count ? starts[i + 1] : duration;
            if (to - from < 0.3)
                continue;
            var notes = new List<(double Time, int? Note)>();
            for (double t = from + 0.03; t + span <= to; t += step)
                notes.Add((t, Pitch.Detect(signal, rate, t, t + span) is { } hz ? Pitch.Note(hz) : null));
            // Runs of one note, then a change between two runs long enough to be held notes.
            var runs = new List<(int Note, int First, int Count)>();
            for (int k = 0; k < notes.Count; k++)
            {
                if (notes[k].Note is not { } n)
                    continue;
                if (runs.Count > 0 && runs[^1].Note == n && runs[^1].First + runs[^1].Count == k)
                    runs[^1] = runs[^1] with { Count = runs[^1].Count + 1 };
                else
                    runs.Add((n, k, 1));
            }
            var held = runs.Where(r => r.Count >= hold).ToList();
            for (int k = 1; k < held.Count; k++)
            {
                if (held[k].Note == held[k - 1].Note)
                    continue;
                // The new note starts between the end of the last frame of one and the first of the next.
                double at = (notes[held[k - 1].First + held[k - 1].Count - 1].Time + notes[held[k].First].Time) / 2 + span / 2;
                if (at - from > 0.08 && to - at > 0.08)
                    found.Add(at);
            }
        }
        return found;
    }

    private static double Peak(Decoded audio, double from = 0, double to = double.MaxValue)
    {
        int a = Math.Max(0, (int)(from * audio.Rate)),
            b = Math.Min(audio.Signal.Length, (int)Math.Min(to * audio.Rate, int.MaxValue));
        double peak = 0;
        for (int i = a; i < b; i++)
            peak = Math.Max(peak, Math.Abs(audio.Signal[i]));
        return peak;
    }

    private static double Rms(Decoded audio, double from, double to)
    {
        int a = Math.Max(0, (int)(from * audio.Rate)),
            b = Math.Min(audio.Signal.Length, (int)(to * audio.Rate));
        if (b <= a)
            return 0;
        double sum = 0;
        for (int i = a; i < b; i++)
            sum += audio.Signal[i] * audio.Signal[i];
        return Math.Sqrt(sum / (b - a));
    }

    // A rough guess from the hit's first 46 ms: where its new energy sits (what was already
    // ringing just before it is subtracted, as loops layer hits), how noisy it is and how long it rings.
    public static (string Kind, double[] Shape) Classify(float[] signal, int rate, double start, double end)
    {
        const int n = 1024;
        int a = (int)(start * rate);
        int stopAt = Math.Min(signal.Length, (int)(end * rate));
        int length = Math.Min(n, stopAt - a);
        if (a >= signal.Length || length < 64)
            return ("percussion", new double[7]);

        double[] Power(int from, int count)
        {
            var buffer = new Complex[n];
            for (int i = 0; i < count; i++)
                if (from + i >= 0 && from + i < signal.Length)
                    buffer[i] = signal[from + i] * (0.5 - 0.5 * Math.Cos(2 * Math.PI * i / count));
            Audio.Fft(buffer);
            var p = new double[n / 2 + 1];
            for (int k = 0; k < p.Length; k++)
                p[k] = buffer[k].Magnitude * buffer[k].Magnitude;
            return p;
        }
        var hit = Power(a, length);
        var before = a >= length ? Power(a - length, length) : new double[n / 2 + 1];

        double low = 0,
            lowMid = 0,
            mid = 0,
            high = 0,
            logSum = 0,
            sum = 0,
            centroid = 0,
            weight = 0;
        int count = 0;
        for (int k = 1; k <= n / 2; k++)
        {
            double hz = (double)k * rate / n,
                p = Math.Max(0, hit[k] - before[k]);
            centroid += Math.Log2(hz) * p;
            weight += p;
            if (hz < 150)
                low += p;
            else if (hz < 1000)
                lowMid += p;
            else if (hz < 5000)
                mid += p;
            else
                high += p;
            if (hz is >= 200 and <= 10000)
            {
                logSum += Math.Log(hit[k] + 1e-12);
                sum += hit[k];
                count++;
            }
        }
        double total = low + lowMid + mid + high;
        if (total <= 1e-12)
            return ("percussion", new double[7]);
        double flatness = count > 0 ? Math.Exp(logSum / count) / (sum / count + 1e-12) : 0;
        low /= total;
        lowMid /= total;
        mid /= total;
        high /= total;

        // How long the hit rings: time until its envelope falls 20 dB below its peak.
        int stop = Math.Min(signal.Length, (int)(end * rate)),
            block = Math.Max(1, rate / 200);
        double top = 0,
            ring = 0;
        for (int i = a; i + block <= stop; i += block)
        {
            double e = 0;
            for (int k = i; k < i + block; k++)
                e = Math.Max(e, Math.Abs(signal[k]));
            if (e > top)
                top = e;
            else if (e > top * 0.1)
                ring = (double)(i - a) / rate;
        }

        // Thresholds fitted on labelled one-shots (about three in four right; "percussion" is the catch-all).
        double centre = Math.Pow(2, centroid / Math.Max(1e-12, weight));
        var shape = new[] { low, lowMid, mid, high, Math.Log2(Math.Max(20, centre)) / 14, flatness, Math.Min(1, ring) };
        if (low >= 0.45 || (centre < 200 && flatness < 0.2))
            return ("kick", shape);
        if (centre >= 3000)
            return (ring > 0.25 ? "open hat" : "hat", shape);
        if (flatness >= 0.1 && centre >= 500)
            return ("snare", shape);
        return ("percussion", shape);
    }
}
