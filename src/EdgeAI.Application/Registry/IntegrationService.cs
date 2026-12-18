using System.Diagnostics;
using System.Text.Json;
using EdgeAI.Application.Abstractions;
using EdgeAI.Application.Audit;
using EdgeAI.Application.Common;
using EdgeAI.Domain.Entities;
using EdgeAI.Domain.Enums;
using EdgeAI.Domain.Exceptions;
using EdgeAI.Integration;
using FluentValidation;
using FluentValidation.Results;
using Microsoft.EntityFrameworkCore;

namespace EdgeAI.Application.Registry;

/// <summary>
/// Passwords and keys of device connections. Adapter settings only name them; the values come from the host's configuration
/// (environment or Vault, section AdapterSecrets) and never enter the database, an API answer or a log.
/// </summary>
public interface IAdapterSecrets
{
    IReadOnlyDictionary<string, string> Values { get; }
}

public sealed record AdapterDto(string Key, string Name, string Protocol, string Family, string Mode, bool SupportsDiscovery, bool SupportsIdentification, string Version, string Description);

/// <param name="Availability">Included: the platform has this adapter. NotIncluded: it has not; the note says what is needed.</param>
public sealed record IntegrationEntryDto(string Key, string Name, string Family, string Availability, string Note, AdapterDto? Adapter);

/// <param name="SecretNames">Names of the secrets the host has been given. Never their values.</param>
public sealed record AdapterCatalogueDto(IReadOnlyList<IntegrationEntryDto> Entries, IReadOnlyList<string> SecretNames);

public sealed record ConfigurationProblemDto(string Field, string Message);

public sealed record ValidateSettingsRequest(string AdapterKey, JsonElement Settings);

public sealed record SettingsValidationDto(bool Valid, IReadOnlyList<ConfigurationProblemDto> Problems);

public sealed record SaveAdapterConfigurationRequest(string AdapterKey, JsonElement Settings, int PollIntervalSeconds, bool Enabled, bool KeepOriginalPayload);

public sealed record AdapterConfigurationDto(
    Guid DeviceId, string AdapterKey, string AdapterName, JsonElement Settings, int PollIntervalSeconds, bool Enabled, bool KeepOriginalPayload, DateTimeOffset UpdatedAt, IReadOnlyList<ConfigurationProblemDto> Problems);

/// <summary>Settings to try. With no adapter key the stored configuration of the device is used.</summary>
public sealed record TestConnectionRequest(string? AdapterKey, JsonElement? Settings);

public sealed record DeviceIdentityDto(string? Manufacturer, string? Model, string? SerialNumber, string? FirmwareVersion);

/// <summary>One value as the device delivered it. A failed read has quality Bad and no value.</summary>
public sealed record ReadingDto(string Metric, string DataType, double? Number, bool? Flag, string? Text, string? Unit, DateTimeOffset Timestamp, string Quality, string? Detail, string? Protocol = null, Guid? GatewayId = null);

public sealed record ErrorDetailDto(string Category, string Severity, string Code, string Message, string OriginalError);

/// <param name="Readings">What one read returned. Nothing of a test is stored.</param>
public sealed record ConnectionTestDto(bool Connected, long ElapsedMs, DeviceIdentityDto? Identity, IReadOnlyList<ReadingDto> Readings, IReadOnlyDictionary<string, string>? Diagnostics, ErrorDetailDto? Error);

public sealed record DiscoveryResultDto(IReadOnlyList<CapabilityDto> Capabilities, IReadOnlyList<string> Notes);

public sealed record InputFieldDto(string Metric, double Scale = 1, double Offset = 0, string? Unit = null, double? Minimum = null, double? Maximum = null);

public sealed record SaveInputMappingRequest(Guid ModelId, string ModelInput, IReadOnlyList<InputFieldDto> Fields, int MaxAgeSeconds = 60);

/// <param name="Problems">What does not fit the newest inspected version of the model. Empty when the mapping fits.</param>
public sealed record InputMappingDto(Guid Id, Guid DeviceId, Guid ModelId, string ModelName, string ModelInput, IReadOnlyList<InputFieldDto> Fields, int MaxAgeSeconds, DateTimeOffset UpdatedAt, IReadOnlyList<string> Problems);

public sealed class SaveAdapterConfigurationRequestValidator : AbstractValidator<SaveAdapterConfigurationRequest>
{
    public SaveAdapterConfigurationRequestValidator()
    {
        RuleFor(x => x.AdapterKey).NotEmpty().MaximumLength(48);
        RuleFor(x => x.PollIntervalSeconds).InclusiveBetween(1, 86400);
        RuleFor(x => x.Settings).Must(s => s.ValueKind == JsonValueKind.Object).WithMessage("Settings must be a JSON object.")
            .Must(s => s.ValueKind != JsonValueKind.Object || s.GetRawText().Length <= IntegrationService.MaxSettingsLength).WithMessage("Settings are too large.");
    }
}

public sealed class SaveInputMappingRequestValidator : AbstractValidator<SaveInputMappingRequest>
{
    public SaveInputMappingRequestValidator()
    {
        RuleFor(x => x.ModelId).NotEmpty();
        RuleFor(x => x.ModelInput).NotEmpty().MaximumLength(128);
        RuleFor(x => x.MaxAgeSeconds).InclusiveBetween(1, 86400);
        RuleFor(x => x.Fields).NotEmpty().Must(f => f is null || f.Count <= 4096).WithMessage("At most 4096 fields.");
        RuleForEach(x => x.Fields).ChildRules(field =>
        {
            field.RuleFor(f => f.Metric).NotEmpty().MaximumLength(128);
            field.RuleFor(f => f.Scale).Must(double.IsFinite).WithMessage("Scale must be a number.");
            field.RuleFor(f => f.Offset).Must(double.IsFinite).WithMessage("Offset must be a number.");
            field.RuleFor(f => f.Unit).MaximumLength(32);
        });
    }
}

public interface IIntegrationService
{
    AdapterCatalogueDto Catalogue();
    SettingsValidationDto Validate(ValidateSettingsRequest request);
    Task<AdapterConfigurationDto?> ConfigurationAsync(Guid deviceId, CancellationToken ct);
    Task<AdapterConfigurationDto> SaveConfigurationAsync(Guid deviceId, SaveAdapterConfigurationRequest request, CancellationToken ct);
    Task DeleteConfigurationAsync(Guid deviceId, CancellationToken ct);
    Task<ConnectionTestDto> TestAsync(Guid deviceId, TestConnectionRequest request, CancellationToken ct);
    Task<DiscoveryResultDto> DiscoverAsync(Guid deviceId, CancellationToken ct);
    Task<IReadOnlyList<InputMappingDto>> MappingsAsync(Guid deviceId, CancellationToken ct);
    Task<InputMappingDto> SaveMappingAsync(Guid deviceId, SaveInputMappingRequest request, CancellationToken ct);
    Task DeleteMappingAsync(Guid deviceId, Guid mappingId, CancellationToken ct);
}

/// <summary>The adapters the platform has, the adapter settings of each device, a connection test, discovery and the mapping to model inputs.</summary>
public sealed class IntegrationService(IEdgeAiDbContext db, AdapterCatalogue catalogue, IAdapterSecrets secrets, ICapabilityService capabilities, IAuditWriter audit, ICurrentActor actor, TimeProvider clock) : IIntegrationService
{
    public const int MaxSettingsLength = 16 * 1024;
    public static readonly TimeSpan TestTimeout = TimeSpan.FromSeconds(12);

    public AdapterCatalogueDto Catalogue() => new(
        [.. catalogue.Entries.Select(e => new IntegrationEntryDto(e.Key, e.Name, e.Family.ToString(), e.Availability.ToString(), e.Note, e.Adapter is null ? null : ToDto(e.Adapter)))],
        [.. secrets.Values.Keys.OrderBy(k => k, StringComparer.Ordinal)]);

    public SettingsValidationDto Validate(ValidateSettingsRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        var problems = Problems(RequireAdapter(request.AdapterKey), request.Settings);
        return new SettingsValidationDto(problems.Count == 0, problems);
    }

    public async Task<AdapterConfigurationDto?> ConfigurationAsync(Guid deviceId, CancellationToken ct)
    {
        await RequireDeviceAsync(deviceId, ct);
        var row = await db.DeviceAdapterConfigurations.AsNoTracking().SingleOrDefaultAsync(c => c.DeviceId == deviceId, ct);
        return row is null ? null : ToDto(row);
    }

    public async Task<AdapterConfigurationDto> SaveConfigurationAsync(Guid deviceId, SaveAdapterConfigurationRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        var device = await RequireDeviceAsync(deviceId, ct);
        if (device.IntegrationMode == DeviceIntegrationMode.NativeEdgeAgent)
        {
            throw new BusinessRuleException("device_runs_agent", $"{device.Name} runs the Edge AI agent and reports itself. An adapter is for devices that cannot.");
        }

        var adapter = RequireAdapter(request.AdapterKey);
        var problems = Problems(adapter, request.Settings).Where(p => !p.Message.StartsWith(SecretNotSupplied, StringComparison.Ordinal)).ToList();
        if (problems.Count > 0)
        {
            throw new ValidationException(problems.Select(p => new ValidationFailure("settings." + p.Field, p.Message)));
        }

        var now = clock.GetUtcNow();
        var row = await db.DeviceAdapterConfigurations.SingleOrDefaultAsync(c => c.DeviceId == deviceId, ct);
        if (row is null)
        {
            row = new DeviceAdapterConfiguration { DeviceId = deviceId, AdapterKey = adapter.Descriptor.Key, CreatedAt = now };
            db.DeviceAdapterConfigurations.Add(row);
        }

        row.AdapterKey = adapter.Descriptor.Key;
        row.Settings = request.Settings.GetRawText();
        row.PollIntervalSeconds = request.PollIntervalSeconds;
        row.Enabled = request.Enabled;
        row.KeepOriginalPayload = request.KeepOriginalPayload;
        row.UpdatedBy = actor.RequiredUserId;
        row.UpdatedAt = now;
        if (!await db.DeviceProtocols.AnyAsync(p => p.DeviceId == deviceId && p.Protocol == adapter.Descriptor.Protocol, ct))
        {
            db.DeviceProtocols.Add(new DeviceProtocol { DeviceId = deviceId, Protocol = adapter.Descriptor.Protocol, Source = CapabilitySource.Administrator, RecordedAt = now });
        }

        await db.SaveChangesAsync(ct);
        // The settings hold addresses and names of secrets, never secrets; the audit entry still keeps only what changed in kind.
        await audit.WriteAsync(new AuditEntry("device.adapter_configure", "Device", deviceId, AuditOutcome.Success, new { device.DeviceCode, Adapter = row.AdapterKey, row.PollIntervalSeconds, row.Enabled }), ct);
        return ToDto(row);
    }

    public async Task DeleteConfigurationAsync(Guid deviceId, CancellationToken ct)
    {
        var row = await db.DeviceAdapterConfigurations.SingleOrDefaultAsync(c => c.DeviceId == deviceId, ct) ?? throw new NotFoundException("DeviceAdapterConfiguration", deviceId);
        db.DeviceAdapterConfigurations.Remove(row);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry("device.adapter_remove", "Device", deviceId, AuditOutcome.Success, new { Adapter = row.AdapterKey }), ct);
    }

    public async Task<ConnectionTestDto> TestAsync(Guid deviceId, TestConnectionRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        var device = await RequireDeviceAsync(deviceId, ct);
        var (adapter, settings) = await ResolveAsync(deviceId, request, ct);
        var clockwatch = Stopwatch.StartNew();
        ConnectionTestDto result;
        try
        {
            var (identity, readings, diagnostics) = await ProbeAsync(adapter, settings, readTwice: true, ct);
            result = new ConnectionTestDto(true, clockwatch.ElapsedMilliseconds, identity is null ? null : new DeviceIdentityDto(identity.Manufacturer, identity.Model, identity.SerialNumber, identity.FirmwareVersion),
                [.. readings.Select(ToDto)], diagnostics, null);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            var error = ErrorNormalizer.Classify(ex, $"adapter.{adapter.Descriptor.Key}");
            result = new ConnectionTestDto(false, clockwatch.ElapsedMilliseconds, null, [], null, new ErrorDetailDto(error.Category.ToString(), error.Severity.ToString(), error.Code, error.Message, error.OriginalError));
        }

        await audit.WriteAsync(new AuditEntry("device.adapter_test", "Device", deviceId, result.Connected ? AuditOutcome.Success : AuditOutcome.Failed,
            new { device.DeviceCode, Adapter = adapter.Descriptor.Key, result.Connected, Error = result.Error?.Code }), ct);
        return result;
    }

    public async Task<DiscoveryResultDto> DiscoverAsync(Guid deviceId, CancellationToken ct)
    {
        var device = await RequireDeviceAsync(deviceId, ct);
        var notes = new List<string>();
        if (device.IntegrationMode == DeviceIntegrationMode.NativeEdgeAgent)
        {
            notes.AddRange(await capabilities.RefreshAgentFactsAsync(deviceId, ct));
        }
        else
        {
            var row = await db.DeviceAdapterConfigurations.AsNoTracking().SingleOrDefaultAsync(c => c.DeviceId == deviceId, ct);
            if (row is null)
            {
                notes.Add($"No adapter is configured for {device.Name}, so nothing can ask it. What is listed was entered by people.");
            }
            else if (catalogue.Find(row.AdapterKey) is not { } adapter)
            {
                notes.Add($"The adapter \"{row.AdapterKey}\" of this device is not part of this platform.");
            }
            else
            {
                try
                {
                    var (identity, readings, _) = await ProbeAsync(adapter, AdapterConfiguration.Parse(row.Settings, secrets.Values), readTwice: true, ct);
                    var facts = new Dictionary<string, string>(StringComparer.Ordinal);
                    void Set(string name, string? value)
                    {
                        if (!string.IsNullOrWhiteSpace(value))
                        {
                            facts[name] = value.Trim();
                        }
                    }

                    Set("identity.manufacturer", identity?.Manufacturer);
                    Set("identity.model", identity?.Model);
                    Set("identity.serial_number", identity?.SerialNumber);
                    Set("identity.firmware_version", identity?.FirmwareVersion);
                    var metrics = readings.Where(r => r.Quality != ReadingQuality.Bad).Select(r => r.Metric).Distinct(StringComparer.Ordinal).OrderBy(m => m, StringComparer.Ordinal).ToList();
                    if (metrics.Count > 0)
                    {
                        Set(CapabilityNames.Metrics, string.Join(",", metrics));
                    }

                    await capabilities.RecordDiscoveredAsync(deviceId, facts, ct);
                    if (!adapter.Descriptor.SupportsIdentification)
                    {
                        notes.Add($"The protocol {adapter.Descriptor.Protocol} has no way to ask a device who it is. Manufacturer, model and firmware stay as entered.");
                    }
                    else if (identity is null || identity == DeviceIdentity.Unknown)
                    {
                        notes.Add($"{device.Name} answered, but did not say who it is.");
                    }

                    if (metrics.Count == 0)
                    {
                        notes.Add($"{device.Name} is reachable, but one read returned no usable value.");
                    }

                    // The profile takes what the device says about itself only where nobody has entered anything.
                    var tracked = await db.Devices.SingleAsync(d => d.Id == deviceId, ct);
                    tracked.ModelNumber ??= Cut(identity?.Model, 128);
                    tracked.SerialNumber ??= Cut(identity?.SerialNumber, 128);
                    tracked.FirmwareVersion ??= Cut(identity?.FirmwareVersion, 64);
                    await db.SaveChangesAsync(ct);
                }
                catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
                {
                    var error = ErrorNormalizer.Classify(ex, $"adapter.{adapter.Descriptor.Key}");
                    notes.Add($"{device.Name} could not be asked: {error.Message} ({error.Code})");
                }
            }
        }

        var rows = await db.DeviceCapabilities.AsNoTracking().Where(c => c.DeviceId == deviceId).OrderBy(c => c.Name).ToListAsync(ct);
        await audit.WriteAsync(new AuditEntry("device.discover", "Device", deviceId, AuditOutcome.Success, new { device.DeviceCode, Capabilities = rows.Count }), ct);
        return new DiscoveryResultDto([.. rows.Select(c => new CapabilityDto(c.Name, c.Value, c.Source.ToString(), c.RecordedAt))], notes);
    }

    public async Task<IReadOnlyList<InputMappingDto>> MappingsAsync(Guid deviceId, CancellationToken ct)
    {
        await RequireDeviceAsync(deviceId, ct);
        var rows = await db.DeviceInputMappings.AsNoTracking().Where(m => m.DeviceId == deviceId).OrderBy(m => m.Model.Name).ThenBy(m => m.ModelInput)
            .Select(m => new { Row = m, ModelName = m.Model.Name }).ToListAsync(ct);
        var result = new List<InputMappingDto>(rows.Count);
        foreach (var item in rows)
        {
            result.Add(await ToDtoAsync(item.Row, item.ModelName, ct));
        }

        return result;
    }

    public async Task<InputMappingDto> SaveMappingAsync(Guid deviceId, SaveInputMappingRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        var device = await RequireDeviceAsync(deviceId, ct);
        var model = await db.Models.AsNoTracking().Where(m => m.Id == request.ModelId).Select(m => new { m.Id, m.Name }).SingleOrDefaultAsync(ct) ?? throw new NotFoundException("Model", request.ModelId);
        var input = request.ModelInput.Trim();
        var row = await db.DeviceInputMappings.SingleOrDefaultAsync(m => m.DeviceId == deviceId && m.ModelId == model.Id && m.ModelInput == input, ct);
        if (row is null)
        {
            row = new DeviceInputMapping { DeviceId = deviceId, ModelId = model.Id, ModelInput = input };
            db.DeviceInputMappings.Add(row);
        }

        row.Fields = JsonDefaults.Serialize(request.Fields.Select(f => new InputField(f.Metric.Trim(), f.Scale, f.Offset, string.IsNullOrWhiteSpace(f.Unit) ? null : f.Unit.Trim(), f.Minimum, f.Maximum)));
        row.MaxAgeSeconds = request.MaxAgeSeconds;
        row.UpdatedBy = actor.RequiredUserId;
        row.UpdatedAt = clock.GetUtcNow();
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry("device.input_mapping_save", "Device", deviceId, AuditOutcome.Success, new { device.DeviceCode, Model = model.Name, Input = input, Fields = request.Fields.Count }), ct);
        return await ToDtoAsync(row, model.Name, ct);
    }

    public async Task DeleteMappingAsync(Guid deviceId, Guid mappingId, CancellationToken ct)
    {
        var row = await db.DeviceInputMappings.SingleOrDefaultAsync(m => m.Id == mappingId && m.DeviceId == deviceId, ct) ?? throw new NotFoundException("DeviceInputMapping", mappingId);
        db.DeviceInputMappings.Remove(row);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry("device.input_mapping_remove", "Device", deviceId, AuditOutcome.Success, new { row.ModelId, row.ModelInput }), ct);
    }

    // ------------------------------------------------------------------ helpers

    private const string SecretNotSupplied = "names the secret";

    /// <summary>Connects, asks the device who it is where the protocol can, reads once and closes. Nothing is stored.</summary>
    private static async Task<(DeviceIdentity? Identity, IReadOnlyList<SourceReading> Readings, IReadOnlyDictionary<string, string> Diagnostics)> ProbeAsync(IDeviceAdapter adapter, AdapterConfiguration settings, bool readTwice, CancellationToken ct)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(TestTimeout);
        try
        {
            await using var connection = await adapter.ConnectAsync(settings, limit.Token);
            DeviceIdentity? identity = null;
            if (adapter.Descriptor.SupportsIdentification)
            {
                try
                {
                    identity = await connection.IdentifyAsync(limit.Token);
                }
                catch (AdapterException)
                {
                    // Many devices do not answer the identification request; the read below still tells whether they work.
                }
            }

            var read = await connection.ReadAsync(limit.Token);
            if (read.Readings.Count == 0 && readTwice)
            {
                // A protocol that pushes has nothing in the first instant: one short wait for the device to speak.
                await Task.Delay(TimeSpan.FromSeconds(2), limit.Token);
                read = await connection.ReadAsync(limit.Token);
            }

            var diagnostics = await connection.DiagnoseAsync(limit.Token);
            return (identity, read.Readings, diagnostics.Details);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new AdapterException(ErrorCategory.Timeout, $"adapter.{adapter.Descriptor.Key}.test_timeout", $"The device did not answer within {TestTimeout.TotalSeconds:F0} seconds.");
        }
    }

    private async Task<(IDeviceAdapter Adapter, AdapterConfiguration Settings)> ResolveAsync(Guid deviceId, TestConnectionRequest request, CancellationToken ct)
    {
        if (!string.IsNullOrWhiteSpace(request.AdapterKey))
        {
            var settings = request.Settings is { ValueKind: JsonValueKind.Object } given ? given.GetRawText() : "{}";
            if (settings.Length > MaxSettingsLength)
            {
                throw new BusinessRuleException("adapter_settings_too_large", "The settings are too large.");
            }

            return (RequireAdapter(request.AdapterKey), AdapterConfiguration.Parse(settings, secrets.Values));
        }

        var row = await db.DeviceAdapterConfigurations.AsNoTracking().SingleOrDefaultAsync(c => c.DeviceId == deviceId, ct)
            ?? throw new BusinessRuleException("adapter_not_configured", "No adapter is configured for this device. Send the settings to try with the request.");
        return (RequireAdapter(row.AdapterKey), AdapterConfiguration.Parse(row.Settings, secrets.Values));
    }

    private IDeviceAdapter RequireAdapter(string? key)
    {
        if (catalogue.Find(key) is { } adapter)
        {
            return adapter;
        }

        var known = catalogue.Entries.FirstOrDefault(e => string.Equals(e.Key, key, StringComparison.OrdinalIgnoreCase));
        throw new BusinessRuleException("adapter_not_included", known is null
            ? $"There is no adapter \"{key}\". Included: {string.Join(", ", catalogue.Adapters.Select(a => a.Key))}."
            : $"{known.Name} is not included in this platform. {known.Note}");
    }

    private List<ConfigurationProblemDto> Problems(IDeviceAdapter adapter, JsonElement settings)
    {
        if (settings.ValueKind != JsonValueKind.Object)
        {
            return [new ConfigurationProblemDto("settings", "must be a JSON object.")];
        }

        var problems = adapter.Validate(new AdapterConfiguration(settings, secrets.Values)).Problems.Select(p => new ConfigurationProblemDto(p.Field, p.Message)).ToList();
        if (settings.TryGetProperty("secret", out var secret) && secret.ValueKind == JsonValueKind.String && secret.GetString() is { Length: > 0 } name && !secrets.Values.ContainsKey(name))
        {
            problems.Add(new ConfigurationProblemDto("secret", $"{SecretNotSupplied} \"{name}\", which the platform has not been given. Supply it as AdapterSecrets__{name} where the platform runs."));
        }

        return problems;
    }

    private AdapterConfigurationDto ToDto(DeviceAdapterConfiguration row)
    {
        using var document = JsonDocument.Parse(row.Settings);
        var settings = document.RootElement.Clone();
        var adapter = catalogue.Find(row.AdapterKey);
        var problems = adapter is null ? [new ConfigurationProblemDto("adapterKey", $"The adapter \"{row.AdapterKey}\" is not part of this platform.")] : Problems(adapter, settings);
        return new AdapterConfigurationDto(row.DeviceId, row.AdapterKey, adapter?.Descriptor.Name ?? row.AdapterKey, settings, row.PollIntervalSeconds, row.Enabled, row.KeepOriginalPayload, row.UpdatedAt, problems);
    }

    private async Task<InputMappingDto> ToDtoAsync(DeviceInputMapping row, string modelName, CancellationToken ct)
    {
        var mapping = ReadingStore.ToMapping(row);
        var problems = new List<string>();
        var newest = await db.ModelInputs.AsNoTracking().Where(i => i.ModelVersion.ModelId == row.ModelId).OrderByDescending(i => i.ModelVersion.CreatedAt).Select(i => (Guid?)i.ModelVersionId).FirstOrDefaultAsync(ct);
        if (newest is null)
        {
            problems.Add("No version of this model has been inspected yet, so the mapping cannot be checked against its inputs.");
        }
        else
        {
            var input = await db.ModelInputs.AsNoTracking().Where(i => i.ModelVersionId == newest && i.Name == row.ModelInput).SingleOrDefaultAsync(ct);
            if (input is null)
            {
                var names = await db.ModelInputs.AsNoTracking().Where(i => i.ModelVersionId == newest).OrderBy(i => i.Ordinal).Select(i => i.Name).ToListAsync(ct);
                problems.Add($"The newest version of the model has no input \"{row.ModelInput}\". Its inputs: {string.Join(", ", names)}.");
            }
            else
            {
                var shape = new List<long?>();
                if (input.Shape is not null)
                {
                    using var document = JsonDocument.Parse(input.Shape);
                    shape.AddRange(document.RootElement.EnumerateArray().Select(d => d.ValueKind == JsonValueKind.Number ? (long?)d.GetInt64() : null));
                }

                problems.AddRange(InputMapper.Check(mapping, new ModelInputContract(input.Name, input.ElementType, shape)).Select(p => p.Message));
            }
        }

        return new InputMappingDto(row.Id, row.DeviceId, row.ModelId, modelName, row.ModelInput,
            [.. mapping.Fields.Select(f => new InputFieldDto(f.Metric, f.Scale, f.Offset, f.Unit, f.Minimum, f.Maximum))], row.MaxAgeSeconds, row.UpdatedAt, problems);
    }

    private async Task<Device> RequireDeviceAsync(Guid id, CancellationToken ct) =>
        await db.Devices.AsNoTracking().SingleOrDefaultAsync(d => d.Id == id, ct) ?? throw new NotFoundException("Device", id);

    public static AdapterDto ToDto(AdapterDescriptor d)
    {
        ArgumentNullException.ThrowIfNull(d);
        return new AdapterDto(d.Key, d.Name, d.Protocol, d.Family.ToString(), d.Mode.Code(), d.SupportsDiscovery, d.SupportsIdentification, d.Version, d.Description);
    }

    public static ReadingDto ToDto(SourceReading r)
    {
        ArgumentNullException.ThrowIfNull(r);
        return new ReadingDto(r.Metric, r.Value.DataType.ToString(), r.Value.Number, r.Value.Flag, r.Value.Text, r.Unit, r.Timestamp, r.Quality.ToString(), r.Detail);
    }

    private static string? Cut(string? text, int length) => string.IsNullOrWhiteSpace(text) ? null : text.Length > length ? text[..length] : text.Trim();
}
