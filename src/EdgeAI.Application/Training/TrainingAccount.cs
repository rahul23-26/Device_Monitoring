using System.Security.Cryptography;
using EdgeAI.Application.Abstractions;
using EdgeAI.Domain.Entities;
using EdgeAI.Domain.Enums;
using Microsoft.EntityFrameworkCore;

namespace EdgeAI.Application.Training;

/// <summary>
/// The account automatic training acts as: model versions, packages, signatures and rollouts it creates name it, and so does the audit
/// log. It is inactive, so nobody can sign in with it, and its password is random and never stored anywhere readable.
/// </summary>
public static class TrainingAccount
{
    public const string Username = "auto-training";

    public static async Task<Guid> EnsureAsync(IEdgeAiDbContext db, IPasswordHasher hasher, TimeProvider clock, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(hasher);
        ArgumentNullException.ThrowIfNull(clock);
        var id = await db.Users.IgnoreQueryFilters().Where(u => u.Username == Username).Select(u => (Guid?)u.Id).FirstOrDefaultAsync(ct);
        if (id is { } existing)
        {
            return existing;
        }

        var now = clock.GetUtcNow();
        var user = new User
        {
            Username = Username,
            Email = "auto-training@edgeai.invalid",
            FullName = "Automatic training (system account, cannot sign in)",
            PasswordHash = hasher.Hash(Convert.ToBase64String(RandomNumberGenerator.GetBytes(32))),
            IsActive = false,
            CreatedAt = now,
            UpdatedAt = now,
        };
        db.Users.Add(user);
        await db.SaveChangesAsync(ct);
        return user.Id;
    }
}

/// <summary>The actor of automatic training steps.</summary>
public sealed class TrainingActor(Guid userId) : ICurrentActor
{
    public ActorType ActorType => ActorType.System;
    public Guid? UserId => userId;
    public Guid? DeviceId => null;
    public Guid? OrganisationId => null;
    public string? Name => TrainingAccount.Username;
    public string? IpAddress => null;
    public string? UserAgent => null;
    public string? RequestId => null;
    public bool HasPermission(string permissionCode) => true;
}
