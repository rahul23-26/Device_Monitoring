# Phase 3 - Backend Solution Setup and Authentication

## Objective

Stand up the layered .NET 10 backend (API host, Application services, Infrastructure adapters, Shared
contracts) with production security defaults: JWT authentication with refresh-token rotation, data-driven
RBAC enforced server-side, audit logging, rate limiting, central error handling, structured logging, OpenAPI,
health checks and Vault-backed secrets.

## Files created / changed

| Path | Purpose |
|------|---------|
| `src/EdgeAI.Shared/Constants/PermissionCodes.cs` | Permission catalog, role names, device class codes, JWT claim names, system-config keys |
| `src/EdgeAI.Application/Abstractions/*` | `IEdgeAiDbContext`, `ICurrentActor` (+ `SystemActor`), `IPasswordHasher`, `ITokenService` |
| `src/EdgeAI.Application/Common/*` | HTTP-mapped exceptions (404/409/401/403), `PagedResult`/`PagingQuery` with whitelisted sorting, JSON defaults |
| `src/EdgeAI.Application/Auth/*` | `AuthOptions`, DTOs + validators (password policy), `AuthService` (login, lockout, refresh rotation with reuse detection, logout, change password) |
| `src/EdgeAI.Application/Users/*` | `UserService`, `RoleService` (system roles immutable), DTOs + validators |
| `src/EdgeAI.Application/Audit/Audit.cs` | `AuditEntry`, `IAuditWriter`, `AuditQueryService` with filters |
| `src/EdgeAI.Application/SystemConfig/*` | Typed configuration update with validation; cached reader for workers |
| `src/EdgeAI.Application/Notifications/*` | Notification list/read + `INotificationPublisher` for workers |
| `src/EdgeAI.Infrastructure/Security/Argon2PasswordHasher.cs` | Argon2id, PHC string format; m=64 MiB, t=3, p=1 in this phase, m=19 MiB, t=2, p=1 since 21 Dec 2026 (see security-architecture.md) |
| `src/EdgeAI.Infrastructure/Security/JwtTokenService.cs` | HS256 access tokens (sub, username, typ=user, role, perm claims); random refresh tokens hashed SHA-256 |
| `src/EdgeAI.Infrastructure/Audit/EfAuditWriter.cs` | Audit rows written through an independent context so denied/failed outcomes survive rollbacks |
| `src/EdgeAI.Infrastructure/Secrets/VaultKvConfigurationSource.cs` | Vault KV v2 → IConfiguration (AppRole or token); enabled only when `Vault:Address` is set |
| `src/EdgeAI.Infrastructure/Bootstrap/DatabaseInitializer.cs` | Optional migrate + embedded seed scripts + first administrator from `Bootstrap:AdminPassword` |
| `src/EdgeAI.Infrastructure/InfrastructureServiceCollectionExtensions.cs` | Pooled DbContext factory with lazy connection-string resolution; options validation at start-up |
| `src/EdgeAI.API/Program.cs` | Composition root: Serilog, env (`EDGEAI_` prefix) + Vault config, JWT bearer, deny-by-default authorization, rate limiting, controllers with validation/audit filters, ProblemDetails, OpenAPI + Scalar, health endpoints, CORS, forwarded headers, HSTS |
| `src/EdgeAI.API/Authentication/*` | `CurrentActor`, `[RequirePermission]`, `PermissionPolicyProvider`, `PermissionAuthorizationHandler` |
| `src/EdgeAI.API/Filters/*` | `ValidationActionFilter` (FluentValidation → 400), `AuditActionFilter` (`[Audit]` endpoints) |
| `src/EdgeAI.API/Middleware/*` | `ApiExceptionHandler` (exception → ProblemDetails), `CorrelationIdMiddleware` |
| `src/EdgeAI.API/Controllers/*` | Auth, Users, Roles, Permissions, AuditLogs, SystemConfigurations, Notifications |
| `src/EdgeAI.API/appsettings*.json` | No secrets; Development enables migrate/seed and an ephemeral dev signing key |
| `tests/EdgeAI.TestSupport` | Shared `TestDatabase` fixture (EDGEAI_TEST_DB or Testcontainers) |
| `tests/EdgeAI.Infrastructure.Tests/Security/*` | Hasher and token tests |
| `tests/EdgeAI.API.Tests/*` | 13 end-to-end API tests through `WebApplicationFactory` |

## Important code decisions

- **Deny by default.** `FallbackPolicy` requires an authenticated user; every endpoint opts in with
  `[AllowAnonymous]`, `[Authorize]` or `[RequirePermission(code)]`. Permissions are claims in the 15-minute
  access token and are re-checked on every request by `PermissionAuthorizationHandler`; role/permission
  changes propagate at the next refresh.
- **Refresh-token rotation with reuse detection.** Each refresh revokes the presented token and issues a new one;
  presenting an already-rotated token revokes every live token of that user (assumed theft).
- **Lockout and timing.** 5 failures lock for 15 minutes (configurable); unknown users still pay the Argon2
  cost so timing does not reveal account existence; error messages are identical for both.
- **Audit attribution.** Auth events run before a token exists, so `AuditEntry.ActorUserId` attributes them to
  the user involved; everything else is attributed from the request principal.
- **Lazy configuration.** Connection string and JWT options are resolved when first used (not at registration)
  so Vault and the test host's in-memory configuration are honoured; options are validated at start-up.
- **Seed single-source.** The SQL seed files are embedded into Infrastructure and executed at start-up when
  `Database:SeedOnStartup` is true, so code and SQL never diverge.
- **PasswordRules** is a composable validator excluded from DI, so route strings are never mistaken for
  passwords (found by the system-configuration API test).

## Execution commands

```
set DOTNET_ROOT=%USERPROFILE%\.dotnet & set PATH=%USERPROFILE%\.dotnet;%PATH%
set EDGEAI_ConnectionStrings__EdgeAi=Host=localhost;Port=5432;Database=edgeai;Username=edgeai;Password=<from Vault>
set EDGEAI_Jwt__SigningKey=<32+ byte secret from Vault>
set EDGEAI_Bootstrap__AdminPassword=<initial admin password from Vault>
dotnet run --project src/EdgeAI.API
# Scalar UI: https://localhost:5001/swagger   OpenAPI: /openapi/v1.json   Health: /health/live, /health/ready
```

In Development with `Jwt:DevelopmentEphemeralKey=true` the signing key is generated per start.

## Testing steps and results (2026-12-17, PostgreSQL 17.5 private cluster on port 5433, `EDGEAI_TEST_DB` set)

| Suite | Tests | Result |
|-------|-------|--------|
| EdgeAI.Domain.Tests | 64 | passed |
| EdgeAI.Infrastructure.Tests (schema integrity, seeds, hasher, tokens) | 23 | passed |
| EdgeAI.API.Tests (login, 401 generic message, validation 400, 401 without token, refresh rotation + reuse revocation, Viewer 403, lockout after 5 failures, login 429, audit of denied/success, change-password session revocation, anonymous health/openapi, system-config validation + audit) | 13 | passed |

Negative scenarios covered: wrong password, unknown user, empty credentials, missing token, missing
permission, replayed refresh token, rate-limit breach, invalid configuration value.

## Completed / pending

| Requirement | Status |
|-------------|--------|
| SEC-01 JWT auth, SEC-02 RBAC server-side, SEC-07 rate limiting, SEC-08 audit, SEC-09 input validation, SEC-05 secrets outside source | Verified by tests above |
| Users/roles/permissions APIs (section 6 catalog, sections 1-2) | Implemented and verified |
| Audit log, system configuration, notifications APIs | Implemented and verified |
| SEC-10 HTTPS | HSTS + redirection enabled outside Development; TLS termination is configured in Phase 11 (Kong/Kestrel certificates) |
| Keycloak as optional OIDC authority (B-05) | Pending (Phase 11 full profile) |
| Device mTLS scheme | Pending (Phase 6) |
