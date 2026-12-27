namespace SampleLib;

// Places sounds on a plane so that the distances between them are as close as possible to how
// different they sound: classical multidimensional scaling over the similarity distances, the two
// strongest directions found by power iteration. The first point (the seed) is put at the centre
// and the rest scaled to fit within -1..1.
public static class SoundMap
{
    public static List<(double X, double Y)> Layout(IReadOnlyList<double[]> features, Func<double[], double[], double> distance)
    {
        int n = features.Count;
        if (n == 0)
            return [];
        if (n == 1)
            return [(0, 0)];

        // Squared distances, double-centred: B = -1/2 J D² J.
        var b = new double[n, n];
        for (int i = 0; i < n; i++)
            for (int j = i + 1; j < n; j++)
            {
                double d = distance(features[i], features[j]);
                b[i, j] = b[j, i] = d * d;
            }
        var rows = new double[n];
        double all = 0;
        for (int i = 0; i < n; i++)
        {
            for (int j = 0; j < n; j++)
                rows[i] += b[i, j];
            all += rows[i];
            rows[i] /= n;
        }
        all /= (double)n * n;
        for (int i = 0; i < n; i++)
            for (int j = 0; j < n; j++)
                b[i, j] = -0.5 * (b[i, j] - rows[i] - rows[j] + all);

        var first = Direction(b, n, null);
        var second = Direction(b, n, first.Vector);
        var points = new List<(double X, double Y)>(n);
        for (int i = 0; i < n; i++)
            points.Add((first.Vector[i] * Math.Sqrt(Math.Max(0, first.Value)), second.Vector[i] * Math.Sqrt(Math.Max(0, second.Value))));

        // The seed in the middle; the farthest sound at the edge.
        var (sx, sy) = points[0];
        double reach = points.Max(p => Math.Max(Math.Abs(p.X - sx), Math.Abs(p.Y - sy)));
        if (reach <= 1e-12)
            reach = 1;
        return points.Select(p => (Math.Round((p.X - sx) / reach, 4), Math.Round((p.Y - sy) / reach, 4))).ToList();
    }

    // The leading eigenvector of a symmetric matrix, or the next one when `besides` is given.
    private static (double[] Vector, double Value) Direction(double[,] m, int n, double[]? besides)
    {
        var v = new double[n];
        var random = new Random(7);
        for (int i = 0; i < n; i++)
            v[i] = random.NextDouble() - 0.5;
        double value = 0;
        for (int round = 0; round < 300; round++)
        {
            if (besides != null)
            {
                double dot = 0;
                for (int i = 0; i < n; i++)
                    dot += v[i] * besides[i];
                for (int i = 0; i < n; i++)
                    v[i] -= dot * besides[i];
            }
            var next = new double[n];
            for (int i = 0; i < n; i++)
                for (int j = 0; j < n; j++)
                    next[i] += m[i, j] * v[j];
            double norm = Math.Sqrt(next.Sum(x => x * x));
            if (norm < 1e-15)
                return (new double[n], 0);
            for (int i = 0; i < n; i++)
                next[i] /= norm;
            value = norm;
            double change = 0;
            for (int i = 0; i < n; i++)
                change += Math.Abs(next[i] - v[i]);
            v = next;
            if (change < 1e-9)
                break;
        }
        return (v, value);
    }
}
