using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using EdgeAI.Application.Auth;
using EdgeAI.Application.Common;
using EdgeAI.Application.Users;
using EdgeAI.Shared.Constants;
using Konscious.Security.Cryptography;

namespace EdgeAI.API.Tests;

[Collection(ApiCollection.Name)]
public sealed class AuthApiTests(TestDatabase db) : IDisposable
{
    private readonly ApiFactory _factory = new(db);

    public void Dispose() => _factory.Dispose();

    [DatabaseFact]
    public async Task Login_with_bootstrap_admin_returns_tokens_and_all_permissions()
    {
        var client = _factory.CreateClient();
        var auth = await ApiFactory.LoginAsync(client);

        Assert.False(string.IsNullOrEmpty(auth.AccessToken));
        Assert.False(string.IsNullOrEmpty(auth.RefreshToken));
        Assert.Equal(ApiFactory.AdminUser, auth.User.Username);
        Assert.Contains(RoleNames.Administrator, auth.User.Roles);
        Assert.Equal(PermissionCodes.All.Count, auth.User.Permissions.Count);
    }

    [DatabaseFact]
    public async Task Admin_without_password_in_a_copied_database_gets_the_bootstrap_password_at_start()
    {
        await ApiFactory.LoginAsync(_factory.CreateClient()); // the administrator exists

        // What infrastructure/docker/demo-data.sh does after loading the demo snapshot.
        await db.ScalarAsync<int>("update users set password_hash = '' where username = 'admin' returning 1");

        using var restarted = new ApiFactory(db);
        var auth = await ApiFactory.LoginAsync(restarted.CreateClient());
        Assert.Equal(ApiFactory.AdminUser, auth.User.Username);
        Assert.StartsWith("$argon2id$", await db.ScalarAsync<string>("select password_hash from users where username = 'admin'"), StringComparison.Ordinal);
    }

    [DatabaseFact]
    public async Task Sign_in_stores_a_hash_with_earlier_parameters_again_with_the_current_ones()
    {
        await ApiFactory.LoginAsync(_factory.CreateClient()); // the administrator exists

        // A hash as stored before 21 Dec 2026 (m=64 MiB, t=3, p=1), as in an existing database or the demo snapshot.
        var salt = RandomNumberGenerator.GetBytes(16);
        using var argon = new Argon2id(Encoding.UTF8.GetBytes(ApiFactory.AdminPassword)) { Salt = salt, MemorySize = 65536, Iterations = 3, DegreeOfParallelism = 1 };
        var earlier = $"$argon2id$v=19$m=65536,t=3,p=1${Convert.ToBase64String(salt)}${Convert.ToBase64String(argon.GetBytes(32))}";
        await db.ScalarAsync<int>($"update users set password_hash = '{earlier}' where username = 'admin' returning 1");

        var auth = await ApiFactory.LoginAsync(_factory.CreateClient());

        Assert.Equal(ApiFactory.AdminUser, auth.User.Username);
        var stored = await db.ScalarAsync<string>("select password_hash from users where username = 'admin'");
        Assert.StartsWith("$argon2id$v=19$m=19456,t=2,p=1$", stored, StringComparison.Ordinal);
        await ApiFactory.LoginAsync(_factory.CreateClient()); // and the new hash signs in
    }

    [DatabaseFact]
    public async Task Wrong_password_is_401_with_generic_message()
    {
        var client = _factory.CreateClient();
        var response = await client.PostAsJsonAsync("/api/auth/login", new LoginRequest(ApiFactory.AdminUser, "nope"));
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        var body = await response.Content.ReadAsStringAsync();
        Assert.Contains("Invalid username or password", body, StringComparison.Ordinal);
    }

    [DatabaseFact]
    public async Task Unknown_user_is_401_and_does_not_reveal_existence()
    {
        var client = _factory.CreateClient();
        var response = await client.PostAsJsonAsync("/api/auth/login", new LoginRequest("ghost", "whatever-Password-1"));
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Contains("Invalid username or password", await response.Content.ReadAsStringAsync(), StringComparison.Ordinal);
    }

    [DatabaseFact]
    public async Task Empty_credentials_are_400_validation_problem()
    {
        var client = _factory.CreateClient();
        var response = await client.PostAsJsonAsync("/api/auth/login", new LoginRequest("", ""));
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var body = await response.Content.ReadAsStringAsync();
        Assert.Contains("username", body, StringComparison.OrdinalIgnoreCase);
    }

    [DatabaseFact]
    public async Task Protected_endpoint_without_token_is_401()
    {
        var client = _factory.CreateClient();
        var response = await client.GetAsync("/api/users");
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [DatabaseFact]
    public async Task Refresh_rotates_and_reuse_of_old_token_revokes_family()
    {
        var client = _factory.CreateClient();
        var first = await ApiFactory.LoginAsync(client);

        var second = await (await client.PostAsJsonAsync("/api/auth/refresh", new RefreshRequest(first.RefreshToken))).Content.ReadFromJsonAsync<AuthResponse>(ApiFactory.Json);
        Assert.NotNull(second);
        Assert.NotEqual(first.RefreshToken, second.RefreshToken);

        // Replay the already-rotated token: must be rejected and must revoke the new one too.
        var replay = await client.PostAsJsonAsync("/api/auth/refresh", new RefreshRequest(first.RefreshToken));
        Assert.Equal(HttpStatusCode.Unauthorized, replay.StatusCode);
        var afterReplay = await client.PostAsJsonAsync("/api/auth/refresh", new RefreshRequest(second.RefreshToken));
        Assert.Equal(HttpStatusCode.Unauthorized, afterReplay.StatusCode);
    }

    [DatabaseFact]
    public async Task Viewer_cannot_create_users_but_can_read_them()
    {
        var admin = await _factory.CreateAuthenticatedClientAsync();
        var created = await (await admin.PostAsJsonAsync("/api/users", new CreateUserRequest("viewer1", "viewer1@test.local", "View Er", [RoleNames.Viewer], "Viewer-Password-99"))).Content.ReadFromJsonAsync<CreatedUserDto>(ApiFactory.Json);
        Assert.NotNull(created);

        var viewer = await _factory.CreateAuthenticatedClientAsync("viewer1", "Viewer-Password-99");
        var list = await viewer.GetAsync("/api/users");
        Assert.Equal(HttpStatusCode.OK, list.StatusCode);

        var forbidden = await viewer.PostAsJsonAsync("/api/users", new CreateUserRequest("x", "x@test.local", "X", [RoleNames.Viewer], null));
        Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);
    }

    [DatabaseFact]
    public async Task Five_failed_logins_lock_the_account()
    {
        var admin = await _factory.CreateAuthenticatedClientAsync();
        await admin.PostAsJsonAsync("/api/users", new CreateUserRequest("locky", "locky@test.local", "Lock Y", [RoleNames.Viewer], "Locky-Password-123"));

        var client = _factory.CreateClient();
        HttpResponseMessage? last = null;
        for (var i = 0; i < 5; i++)
        {
            last = await client.PostAsJsonAsync("/api/auth/login", new LoginRequest("locky", "wrong-Password-1"));
            Assert.Equal(HttpStatusCode.Unauthorized, last.StatusCode);
        }

        var locked = await client.PostAsJsonAsync("/api/auth/login", new LoginRequest("locky", "Locky-Password-123"));
        Assert.Equal(HttpStatusCode.Unauthorized, locked.StatusCode);
        Assert.Contains("locked", await locked.Content.ReadAsStringAsync(), StringComparison.OrdinalIgnoreCase);
        var user = await (await admin.GetAsync("/api/users?search=locky")).Content.ReadFromJsonAsync<PagedResult<UserDto>>(ApiFactory.Json);
        Assert.NotNull(user);
        Assert.NotNull(user.Items.Single().LockedUntil);
    }

    [DatabaseFact]
    public async Task Login_rate_limit_returns_429_after_five_requests_per_minute()
    {
        using var limited = new ApiFactory(db, loginPerMinute: 5);
        var client = limited.CreateClient();
        HttpStatusCode? status = null;
        for (var i = 0; i < 6; i++)
        {
            status = (await client.PostAsJsonAsync("/api/auth/login", new LoginRequest("nobody", "nothing-Password-1"))).StatusCode;
        }

        Assert.Equal(HttpStatusCode.TooManyRequests, status);
    }

    [DatabaseFact]
    public async Task Denied_and_successful_logins_are_audited()
    {
        var client = _factory.CreateClient();
        await client.PostAsJsonAsync("/api/auth/login", new LoginRequest(ApiFactory.AdminUser, "bad-Password-1"));
        var admin = await _factory.CreateAuthenticatedClientAsync();

        var logs = await (await admin.GetAsync("/api/audit-logs?action=auth.login&pageSize=50")).Content.ReadFromJsonAsync<PagedResult<EdgeAI.Application.Audit.AuditLogDto>>(ApiFactory.Json);
        Assert.NotNull(logs);
        Assert.Contains(logs.Items, l => l.Outcome == Domain.Enums.AuditOutcome.Denied);
        Assert.Contains(logs.Items, l => l.Outcome == Domain.Enums.AuditOutcome.Success && l.Username == ApiFactory.AdminUser);
    }

    [DatabaseFact]
    public async Task Change_password_ends_other_sessions_and_new_password_works()
    {
        var client = _factory.CreateClient();
        var auth = await ApiFactory.LoginAsync(client);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", auth.AccessToken);

        await (await client.PostAsJsonAsync("/api/users", new CreateUserRequest("changer", "changer@test.local", "Chan Ger", [RoleNames.Viewer], "Changer-Password-1"))).Content.ReadAsStringAsync();
        var changer = _factory.CreateClient();
        var changerAuth = await ApiFactory.LoginAsync(changer, "changer", "Changer-Password-1");
        changer.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", changerAuth.AccessToken);

        var change = await changer.PostAsJsonAsync("/api/auth/change-password", new ChangePasswordRequest("Changer-Password-1", "Changer-Password-2"));
        Assert.Equal(HttpStatusCode.NoContent, change.StatusCode);

        var oldRefresh = await changer.PostAsJsonAsync("/api/auth/refresh", new RefreshRequest(changerAuth.RefreshToken));
        Assert.Equal(HttpStatusCode.Unauthorized, oldRefresh.StatusCode);
        await ApiFactory.LoginAsync(_factory.CreateClient(), "changer", "Changer-Password-2");
    }

    [DatabaseFact]
    public async Task Health_and_openapi_are_anonymous()
    {
        var client = _factory.CreateClient();
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/health/live")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/health/ready")).StatusCode);
        var openapi = await client.GetAsync("/openapi/v1.json");
        Assert.Equal(HttpStatusCode.OK, openapi.StatusCode);
        Assert.Contains("/api/auth/login", await openapi.Content.ReadAsStringAsync(), StringComparison.Ordinal);
    }

    [DatabaseFact]
    public async Task System_configuration_update_validates_type_and_is_audited()
    {
        var admin = await _factory.CreateAuthenticatedClientAsync();
        var bad = await admin.PutAsJsonAsync("/api/system/configurations/presence.offline_after_seconds", new { value = "not-a-number" });
        Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);

        var ok = await admin.PutAsJsonAsync("/api/system/configurations/presence.offline_after_seconds", new { value = "120" });
        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);

        var logs = await (await admin.GetAsync("/api/audit-logs?action=system.config.update")).Content.ReadFromJsonAsync<PagedResult<EdgeAI.Application.Audit.AuditLogDto>>(ApiFactory.Json);
        Assert.NotNull(logs);
        Assert.NotEmpty(logs.Items);
    }

    [DatabaseFact]
    public async Task Session_renewal_is_not_counted_as_a_sign_in()
    {
        using var strict = new ApiFactory(db, loginPerMinute: 1);
        var client = strict.CreateClient();
        var session = await ApiFactory.LoginAsync(client);
        for (var i = 0; i < 5; i++)
        {
            var response = await client.PostAsJsonAsync("/api/auth/refresh", new RefreshRequest(session.RefreshToken));
            response.EnsureSuccessStatusCode();
            session = (await response.Content.ReadFromJsonAsync<AuthResponse>(ApiFactory.Json))!;
        }

        var secondSignIn = await client.PostAsJsonAsync("/api/auth/login", new LoginRequest(ApiFactory.AdminUser, ApiFactory.AdminPassword));
        Assert.Equal(HttpStatusCode.TooManyRequests, secondSignIn.StatusCode);
    }

    [DatabaseFact]
    public async Task Contract_describes_enums_by_name()
    {
        var contract = await _factory.CreateClient().GetStringAsync("/openapi/v1.json");
        using var document = System.Text.Json.JsonDocument.Parse(contract);
        var status = document.RootElement.GetProperty("components").GetProperty("schemas").GetProperty("CampaignStatus");
        Assert.Contains(status.GetProperty("enum").EnumerateArray(), v => v.GetString() == "RolledBack");
    }
}
