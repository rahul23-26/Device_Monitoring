namespace EdgeAI.Integration;

public sealed record RunnerOptions
{
    public TimeSpan PollInterval { get; init; } = TimeSpan.FromSeconds(5);
    public TimeSpan ReadTimeout { get; init; } = TimeSpan.FromSeconds(10);
    public TimeSpan ConnectTimeout { get; init; } = TimeSpan.FromSeconds(15);
    public TimeSpan ReconnectDelay { get; init; } = TimeSpan.FromSeconds(2);
    public TimeSpan MaxReconnectDelay { get; init; } = TimeSpan.FromMinutes(1);
    /// <summary>After this many failed reads in a row the connection is closed and opened again.</summary>
    public int FailuresBeforeReconnect { get; init; } = 3;
    /// <summary>A pause between two successful reads longer than this many poll intervals counts as a sampling gap.</summary>
    public double GapFactor { get; init; } = 2.5;
}

/// <summary>Health of one device connection, from what really happened. A value that was never observed stays null.</summary>
public sealed record AdapterHealth(
    ConnectionState State,
    DateTimeOffset? ConnectedSince,
    DateTimeOffset? LastReadingAt,
    DateTimeOffset? LastErrorAt,
    string? LastErrorCode,
    int ConsecutiveFailures,
    long Reconnects,
    long ReadErrors,
    long Timeouts,
    long SamplingGaps,
    long ReadingsPublished,
    long BadReadings);

/// <summary>
/// Runs one device connection: connects, reads at the poll interval, publishes envelopes, reports errors in the common form,
/// and reconnects with a growing delay. Wrong settings and rejected credentials are not retried: they need a person.
/// </summary>
public sealed class AdapterRunner(IDeviceAdapter adapter, AdapterConfiguration configuration, SourceContext context, ITelemetrySink telemetry, IErrorSink errors, RunnerOptions? options = null, TimeProvider? time = null)
{
    private readonly RunnerOptions _options = options ?? new RunnerOptions();
    private readonly TimeProvider _time = time ?? TimeProvider.System;
    private readonly Lock _gate = new();
    private AdapterHealth _health = new(ConnectionState.Disconnected, null, null, null, null, 0, 0, 0, 0, 0, 0, 0);

    public AdapterHealth Health
    {
        get
        {
            lock (_gate)
            {
                return _health;
            }
        }
    }

    private string Component => $"adapter.{adapter.Descriptor.Key}";

    /// <summary>Returns when cancelled, or when an error makes retrying pointless; that error has then been reported.</summary>
    public async Task RunAsync(CancellationToken ct)
    {
        var validation = adapter.Validate(configuration);
        if (!validation.IsValid)
        {
            var text = string.Join("; ", validation.Problems.Select(p => $"{p.Field}: {p.Message}"));
            await ReportAsync(new AdapterException(ErrorCategory.Configuration, $"{Component}.invalid_configuration", "The adapter settings of this device are not valid.", text, transient: false), ct);
            Update(h => h with { State = ConnectionState.Faulted });
            return;
        }

        var delay = _options.ReconnectDelay;
        while (!ct.IsCancellationRequested)
        {
            IDeviceConnection? connection = null;
            try
            {
                Update(h => h with { State = ConnectionState.Connecting });
                connection = await WithTimeoutAsync(t => adapter.ConnectAsync(configuration, t), _options.ConnectTimeout, ct);
                Update(h => h with { State = ConnectionState.Connected, ConnectedSince = _time.GetUtcNow(), ConsecutiveFailures = 0 });
                delay = _options.ReconnectDelay;
                await ReadLoopAsync(connection, ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                var known = await ReportAsync(ex, CancellationToken.None);
                if (!known.Transient)
                {
                    Update(h => h with { State = ConnectionState.Faulted, ConnectedSince = null });
                    return;
                }
            }
            finally
            {
                if (connection is not null)
                {
                    await DisposeQuietlyAsync(connection);
                }
            }

            if (ct.IsCancellationRequested)
            {
                break;
            }

            Update(h => h with { State = ConnectionState.Disconnected, ConnectedSince = null, Reconnects = h.Reconnects + 1 });
            try
            {
                await Task.Delay(delay, _time, ct);
            }
            catch (OperationCanceledException)
            {
                break;
            }

            delay = TimeSpan.FromTicks(Math.Min(delay.Ticks * 2, _options.MaxReconnectDelay.Ticks));
        }

        Update(h => h with { State = ConnectionState.Disconnected, ConnectedSince = null });
    }

    /// <summary>Reads until the connection has failed too often in a row; the caller then reconnects.</summary>
    private async Task ReadLoopAsync(IDeviceConnection connection, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                var result = await WithTimeoutAsync(connection.ReadAsync, _options.ReadTimeout, ct);
                await PublishAsync(result, ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                var known = await ReportAsync(ex, ct);
                Update(h => h with { ReadErrors = h.ReadErrors + 1, ConsecutiveFailures = h.ConsecutiveFailures + 1, Timeouts = h.Timeouts + (known.Category == ErrorCategory.Timeout ? 1 : 0) });
                if (!known.Transient)
                {
                    throw known;
                }

                if (Health.ConsecutiveFailures >= _options.FailuresBeforeReconnect || known.Category == ErrorCategory.Connection)
                {
                    return;
                }
            }

            await Task.Delay(_options.PollInterval, _time, ct);
        }
    }

    private async Task PublishAsync(ReadResult result, CancellationToken ct)
    {
        if (result.Readings.Count == 0)
        {
            Update(h => h with { ConsecutiveFailures = 0 });
            return;
        }

        var reference = result.OriginalPayload.IsEmpty ? null : await telemetry.KeepPayloadAsync(context, result.OriginalPayload, result.PayloadFormat, ct);
        var envelopes = result.Readings.Select(r => TelemetryEnvelope.From(r, context, adapter.Descriptor.Protocol, reference)).ToList();
        await telemetry.PublishAsync(envelopes, ct);

        var now = _time.GetUtcNow();
        var bad = result.Readings.Count(r => r.Quality == ReadingQuality.Bad);
        var good = result.Readings.Count - bad;
        Update(h =>
        {
            // Only a reading with a value counts as "the device delivered data".
            var gap = good > 0 && h.LastReadingAt is { } last && now - last > _options.PollInterval * _options.GapFactor;
            return h with
            {
                LastReadingAt = good > 0 ? now : h.LastReadingAt,
                ConsecutiveFailures = 0,
                SamplingGaps = h.SamplingGaps + (gap ? 1 : 0),
                ReadingsPublished = h.ReadingsPublished + result.Readings.Count,
                BadReadings = h.BadReadings + bad,
            };
        });
    }

    private async Task<AdapterException> ReportAsync(Exception error, CancellationToken ct)
    {
        var known = ErrorNormalizer.Classify(error, Component);
        var now = _time.GetUtcNow();
        Update(h => h with { LastErrorAt = now, LastErrorCode = known.Code });
        try
        {
            await errors.ReportAsync(ErrorNormalizer.Normalize(known, Component, context, now), ct);
        }
        catch (Exception)
        {
            // An error sink that fails must not stop the device connection.
        }

        return known;
    }

    private static async Task<T> WithTimeoutAsync<T>(Func<CancellationToken, Task<T>> action, TimeSpan timeout, CancellationToken ct)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(timeout);
        try
        {
            return await action(limit.Token);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new TimeoutException($"No answer within {timeout.TotalSeconds:F0} s.");
        }
    }

    private static async Task DisposeQuietlyAsync(IDeviceConnection connection)
    {
        try
        {
            await connection.DisposeAsync();
        }
        catch (Exception)
        {
            // Closing a broken connection may fail; there is nothing left to do with it.
        }
    }

    private void Update(Func<AdapterHealth, AdapterHealth> change)
    {
        lock (_gate)
        {
            _health = change(_health);
        }
    }
}
