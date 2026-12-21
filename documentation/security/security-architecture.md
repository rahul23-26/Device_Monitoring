# Security architecture

## What is protected

| Asset | Damage if lost or changed | Main protection |
|-------|---------------------------|-----------------|
| Model packages | A device runs foreign code or a wrong model | Signature checked on the platform and again on the device |
| Signing key | Attackers could sign packages | Never leaves the server; rotation keeps old packages valid |
| Device identity | A foreign device sends false data or reads commands | Own certificate per device, private key created on the device |
| User accounts | Wrong rollouts | Strong password hash, lockout, second person for rollouts |
| Telemetry | Wrong decisions, insight into production | TLS, separation by organisation |

## Trust boundaries

| From | To | Protection |
|------|----|------------|
| Browser | Gateway, port 443 | TLS, HTTP redirected, strict transport header, limit of 3,000 calls a minute per address |
| Gateway | API, port 8080 | Private container network, port not published |
| Device | API, port 7443 | TLS with client certificate. The API checks the chain, the dates and the revocation list in the database |
| Device | Broker, port 8883 | TLS with client certificate. The name in the certificate decides which topics the device may use |
| Device | API behind one published HTTPS address (`docker-compose.prod.yml`) | The proxy in front ends TLS, so no client certificate arrives. With `DeviceAuth:SignedRequests` (off by default) the device sends its certificate and an ECDSA signature of its key over method, path, time and body hash in headers; the API checks the signature and then the certificate as above. Accepted five minutes around its time; within that time a captured request could be repeated, which the TLS handshake on port 7443 does not allow |
| API | Database, broker 1883 | Private network and passwords from secret files. On Kubernetes also a network policy |
| API | Other systems (webhooks) | HTTPS only, signed, private network addresses refused, redirects not followed |

## Identity

**People.** Passwords are stored as Argon2id hashes with the minimum settings of the OWASP Password Storage Cheat Sheet
(19 MiB, 2 passes, 1 lane); at most two hashes are computed at the same time. Until 21 Dec 2026 the settings were 64 MiB and
3 passes: a backend limited to 512 MB (deploy portal) reached 97% of its memory with five sign-ins at once. Such an older hash
still signs in and is stored again with the current settings at that sign-in. The access token is valid for 15 minutes and stays in
the memory of the page. The refresh token is replaced on every use; using an old one again ends all sessions of that user. After five wrong
passwords the account is locked for 15 minutes. Sign-in is also limited per address.

**Devices.** An administrator creates a one-time token for a device class. The device creates its key, sends a signing request
with the token and receives its certificate. A device certificate opens no page of the console, and a user token opens no
device address.

## Permissions

The server checks one of 16 permissions on every call. The console only hides what a user may not do. The built-in roles
separate duties: an ML engineer signs models but cannot roll them out, a fleet operator prepares rollouts but cannot approve
them, and a release approver decides but cannot prepare. Even an administrator cannot approve their own rollout.

## The way of a model to a device

1. Upload: size, file ending and content are checked. The file gets a new name on the server.
2. Package: manifest with SHA-256 of every file.
3. Sign: ECDSA P-256 over the package, compatible with the cosign format.
4. Verify and release: only a verified version can be released, only a released one can be rolled out.
5. Approve: a second person agrees.
6. Device: checks checksum, signature with the stored public keys, device class and the numbers of its own order. If one check
   fails, the running model stays active.

## Secrets

The repository contains no secret. `setup.sh` creates random ones on the server, and the containers receive them as files. With
`Vault:Address` set, the API reads them from HashiCorp Vault instead. CI searches the repository for secrets on every push.

## Threats and answers

| Threat (STRIDE) | Answer | Proof |
|-----------------|--------|-------|
| Spoofing: foreign device | Certificate from the own authority | `DevicesApiTests.Device_certificate_authenticates_agent_endpoints_and_nothing_else` |
| Spoofing: forged certificate header | Headers are ignored unless configured; the gateway removes the header | `appsettings.json`, `kong.yml` |
| Tampering: changed package | Refused on the server and on the device | `PackageSecurityTests.Tampered_*`, `DeploymentTests.Tampered_package_fails_verification_and_current_model_stays` |
| Repudiation | Audit log without a change function, with user, address and request number | `AuthApiTests` |
| Information disclosure: other organisation | Filter in the database layer for every query | `PlatformApiTests` (organisation tests) |
| Information disclosure: errors | Clients get a short text and a request number, no internals | `AuthApiTests` |
| Denial of service | Limits at the gateway and per user and device; size limits for uploads | `AuthApiTests.Login_rate_limited_429` |
| Elevation of privilege | Server-side permissions; users of an organisation never get platform permissions | `AuthApiTests.Viewer_*`, `PlatformApiTests` |
| Requests to internal systems through a webhook | Address is checked after the name was resolved | `PlatformApiTests` (webhook tests) |

## OWASP Top 10

| Risk | Answer |
|------|--------|
| Broken access control | Permission on every address; tests for refused calls |
| Cryptographic failures | TLS everywhere outside the private network; only standard algorithms of .NET |
| Injection | Parameters in all database calls; Angular escapes all output; content security policy |
| Insecure design | Second person, staged rollout, automatic rollback |
| Security misconfiguration | Containers without root and without new privileges; admin interfaces off or local only |
| Vulnerable components | NuGet, npm and image scan in CI; a critical finding with a fix stops the build |
| Authentication failures | Lockout, limits, rotating refresh tokens |
| Integrity failures | Signed packages |
| Logging failures | Audit log, structured logs, alerts |
| Server-side request forgery | See webhooks above |

Open points are listed in [limitations](../limitations.md).
