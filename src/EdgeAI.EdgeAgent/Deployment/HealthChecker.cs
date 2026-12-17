using System.Text.Json;
using EdgeAI.EdgeAgent.Inference;
using EdgeAI.Shared.Manifest;
using Microsoft.Extensions.Logging;

namespace EdgeAI.EdgeAgent.Deployment;

public sealed record HealthCheckResult(bool Passed, int LatencyMs, string Detail);

/// <summary>
/// Post-install health check: load the model in a fresh runtime, run the package's sample input, require the
/// expected output shape, finite values and a latency under the manifest budget. The running model is untouched.
/// </summary>
public sealed class HealthChecker(Func<IInferenceRuntime> runtimeFactory, ILogger<HealthChecker> logger)
{
    public async Task<HealthCheckResult> CheckAsync(string modelDirectory, PackageManifest manifest, int? maxLatencyOverrideMs, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        using var runtime = runtimeFactory();
        try
        {
            await runtime.LoadAsync(modelDirectory, manifest, ct);
            var (input, shape) = ReadSampleInput(modelDirectory, manifest);

            // Warm-up run is excluded from the latency measurement (session initialisation, allocator).
            await runtime.InferAsync(input, shape, ct);
            var runs = 3;
            double worst = 0;
            InferenceOutput? last = null;
            for (var i = 0; i < runs; i++)
            {
                last = await runtime.InferAsync(input, shape, ct);
                worst = Math.Max(worst, last.LatencyMs);
            }

            var expected = manifest.HealthCheck.ExpectedOutputShape;
            if (!ShapeMatches(last!.Shape, expected))
            {
                return new HealthCheckResult(false, (int)worst, $"Output shape [{string.Join(",", last.Shape)}] differs from expected [{string.Join(",", expected)}].");
            }

            if (last.Values.Any(v => !float.IsFinite(v)))
            {
                return new HealthCheckResult(false, (int)worst, "Model produced non-finite output on the sample input.");
            }

            var budget = maxLatencyOverrideMs ?? manifest.HealthCheck.MaxLatencyMs;
            if (budget > 0 && worst > budget)
            {
                return new HealthCheckResult(false, (int)worst, $"Inference latency {worst:F1} ms exceeds the budget of {budget} ms.");
            }

            logger.LogInformation("Health check passed for {Model} {Version}: {Latency:F1} ms, output [{Shape}]", manifest.ModelName, manifest.Version, worst, string.Join(",", last.Shape));
            return new HealthCheckResult(true, (int)Math.Ceiling(worst), $"ok ({runtime.Name}, {worst:F1} ms)");
        }
        catch (InferenceException ex)
        {
            return new HealthCheckResult(false, 0, $"{ex.Code}: {ex.Message}");
        }
    }

    private static bool ShapeMatches(int[] actual, IReadOnlyList<int> expected)
    {
        if (actual.Length != expected.Count)
        {
            return false;
        }

        for (var i = 0; i < actual.Length; i++)
        {
            if (expected[i] != -1 && expected[i] != actual[i])
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>Reads samples/health-input.json ({tensor: {dtype, shape[], data[]}}) for the manifest's first input.</summary>
    internal static (float[] Input, int[] Shape) ReadSampleInput(string modelDirectory, PackageManifest manifest)
    {
        var tensor = manifest.Inputs[0];
        var path = Path.Combine(modelDirectory, manifest.HealthCheck.InputFile.Replace('/', Path.DirectorySeparatorChar));
        if (File.Exists(path))
        {
            using var doc = JsonDocument.Parse(File.ReadAllBytes(path));
            if (doc.RootElement.TryGetProperty(tensor.Name, out var t) && t.TryGetProperty("data", out var data) && t.TryGetProperty("shape", out var shapeEl))
            {
                var shape = shapeEl.EnumerateArray().Select(d => d.GetInt32()).ToArray();
                var values = data.EnumerateArray().Select(v => (float)v.GetDouble()).ToArray();
                var expected = shape.Aggregate(1L, (a, b) => a * b);
                if (values.Length == expected)
                {
                    return (values, shape);
                }
            }
        }

        // Fallback: zeros with batch 1.
        var fallbackShape = tensor.Shape.Select(d => d == -1 ? 1 : d).ToArray();
        return (new float[fallbackShape.Aggregate(1L, (a, b) => a * b)], fallbackShape);
    }
}
