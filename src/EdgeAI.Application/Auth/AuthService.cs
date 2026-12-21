using System.Security.Cryptography;
using EdgeAI.Application.Abstractions;
using EdgeAI.Application.Audit;
using EdgeAI.Application.Common;
using EdgeAI.Domain.Entities;
using EdgeAI.Domain.Enums;
using EdgeAI.Shared.Constants;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace EdgeAI.Application.Auth;

public interface IAuthService
{
    Task<AuthResponse> LoginAsync(LoginRequest request, CancellationToken ct);
    Task<AuthResponse> RefreshAsync(RefreshRequest request, CancellationToken ct);
    Task LogoutAsync(RefreshRequest request, CancellationToken ct);
    Task ChangePasswordAsync(ChangePasswordRequest request, CancellationToken ct);
    Task<CurrentUserDto> GetCurrentUserAsync(CancellationToken ct);
}

public sealed class AuthService(
    IEdgeAiDbContext db,
    IPasswordHasher hasher,
    ITokenService tokens,
    IAuditWriter audit,
    ICurrentActor actor,
    TimeProvider clock,
    IOptions<AuthOptions> options,
    ILogger<AuthService> logger) : IAuthService
{
    private const string InvalidCredentials = "Invalid username or password.";
    private readonly AuthOptions _options = options.Value;

    public async Task<AuthResponse> LoginAsync(LoginRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        var now = clock.GetUtcNow();
        var user = await db.Users.SingleOrDefaultAsync(u => u.Username == request.Username, ct);

        if (user is null)
        {
            // Run the hasher anyway so timing does not reveal whether the username exists.
            hasher.Verify(request.Password, LazyInitializer.EnsureInitialized(ref _dummyHash, () => hasher.Hash(Convert.ToBase64String(RandomNumberGenerator.GetBytes(24)))));
            await audit.WriteAsync(new AuditEntry("auth.login", "User", null, AuditOutcome.Denied, new { request.Username, Reason = "unknown-user" }), ct);
            throw new UnauthorizedException(InvalidCredentials);
        }

        if (!user.IsActive)
        {
            await audit.WriteAsync(new AuditEntry("auth.login", "User", user.Id, AuditOutcome.Denied, new { Reason = "inactive" }) { ActorUserId = user.Id }, ct);
            throw new UnauthorizedException(InvalidCredentials);
        }

        if (user.LockedUntil is { } lockedUntil && lockedUntil > now)
        {
            await audit.WriteAsync(new AuditEntry("auth.login", "User", user.Id, AuditOutcome.Denied, new { Reason = "locked", LockedUntil = lockedUntil }) { ActorUserId = user.Id }, ct);
            throw new UnauthorizedException($"Account is locked until {lockedUntil:u}.");
        }

        if (!hasher.Verify(request.Password, user.PasswordHash))
        {
            user.FailedLoginCount++;
            if (user.FailedLoginCount >= _options.LockoutThreshold)
            {
                user.LockedUntil = now.AddMinutes(_options.LockoutMinutes);
                user.FailedLoginCount = 0;
                logger.LogWarning("User {UserId} locked out until {LockedUntil}", user.Id, user.LockedUntil);
            }

            user.UpdatedAt = now;
            await db.SaveChangesAsync(ct);
            await audit.WriteAsync(new AuditEntry("auth.login", "User", user.Id, AuditOutcome.Denied, new { Reason = "bad-password", user.FailedLoginCount, user.LockedUntil }) { ActorUserId = user.Id }, ct);
            throw new UnauthorizedException(InvalidCredentials);
        }

        user.FailedLoginCount = 0;
        user.LockedUntil = null;
        user.LastLoginAt = now;
        user.UpdatedAt = now;
        if (hasher.NeedsRehash(user.PasswordHash))
        {
            // Made with earlier, heavier parameters: stored again with the current ones, saved together with this sign-in.
            user.PasswordHash = hasher.Hash(request.Password);
            logger.LogInformation("Password hash of user {UserId} stored again with the current parameters", user.Id);
        }

        var response = await IssueAsync(user, now, ct);
        await audit.WriteAsync(new AuditEntry("auth.login", "User", user.Id, AuditOutcome.Success, null) { ActorUserId = user.Id }, ct);
        return response;
    }

    public async Task<AuthResponse> RefreshAsync(RefreshRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        var now = clock.GetUtcNow();
        var hash = tokens.HashToken(request.RefreshToken);
        var token = await db.RefreshTokens.Include(t => t.User).SingleOrDefaultAsync(t => t.TokenHash == hash, ct);

        if (token is null)
        {
            throw new UnauthorizedException("Refresh token is invalid.");
        }

        if (token.RevokedAt is not null)
        {
            // Reuse of a rotated token: assume theft, revoke every live token of the user.
            var live = await db.RefreshTokens.Where(t => t.UserId == token.UserId && t.RevokedAt == null).ToListAsync(ct);
            foreach (var t in live)
            {
                t.RevokedAt = now;
            }

            await db.SaveChangesAsync(ct);
            await audit.WriteAsync(new AuditEntry("auth.refresh", "User", token.UserId, AuditOutcome.Denied, new { Reason = "reuse-detected", RevokedCount = live.Count }) { ActorUserId = token.UserId }, ct);
            logger.LogWarning("Refresh token reuse detected for user {UserId}; {Count} tokens revoked", token.UserId, live.Count);
            throw new UnauthorizedException("Refresh token has been revoked.");
        }

        if (token.ExpiresAt <= now || !token.User.IsActive)
        {
            throw new UnauthorizedException("Refresh token has expired.");
        }

        token.RevokedAt = now;
        var response = await IssueAsync(token.User, now, ct, replaced: token);
        await audit.WriteAsync(new AuditEntry("auth.refresh", "User", token.UserId, AuditOutcome.Success, null) { ActorUserId = token.UserId }, ct);
        return response;
    }

    public async Task LogoutAsync(RefreshRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        var hash = tokens.HashToken(request.RefreshToken);
        var token = await db.RefreshTokens.SingleOrDefaultAsync(t => t.TokenHash == hash && t.RevokedAt == null, ct);
        if (token is not null)
        {
            token.RevokedAt = clock.GetUtcNow();
            await db.SaveChangesAsync(ct);
            await audit.WriteAsync(new AuditEntry("auth.logout", "User", token.UserId, AuditOutcome.Success, null) { ActorUserId = token.UserId }, ct);
        }
    }

    public async Task ChangePasswordAsync(ChangePasswordRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        var userId = actor.RequiredUserId;
        var user = await db.Users.SingleAsync(u => u.Id == userId, ct);
        if (!hasher.Verify(request.CurrentPassword, user.PasswordHash))
        {
            await audit.WriteAsync(new AuditEntry("auth.change-password", "User", userId, AuditOutcome.Denied, new { Reason = "bad-current-password" }), ct);
            throw new UnauthorizedException("Current password is incorrect.");
        }

        var now = clock.GetUtcNow();
        user.PasswordHash = hasher.Hash(request.NewPassword);
        user.UpdatedAt = now;
        // Changing the password ends every other session.
        await db.RefreshTokens.Where(t => t.UserId == userId && t.RevokedAt == null).ExecuteUpdateAsync(s => s.SetProperty(t => t.RevokedAt, now), ct);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry("auth.change-password", "User", userId, AuditOutcome.Success, null), ct);
    }

    public async Task<CurrentUserDto> GetCurrentUserAsync(CancellationToken ct)
    {
        var userId = actor.RequiredUserId;
        var user = await db.Users.SingleOrDefaultAsync(u => u.Id == userId, ct) ?? throw new UnauthorizedException("User no longer exists.");
        var (roles, permissions) = await LoadGrantsAsync(user, ct);
        return ToDto(user, roles, permissions);
    }

    private async Task<AuthResponse> IssueAsync(User user, DateTimeOffset now, CancellationToken ct, RefreshToken? replaced = null)
    {
        if (user.OrganisationId is { } organisation && !await db.Organisations.AnyAsync(o => o.Id == organisation && o.IsActive, ct))
        {
            throw new UnauthorizedException("Your organisation is suspended.");
        }

        var (roles, permissions) = await LoadGrantsAsync(user, ct);
        var access = tokens.CreateAccessToken(user, roles, permissions);
        var refreshValue = tokens.CreateRefreshToken();
        var refresh = new RefreshToken
        {
            UserId = user.Id,
            TokenHash = tokens.HashToken(refreshValue),
            CreatedAt = now,
            ExpiresAt = now.AddHours(_options.RefreshTokenHours),
            CreatedByIp = actor.IpAddress,
        };
        db.RefreshTokens.Add(refresh);
        if (replaced is not null)
        {
            replaced.ReplacedById = refresh.Id;
        }

        await db.SaveChangesAsync(ct);
        return new AuthResponse(access.Token, access.ExpiresAt, refreshValue, refresh.ExpiresAt, ToDto(user, roles, permissions));
    }

    private async Task<(IReadOnlyList<string> Roles, IReadOnlyList<string> Permissions)> LoadGrantsAsync(User user, CancellationToken ct)
    {
        var userId = user.Id;
        var roles = await db.UserRoles.Where(ur => ur.UserId == userId).Select(ur => ur.Role.Name).OrderBy(n => n).ToListAsync(ct);
        var permissions = await db.UserRoles.Where(ur => ur.UserId == userId)
            .SelectMany(ur => ur.Role.RolePermissions.Select(rp => rp.Permission.Code))
            .Distinct().OrderBy(c => c).ToListAsync(ct);
        if (user.OrganisationId is not null)
        {
            permissions.RemoveAll(PermissionCodes.PlatformOnly.Contains);
        }

        return (roles, permissions);
    }

    private static CurrentUserDto ToDto(User user, IReadOnlyList<string> roles, IReadOnlyList<string> permissions) =>
        new(user.Id, user.Username, user.Email, user.FullName, roles, permissions, user.OrganisationId);

    /// <summary>
    /// The hash of a random password, used only to equalise timing for unknown users. Made by the hasher itself, so it costs
    /// what a real account's hash costs, also after the hasher's parameters change.
    /// </summary>
    private static string? _dummyHash;
}
