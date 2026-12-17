using System.Globalization;
using System.Text.Json;
using EdgeAI.Application.Abstractions;
using EdgeAI.Application.Audit;
using EdgeAI.Application.Common;
using EdgeAI.Domain.Enums;
using FluentValidation;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;

namespace EdgeAI.Application.SystemConfig;

public sealed record SystemConfigurationDto(string Key, string Value, ConfigValueType ValueType, string? Description, bool IsSecretReference, DateTimeOffset UpdatedAt);
public sealed record UpdateConfigurationRequest(string Value);

public sealed class UpdateConfigurationRequestValidator : AbstractValidator<UpdateConfigurationRequest>
{
    public UpdateConfigurationRequestValidator() => RuleFor(x => x.Value).NotNull().MaximumLength(4096);
}

public interface ISystemConfigurationService
{
    Task<IReadOnlyList<SystemConfigurationDto>> ListAsync(CancellationToken ct);
    Task<SystemConfigurationDto> UpdateAsync(string key, UpdateConfigurationRequest request, CancellationToken ct);
}

/// <summary>Typed, cached read access for services and workers.</summary>
public interface ISystemConfigReader
{
    Task<int> GetIntAsync(string key, int fallback, CancellationToken ct);
    Task<decimal> GetDecimalAsync(string key, decimal fallback, CancellationToken ct);
    Task<bool> GetBoolAsync(string key, bool fallback, CancellationToken ct);
    Task<string> GetStringAsync(string key, string fallback, CancellationToken ct);
    void Invalidate(string key);
}

public sealed class SystemConfigurationService(IEdgeAiDbContext db, IAuditWriter audit, ICurrentActor actor, TimeProvider clock, ISystemConfigReader reader) : ISystemConfigurationService
{
    public async Task<IReadOnlyList<SystemConfigurationDto>> ListAsync(CancellationToken ct) =>
        await db.SystemConfigurations.AsNoTracking().OrderBy(c => c.Key)
            .Select(c => new SystemConfigurationDto(c.Key, c.Value, c.ValueType, c.Description, c.IsSecretReference, c.UpdatedAt)).ToListAsync(ct);

    public async Task<SystemConfigurationDto> UpdateAsync(string key, UpdateConfigurationRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        var entry = await db.SystemConfigurations.SingleOrDefaultAsync(c => c.Key == key, ct) ?? throw new NotFoundException("SystemConfiguration", key);
        ValidateValue(entry.ValueType, request.Value);

        var previous = entry.Value;
        entry.Value = request.Value;
        entry.UpdatedBy = actor.UserId;
        entry.UpdatedAt = clock.GetUtcNow();
        await db.SaveChangesAsync(ct);
        reader.Invalidate(key);
        await audit.WriteAsync(new AuditEntry("system.config.update", "SystemConfiguration", null, AuditOutcome.Success, new { Key = key, Previous = previous, New = request.Value }), ct);
        return new SystemConfigurationDto(entry.Key, entry.Value, entry.ValueType, entry.Description, entry.IsSecretReference, entry.UpdatedAt);
    }

    internal static void ValidateValue(ConfigValueType type, string value)
    {
        var ok = type switch
        {
            ConfigValueType.Integer => long.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out _),
            ConfigValueType.Decimal => decimal.TryParse(value, NumberStyles.Number, CultureInfo.InvariantCulture, out _),
            ConfigValueType.Boolean => bool.TryParse(value, out _),
            ConfigValueType.Json => IsJson(value),
            _ => true,
        };
        if (!ok)
        {
            throw new ValidationException([new FluentValidation.Results.ValidationFailure("value", $"Value is not a valid {type}.")]);
        }
    }

    private static bool IsJson(string value)
    {
        try
        {
            using var _ = JsonDocument.Parse(value);
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }
}

public sealed class CachedSystemConfigReader(IEdgeAiDbContext db, IMemoryCache cache) : ISystemConfigReader
{
    private static readonly TimeSpan Ttl = TimeSpan.FromSeconds(30);

    public async Task<int> GetIntAsync(string key, int fallback, CancellationToken ct) =>
        int.TryParse(await GetRawAsync(key, ct), NumberStyles.Integer, CultureInfo.InvariantCulture, out var v) ? v : fallback;

    public async Task<decimal> GetDecimalAsync(string key, decimal fallback, CancellationToken ct) =>
        decimal.TryParse(await GetRawAsync(key, ct), NumberStyles.Number, CultureInfo.InvariantCulture, out var v) ? v : fallback;

    public async Task<bool> GetBoolAsync(string key, bool fallback, CancellationToken ct) =>
        bool.TryParse(await GetRawAsync(key, ct), out var v) ? v : fallback;

    public async Task<string> GetStringAsync(string key, string fallback, CancellationToken ct) =>
        await GetRawAsync(key, ct) ?? fallback;

    public void Invalidate(string key) => cache.Remove(CacheKey(key));

    private async Task<string?> GetRawAsync(string key, CancellationToken ct) =>
        await cache.GetOrCreateAsync(CacheKey(key), async e =>
        {
            e.AbsoluteExpirationRelativeToNow = Ttl;
            return await db.SystemConfigurations.AsNoTracking().Where(c => c.Key == key).Select(c => c.Value).SingleOrDefaultAsync(ct);
        });

    private static string CacheKey(string key) => "sysconfig:" + key;
}
