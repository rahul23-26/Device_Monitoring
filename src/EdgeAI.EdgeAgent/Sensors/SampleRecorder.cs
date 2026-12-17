using System.Globalization;
using System.Text;
using EdgeAI.Shared.Agent;
using Microsoft.Extensions.Logging;

namespace EdgeAI.EdgeAgent.Sensors;

/// <summary>
/// Appends every sensor sample to a CSV file (header: ts, then the features in the order of the first sample) so a real
/// device can collect its own training data: EDGEAGENT_Agent__SampleLogFile=/var/lib/edgeai/samples.csv, then
/// `edgeai-modelforge train samples.csv out/` builds the model and its drift baseline from that file.
/// </summary>
public sealed class SampleRecorder(string path, ILogger logger) : IDisposable
{
    private StreamWriter? _writer;
    private string[]? _columns;
    private long _rows;

    public long Rows => _rows;

    public void Append(SensorSample sample)
    {
        ArgumentNullException.ThrowIfNull(sample);
        try
        {
            if (_writer is null)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
                var fresh = !File.Exists(path) || new FileInfo(path).Length == 0;
                // Shared read/write so the file can be copied or trained on while the agent keeps appending.
                var stream = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite);
                _writer = new StreamWriter(stream, new UTF8Encoding(false)) { AutoFlush = true };
                _columns = [.. sample.Features.Keys];
                if (fresh)
                {
                    _writer.WriteLine("ts," + string.Join(',', _columns));
                }

                logger.LogInformation("Recording sensor samples to {Path} ({Columns} features)", path, _columns.Length);
            }

            var line = new StringBuilder(sample.Ts.ToString("O", CultureInfo.InvariantCulture));
            foreach (var column in _columns!)
            {
                line.Append(',').Append(sample.Features.TryGetValue(column, out var v) ? v.ToString("R", CultureInfo.InvariantCulture) : string.Empty);
            }

            _writer.WriteLine(line.ToString());
            _rows++;
        }
        catch (IOException ex)
        {
            logger.LogWarning(ex, "Cannot write the sample log {Path}; recording stopped", path);
            Dispose();
        }
        catch (UnauthorizedAccessException ex)
        {
            logger.LogWarning(ex, "Cannot write the sample log {Path}; recording stopped", path);
            Dispose();
        }
    }

    public void Dispose()
    {
        _writer?.Dispose();
        _writer = null;
    }
}
