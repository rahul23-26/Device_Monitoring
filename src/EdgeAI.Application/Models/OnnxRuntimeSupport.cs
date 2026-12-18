namespace EdgeAI.Application.Models;

/// <summary>
/// Which operator set an ONNX Runtime release runs, from the table ONNX Runtime publishes
/// (https://onnxruntime.ai/docs/reference/compatibility.html, "ONNX opset support", read on 18 December 2026; newest row: 1.20).
/// A release newer than the table is not guessed: it is known to run what the newest listed release runs, because ONNX Runtime
/// keeps running the models of earlier releases, and nothing is said about operator sets above that.
/// </summary>
public static class OnnxRuntimeSupport
{
    public const string StandardDomain = "ai.onnx";
    public const string MlDomain = "ai.onnx.ml";

    private static readonly (int Major, int Minor, long Onnx, long Ml)[] Published =
    [
        (1, 20, 21, 4), (1, 19, 21, 4), (1, 18, 21, 4), (1, 17, 20, 4), (1, 16, 19, 3), (1, 15, 19, 3),
        (1, 14, 18, 3), (1, 13, 17, 3), (1, 12, 17, 3), (1, 11, 16, 2), (1, 10, 15, 2),
    ];

    /// <param name="Exact">True: the release is in the published table. False: the numbers are what it runs at least.</param>
    public sealed record Support(long AiOnnx, long AiOnnxMl, bool Exact, string Basis);

    /// <summary>Null when the version cannot be read or is older than the table.</summary>
    public static Support? For(string? version)
    {
        if (string.IsNullOrWhiteSpace(version))
        {
            return null;
        }

        var parts = version.Trim().Split('.', '-', '+');
        if (parts.Length < 2 || !int.TryParse(parts[0], out var major) || !int.TryParse(parts[1], out var minor))
        {
            return null;
        }

        foreach (var row in Published)
        {
            if (row.Major == major && row.Minor == minor)
            {
                return new Support(row.Onnx, row.Ml, true, $"ONNX Runtime {major}.{minor} runs operator set {row.Onnx} (published table).");
            }
        }

        var newest = Published[0];
        return major > newest.Major || (major == newest.Major && minor > newest.Minor)
            ? new Support(newest.Onnx, newest.Ml, false,
                $"ONNX Runtime {version} is newer than the published table, which ends at {newest.Major}.{newest.Minor}; it runs at least operator set {newest.Onnx}.")
            : null;
    }
}
