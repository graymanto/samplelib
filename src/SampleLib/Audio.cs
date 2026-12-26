using System.Numerics;
using System.Security.Cryptography;

namespace SampleLib;

// Decoded audio for analysis: mono floats from a PCM or float WAV, read only when a command asks.
public sealed record Decoded(float[] Signal, int Rate, double Duration, string Content);

public static class Audio
{
    // Mono samples from the start of a WAV, up to maxSeconds. Duration is the whole file's.
    // Content identifies the audio data (format, length and the bytes read) for duplicate checks.
    public static Decoded? Read(string path, double maxSeconds = double.MaxValue)
    {
        try
        {
            using var stream = File.OpenRead(path);
            using var r = new BinaryReader(stream);
            if (stream.Length < 12 || new string(r.ReadChars(4)) != "RIFF")
                return null;
            r.ReadUInt32();
            if (new string(r.ReadChars(4)) != "WAVE")
                return null;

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
                        format = r.ReadUInt16(); // the sub-format GUID starts with the format tag
                    }
                }
                else if (id == "data")
                {
                    int bytes = bits / 8;
                    if (channels <= 0 || rate <= 0 || (format != 1 && format != 3) || bytes is < 1 or > 8)
                        return null;
                    if ((format == 3 && bytes is not (4 or 8)) || (format == 1 && bytes > 4))
                        return null;

                    long available = Math.Min(size, stream.Length - start);
                    long totalFrames = available / (bytes * channels);
                    long frames = Math.Min(totalFrames, (long)Math.Min(rate * maxSeconds, int.MaxValue / 8));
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

                    using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                    hash.AppendData(BitConverter.GetBytes(format));
                    hash.AppendData(BitConverter.GetBytes(channels));
                    hash.AppendData(BitConverter.GetBytes(rate));
                    hash.AppendData(BitConverter.GetBytes(bits));
                    hash.AppendData(BitConverter.GetBytes(totalFrames));
                    hash.AppendData(data);
                    return new(mono, rate, (double)totalFrames / rate, Convert.ToHexString(hash.GetHashAndReset())[..24].ToLowerInvariant());
                }

                stream.Position = Math.Min(stream.Length, start + size + (size % 2));
            }
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or EndOfStreamException)
        {
            return null;
        }
    }

    private static float Value(byte[] b, int i, int bytes, int format) =>
        format == 3
            ? bytes == 4 ? BitConverter.ToSingle(b, i) : (float)BitConverter.ToDouble(b, i)
            : bytes switch
            {
                1 => (b[i] - 128) / 128f,
                2 => BitConverter.ToInt16(b, i) / 32768f,
                3 => (b[i] | (b[i + 1] << 8) | ((sbyte)b[i + 2] << 16)) / 8388608f,
                _ => BitConverter.ToInt32(b, i) / 2147483648f,
            };

    // Averages blocks of samples to bring the rate down to about target; analysis needs no more.
    public static (float[] Signal, int Rate) Reduce(float[] signal, int rate, int target)
    {
        int factor = Math.Max(1, rate / target);
        if (factor == 1)
            return (signal, rate);
        var reduced = new float[signal.Length / factor];
        for (int i = 0; i < reduced.Length; i++)
        {
            float sum = 0;
            for (int k = 0; k < factor; k++)
                sum += signal[i * factor + k];
            reduced[i] = sum / factor;
        }
        return (reduced, rate / factor);
    }

    // In-place radix-2 FFT; the length must be a power of two.
    public static void Fft(Complex[] x)
    {
        int n = x.Length;
        for (int i = 1, j = 0; i < n; i++)
        {
            int bit = n >> 1;
            for (; (j & bit) != 0; bit >>= 1)
                j ^= bit;
            j ^= bit;
            if (i < j)
                (x[i], x[j]) = (x[j], x[i]);
        }
        for (int len = 2; len <= n; len <<= 1)
        {
            var w = Complex.FromPolarCoordinates(1, -2 * Math.PI / len);
            for (int i = 0; i < n; i += len)
            {
                var wk = Complex.One;
                for (int k = 0; k < len / 2; k++)
                {
                    var u = x[i + k];
                    var v = x[i + k + len / 2] * wk;
                    x[i + k] = u + v;
                    x[i + k + len / 2] = u - v;
                    wk *= w;
                }
            }
        }
    }

    public static double[] Hann(int n)
    {
        var w = new double[n];
        for (int i = 0; i < n; i++)
            w[i] = 0.5 - 0.5 * Math.Cos(2 * Math.PI * i / n);
        return w;
    }

    // Magnitude spectra of Hann-windowed frames every hop samples: [frame][bin], bins 0..size/2.
    public static double[][] Spectra(float[] signal, int size, int hop)
    {
        var window = Hann(size);
        int count = signal.Length < size ? 1 : 1 + (signal.Length - size) / hop;
        var result = new double[count][];
        var buffer = new Complex[size];
        for (int f = 0; f < count; f++)
        {
            int offset = f * hop;
            for (int i = 0; i < size; i++)
                buffer[i] = offset + i < signal.Length ? signal[offset + i] * window[i] : 0;
            Fft(buffer);
            var mags = new double[size / 2 + 1];
            for (int i = 0; i < mags.Length; i++)
                mags[i] = buffer[i].Magnitude;
            result[f] = mags;
        }
        return result;
    }
}
