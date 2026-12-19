using System.Globalization;

namespace EdgeAI.Shared.Training;

/// <summary>Weights of a trained auto-encoder in the layout <see cref="OnnxModelBuilder"/> encodes: z = (x - Mean) / Scale; h = relu(z W1 + B1); z_hat = h W2 + B2.</summary>
public sealed record AutoencoderWeights(float[] Mean, float[] Scale, int Hidden, float[] W1, float[] B1, float[] W2, float[] B2);

/// <summary>What the training run found, for the operator and the release notes.</summary>
public sealed record TrainingReport(
    int Samples,
    int Features,
    int Components,
    double ExplainedVariance,
    double ScoreMean,
    double ScoreP95,
    double ScoreP99,
    double ScoreMax,
    double SuggestedThreshold);

/// <summary>
/// Trains a linear auto-encoder on real samples without a Python toolchain: standardise every feature, take the principal
/// components that explain most of the variance (PCA, Jacobi eigen-decomposition of the covariance), and encode the
/// projection as ReLU pairs (h = [relu(zV), relu(-zV)], z_hat = relu(zV)Vᵀ - relu(-zV)Vᵀ = zVVᵀ). The model's output
/// is the mean squared reconstruction error in standardised units: ≈ (1 - explained variance) for normal samples,
/// and large for a sample far from the training distribution in a direction the components do not cover.
/// </summary>
public static class AutoencoderTrainer
{
    public const double DefaultExplainedVariance = 0.8;

    public static (AutoencoderWeights Weights, TrainingReport Report) Train(IReadOnlyList<double[]> rows, int featureCount, int? components = null, double explainedVariance = DefaultExplainedVariance)
    {
        ArgumentNullException.ThrowIfNull(rows);
        if (rows.Count < 20)
        {
            throw new InvalidOperationException($"At least 20 samples are needed to train, {rows.Count} given.");
        }

        var n = rows.Count;
        var f = featureCount;
        var mean = new double[f];
        var std = new double[f];
        foreach (var row in rows)
        {
            for (var j = 0; j < f; j++)
            {
                mean[j] += row[j];
            }
        }

        for (var j = 0; j < f; j++)
        {
            mean[j] /= n;
        }

        foreach (var row in rows)
        {
            for (var j = 0; j < f; j++)
            {
                var d = row[j] - mean[j];
                std[j] += d * d;
            }
        }

        for (var j = 0; j < f; j++)
        {
            // Floor: a feature that barely moves while training (disk use, available memory) must not turn every tiny change into a huge z-score.
            std[j] = Math.Max(Math.Sqrt(std[j] / (n - 1)), Math.Max(1e-3, 0.01 * Math.Max(1.0, Math.Abs(mean[j]))));
        }

        var z = rows.Select(r => Enumerable.Range(0, f).Select(j => (r[j] - mean[j]) / std[j]).ToArray()).ToArray();
        var cov = new double[f, f];
        foreach (var row in z)
        {
            for (var a = 0; a < f; a++)
            {
                for (var b = a; b < f; b++)
                {
                    cov[a, b] += row[a] * row[b];
                }
            }
        }

        for (var a = 0; a < f; a++)
        {
            for (var b = a; b < f; b++)
            {
                cov[a, b] /= n - 1;
                cov[b, a] = cov[a, b];
            }
        }

        var (values, vectors) = Jacobi(cov, f);
        var order = Enumerable.Range(0, f).OrderByDescending(i => values[i]).ToArray();
        var total = values.Sum();
        var k = components ?? 0;
        if (k <= 0)
        {
            double cumulative = 0;
            k = 0;
            while (k < f && cumulative / total < explainedVariance)
            {
                cumulative += values[order[k]];
                k++;
            }

            k = Math.Clamp(k, 1, Math.Max(1, f / 2));
        }

        k = Math.Clamp(k, 1, f - 1);
        var explained = order.Take(k).Sum(i => values[i]) / total;

        var w1 = new float[f * 2 * k];
        var w2 = new float[2 * k * f];
        for (var c = 0; c < k; c++)
        {
            var column = order[c];
            for (var j = 0; j < f; j++)
            {
                var v = (float)vectors[j, column];
                w1[(j * 2 * k) + c] = v;
                w1[(j * 2 * k) + k + c] = -v;
                w2[(c * f) + j] = v;
                w2[((k + c) * f) + j] = -v;
            }
        }

        var weights = new AutoencoderWeights(
            mean.Select(m => (float)m).ToArray(), std.Select(s => (float)s).ToArray(), 2 * k, w1, new float[2 * k], w2, new float[f]);

        var scores = z.Select(row => Score(row, vectors, order, k)).Order().ToArray();
        var p95 = scores[Math.Min(scores.Length - 1, (int)(scores.Length * 0.95))];
        var p99 = scores[Math.Min(scores.Length - 1, (int)(scores.Length * 0.99))];
        var report = new TrainingReport(n, f, k, Math.Round(explained, 4), Math.Round(scores.Average(), 4), Math.Round(p95, 4), Math.Round(p99, 4),
            Math.Round(scores[^1], 4), Math.Round(Math.Max(1.0, 3 * p99), 2));
        return (weights, report);
    }

    /// <summary>
    /// Reads a CSV written by the agent's sample recorder: header "ts,feature,...", one sample per line. Columns are returned in
    /// ordinal order of their names, the order of a model's input vector on the platform and the agent.
    /// </summary>
    public static (string[] Features, List<double[]> Rows) ReadCsv(string path, IReadOnlySet<string>? ignore = null)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using var reader = new StreamReader(stream);
        var header = reader.ReadLine() ?? throw new InvalidOperationException("The CSV file is empty.");
        var columns = header.Split(',');
        var skip = columns.Length > 0 && columns[0].Equals("ts", StringComparison.OrdinalIgnoreCase) ? 1 : 0;
        var kept = Enumerable.Range(skip, columns.Length - skip).Where(i => ignore is null || !ignore.Contains(columns[i].Trim())).ToArray();
        var features = kept.Select(i => columns[i].Trim()).ToArray();
        var rows = new List<double[]>();
        while (reader.ReadLine() is { } line)
        {
            if (string.IsNullOrWhiteSpace(line))
            {
                continue;
            }

            var cells = line.Split(',');
            if (cells.Length != columns.Length)
            {
                continue;
            }

            var row = new double[features.Length];
            var ok = true;
            for (var j = 0; j < features.Length && ok; j++)
            {
                ok = double.TryParse(cells[kept[j]], NumberStyles.Float, CultureInfo.InvariantCulture, out row[j]) && double.IsFinite(row[j]);
            }

            if (ok)
            {
                rows.Add(row);
            }
        }

        var order = Enumerable.Range(0, features.Length).OrderBy(i => features[i], StringComparer.Ordinal).ToArray();
        return (order.Select(i => features[i]).ToArray(), rows.Select(r => order.Select(i => r[i]).ToArray()).ToList());
    }

    private static double Score(double[] z, double[,] vectors, int[] order, int k)
    {
        var f = z.Length;
        var reconstructed = new double[f];
        for (var c = 0; c < k; c++)
        {
            var column = order[c];
            double projection = 0;
            for (var j = 0; j < f; j++)
            {
                projection += z[j] * vectors[j, column];
            }

            for (var j = 0; j < f; j++)
            {
                reconstructed[j] += projection * vectors[j, column];
            }
        }

        double sum = 0;
        for (var j = 0; j < f; j++)
        {
            var d = reconstructed[j] - z[j];
            sum += d * d;
        }

        return sum / f;
    }

    /// <summary>Cyclic Jacobi eigen-decomposition of a symmetric matrix (small dimensions only).</summary>
    private static (double[] Values, double[,] Vectors) Jacobi(double[,] a, int n)
    {
        var v = new double[n, n];
        for (var i = 0; i < n; i++)
        {
            v[i, i] = 1;
        }

        for (var sweep = 0; sweep < 100; sweep++)
        {
            double off = 0;
            for (var p = 0; p < n; p++)
            {
                for (var q = p + 1; q < n; q++)
                {
                    off += a[p, q] * a[p, q];
                }
            }

            if (off < 1e-18)
            {
                break;
            }

            for (var p = 0; p < n; p++)
            {
                for (var q = p + 1; q < n; q++)
                {
                    if (Math.Abs(a[p, q]) < 1e-15)
                    {
                        continue;
                    }

                    var theta = (a[q, q] - a[p, p]) / (2 * a[p, q]);
                    var t = Math.Sign(theta) / (Math.Abs(theta) + Math.Sqrt((theta * theta) + 1));
                    if (theta == 0)
                    {
                        t = 1;
                    }

                    var c = 1 / Math.Sqrt((t * t) + 1);
                    var s = t * c;
                    for (var k = 0; k < n; k++)
                    {
                        var akp = a[k, p];
                        var akq = a[k, q];
                        a[k, p] = (c * akp) - (s * akq);
                        a[k, q] = (s * akp) + (c * akq);
                    }

                    for (var k = 0; k < n; k++)
                    {
                        var apk = a[p, k];
                        var aqk = a[q, k];
                        a[p, k] = (c * apk) - (s * aqk);
                        a[q, k] = (s * apk) + (c * aqk);
                    }

                    for (var k = 0; k < n; k++)
                    {
                        var vkp = v[k, p];
                        var vkq = v[k, q];
                        v[k, p] = (c * vkp) - (s * vkq);
                        v[k, q] = (s * vkp) + (c * vkq);
                    }
                }
            }
        }

        var values = new double[n];
        for (var i = 0; i < n; i++)
        {
            values[i] = a[i, i];
        }

        return (values, v);
    }
}
