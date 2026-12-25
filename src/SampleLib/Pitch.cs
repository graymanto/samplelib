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
            var (signal, rate) = Read(path, 3.0);
            if (signal == null || rate < 8000)
                return null;

            // Work near 11–24 kHz: enough for fundamentals up to ~2 kHz, and fast.
            int factor = Math.Max(1, rate / 16000);
            if (factor > 1)
            {
                var reduced = new float[signal.Length / factor];
                for (int i = 0; i < reduced.Length; i++)
                {
                    float sum = 0;
                    for (int k = 0; k < factor; k++)
                        sum += signal[i * factor + k];
                    reduced[i] = sum / factor;
                }
                signal = reduced;
                rate /= factor;
            }

            // Skip the attack: start 40 ms after the loudest point of the first second.
            int peak = 0;
            for (int i = 1; i < Math.Min(signal.Length, rate); i++)
                if (Math.Abs(signal[i]) > Math.Abs(signal[peak]))
                    peak = i;
            if (Math.Abs(signal[peak]) < 1e-3)
                return null;

            int start = peak + rate / 25;
            var estimates = new List<double>();
            for (int w = 0; w < 4; w++)
            {
                int offset = start + w * Window / 2;
                if (offset + Window * 2 > signal.Length)
                    break;
                if (Yin(signal, offset, rate) is { } f)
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
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or EndOfStreamException)
        {
            return null;
        }
    }

    public static int Note(double hz) => (int)Math.Round(69 + 12 * Math.Log2(hz / 440));

    private static double? Yin(float[] x, int offset, int rate)
    {
        int maxLag = Math.Min(Window, rate / 30); // down to 30 Hz
        int minLag = Math.Max(2, rate / 2000); // up to 2 kHz
        var d = new double[maxLag + 1];
        for (int tau = 1; tau <= maxLag; tau++)
        {
            double sum = 0;
            for (int i = 0; i < Window; i++)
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

    // Mono float samples from the start of a PCM or float WAV.
    private static (float[]? Signal, int Rate) Read(string path, double seconds)
    {
        using var stream = File.OpenRead(path);
        using var r = new BinaryReader(stream);
        if (new string(r.ReadChars(4)) != "RIFF")
            return (null, 0);
        r.ReadUInt32();
        if (new string(r.ReadChars(4)) != "WAVE")
            return (null, 0);

        int format = 0,
            channels = 0,
            rate = 0,
            bits = 0;
        while (stream.Position + 8 <= stream.Length)
        {
            var id = new string(r.ReadChars(4));
            uint size = r.ReadUInt32();
            long start = stream.Position;

            if (id == "fmt " && size >= 16)
            {
                format = r.ReadUInt16();
                channels = r.ReadUInt16();
                rate = (int)r.ReadUInt32();
                r.ReadUInt32();
                r.ReadUInt16();
                bits = r.ReadUInt16();
                if (format == 0xFFFE && size >= 40)
                {
                    r.ReadUInt16();
                    r.ReadUInt16();
                    r.ReadUInt32();
                    format = r.ReadUInt16(); // sub-format GUID starts with the format tag
                }
            }
            else if (id == "data")
            {
                if (channels <= 0 || rate <= 0 || (format != 1 && format != 3))
                    return (null, 0);

                int bytes = bits / 8;
                if (bytes is < 1 or > 4 || (format == 3 && bytes != 4))
                    return (null, 0);

                long frames = Math.Min(size / (bytes * channels), (long)(rate * seconds));
                var data = r.ReadBytes((int)(frames * bytes * channels));
                frames = data.Length / (bytes * channels);
                var mono = new float[frames];
                for (long f = 0; f < frames; f++)
                {
                    float sum = 0;
                    for (int ch = 0; ch < channels; ch++)
                        sum += Value(data, (int)((f * channels + ch) * bytes), bytes, format);
                    mono[f] = sum / channels;
                }
                return (mono, rate);
            }

            stream.Position = Math.Min(stream.Length, start + size + (size % 2));
        }

        return (null, 0);
    }

    private static float Value(byte[] b, int i, int bytes, int format) =>
        format == 3 ? BitConverter.ToSingle(b, i)
        : bytes switch
        {
            1 => (b[i] - 128) / 128f,
            2 => BitConverter.ToInt16(b, i) / 32768f,
            3 => ((b[i] | (b[i + 1] << 8) | ((sbyte)b[i + 2] << 16))) / 8388608f,
            _ => BitConverter.ToInt32(b, i) / 2147483648f,
        };
}
