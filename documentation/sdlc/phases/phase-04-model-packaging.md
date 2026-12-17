# Phase 4 - Model Packaging and Signature Verification

## Objective

Deliver DOM-01 end to end: model registry, validated uploads of ONNX and TFLite files, versioning, package
(`.edgepkg`) and manifest generation, ECDSA P-256 signing (Vault Transit or a local key), independent
verification with tamper detection, the version lifecycle (Uploaded -> Packaged -> Signed -> Verified ->
Released -> Deprecated, Revoked) and the compatibility view used by the rollout manager.

## Files created / changed

| Path | Purpose |
|------|---------|
| `src/EdgeAI.Shared/Manifest/PackageManifest.cs` | Manifest, tensor/health-check/baseline records, `SignatureInfo`; source-generated JSON (`ManifestJsonContext`) so the Native AOT agent reads the same contract |
| `src/EdgeAI.Shared/Security/Sha256Hex.cs`, `EcdsaP256.cs` | SHA-256 hex helpers; ECDSA P-256/SHA-256 with ASN.1 DER signatures (cosign `sign-blob --key` format), PEM import/export, key fingerprint |
| `src/EdgeAI.Shared/Packaging/PackageWriter.cs` | Deterministic zip writer (fixed entry order and timestamps); appends `manifest.sig` + `signature.json` |
| `src/EdgeAI.Shared/Packaging/PackageVerifier.cs` | Single verifier used by platform and agent: signature over the exact manifest bytes with a trusted key, every file's size + SHA-256, no extra files |
| `src/EdgeAI.Application/Abstractions/IObjectStorage.cs`, `IPackageSigner.cs` | Storage and signing ports (`IPackageSigner`, `ITrustedSigningKeys`) |
| `src/EdgeAI.Application/Models/ModelDtos.cs` | DTOs, `SpecParsing` (tensor spec / baseline validation), FluentValidation validators (semver, class ids, lengths) |
| `src/EdgeAI.Application/Models/ModelFileInspector.cs` | Content inspection: ONNX ModelProto top-level protobuf walk (known fields, `ir_version`, graph present, lengths inside file) and TFLite FlatBuffer (`TFL3` identifier, root offset) |
| `src/EdgeAI.Application/Models/ModelService.cs` | Registry CRUD, upload (size, extension, content, declared-format match, SHA-256 in one pass, duplicate-file detection), spec update, release/deprecate/revoke, manifest, download link, compatibility |
| `src/EdgeAI.Application/Models/PackagingService.cs` | Re-hashes the stored file, builds manifest (file hashes, specs, target classes, runtime, health-check sample, baseline stats), writes the package, marks it current |
| `src/EdgeAI.Application/Models/SigningService.cs` | Reads `manifest.json` bytes from the stored package, checks them against the recorded hash, signs with the active key, rewrites the package with the signature, records `model_signatures` |
| `src/EdgeAI.Application/Models/VerificationService.cs` | Downloads the package, checks registry hash, runs `PackageVerifier` with all trusted keys, checks manifest ids and key id, records Verified/Failed, advances or demotes the version |
| `src/EdgeAI.Application/Models/SigningKeyService.cs` | List trusted keys, rotate |
| `src/EdgeAI.Application/Models/Streams.cs` | Header replay + hashing stream so an upload is inspected, hashed and stored in one pass |
| `src/EdgeAI.Infrastructure/Storage/FileSystemObjectStorage.cs` | Dev/test storage (atomic writes, key sanitising) |
| `src/EdgeAI.Infrastructure/Storage/MinioObjectStorage.cs` | MinIO/S3 storage with bucket bootstrap and presigned GET URLs (optional public endpoint) |
| `src/EdgeAI.Infrastructure/Signing/LocalEcdsaSigner.cs` | Key from Vault KV PEM (`Signing:Local:PrivateKeyPem`), a key directory (rotatable) or an ephemeral dev key; also serves as the trusted-key list |
| `src/EdgeAI.Infrastructure/Signing/VaultTransitSigner.cs` | Vault Transit `ecdsa-p256` signing (`marshaling_algorithm=asn1`), key versions as trusted keys, rotation |
| `src/EdgeAI.Infrastructure/InfrastructureServiceCollectionExtensions.cs` | `Storage:Provider` (FileSystem/Minio) and `Signing:Provider` (Local/VaultTransit) selection |
| `src/EdgeAI.API/Controllers/ModelsController.cs` | All DOM-01 endpoints (API catalog section 3) + `SigningKeysController` |
| `src/EdgeAI.API/appsettings*.json` | `Storage` and `Signing` sections (no secrets) |
| `src/EdgeAI.Domain/StateMachines/ModelVersionLifecycle.cs` | Spec change before release returns to Uploaded |
| `scripts/verify-package-with-cosign.sh` | Independent verification of a package with Sigstore cosign |
| `tests/EdgeAI.TestSupport/SyntheticModels.cs` | Structurally valid synthetic ONNX / TFLite bytes (no weights) |
| `tests/EdgeAI.Application.Tests/*` | 28 tests: package security, inspector, spec parsing |
| `tests/EdgeAI.API.Tests/ModelsApiTests.cs` | 8 end-to-end tests through the HTTP API |
| `documentation/api/api-catalog.md`, `documentation/architecture/07-traceability-matrix.md`, `README.md` | Catalog additions (revoke, download/content), M1-* and SEC-* statuses |

## Implementation summary

**Package format** (`.edgepkg`, zip):

```
manifest.json          exact bytes that are signed
manifest.sig           base64(ASN.1 DER ECDSA-P256/SHA-256 signature of manifest.json)   <- cosign verify-blob format
signature.json         {keyId, algorithm, signatureBase64, signedAt, signedBy}
model/model.onnx|tflite
samples/health-input.json   deterministic batch-1 sample per input tensor for the post-install health check
```

The manifest lists every content file with path, size and SHA-256, the tensor specs, target device classes,
runtime requirements, health-check expectation and the optional per-feature baseline statistics used by the
PSI drift calculation (B-13). Packaging is deterministic (fixed entry order and timestamps).

**Upload validation** (SEC-06, C-03): size against `upload.max_model_size_mb`, extension against
`upload.allowed_extensions`, then content: an ONNX file must parse as a ModelProto with only known top-level
fields, a plausible `ir_version` and a graph; a TFLite file must carry the `TFL3` identifier and a root offset
inside the file. Content, declared format and extension must agree. The SHA-256 is computed while streaming to
storage; an identical file already registered under another version is refused (409). Object keys are
server-generated; the original file name is metadata only.

**Signing and verification.** The signature covers the manifest bytes exactly as stored in the package (the
jsonb copy in `model_packages.manifest` is for querying only and is never signed or verified). Verification
re-downloads the package, compares it with the registry hash, verifies the signature with the trusted key set,
checks every file hash and size, rejects extra files, and confirms the manifest's package/version ids and key
id match the registry. Failure marks the signature `Failed`, keeps the version out of `Released`, and if the
version had already been `Verified` it is demoted to `Packaged`. Revoking marks all signatures `Failed`.

**Keys.** Dev/tests: `LocalEcdsaSigner` with a key directory (first key generated on start, rotation writes a
new key file and keeps old public keys trusted) or a PEM supplied from Vault KV via configuration. Full
profile: `VaultTransitSigner` (private key never leaves Vault; every key version remains available for
verification). `GET /api/system/signing-keys` publishes the trusted public keys; Phase 6 pins them on devices
at enrolment.

**Lifecycle.** `ModelVersionLifecycle` gained `Packaged|Signed|Verified -> Uploaded` for a specification change
before release (the old package is retired, a new package and signature are required).

## Execution commands

```
set DOTNET_ROOT=%USERPROFILE%\.dotnet & set PATH=%USERPROFILE%\.dotnet;%PATH%
dotnet build EdgeAI.slnx
set EDGEAI_TEST_DB=Host=localhost;Port=5433;Username=postgres;Database=postgres
dotnet test EdgeAI.slnx

# Development run (file-system storage under %LOCALAPPDATA%\edgeai\storage, ephemeral signing key):
dotnet run --project src/EdgeAI.API
# MinIO + Vault Transit (full profile): EDGEAI_Storage__Provider=Minio, EDGEAI_Storage__Minio__Endpoint=minio:9000,
#   EDGEAI_Storage__Minio__AccessKey / SecretKey from Vault; EDGEAI_Signing__Provider=VaultTransit,
#   EDGEAI_Signing__VaultTransit__Address=..., RoleId/SecretIdFile from the AppRole bootstrap.

# Independent cosign check of a downloaded package:
./scripts/verify-package-with-cosign.sh package.edgepkg signing-public-key.pem
```

## Testing steps and results (2026-12-17, PostgreSQL 17.5 private cluster on port 5433)

| Suite | Tests | Result |
|-------|-------|--------|
| EdgeAI.Domain.Tests | 64 | passed |
| EdgeAI.Infrastructure.Tests | 23 | passed |
| EdgeAI.Application.Tests (new) | 28 | passed |
| EdgeAI.API.Tests (13 auth + 8 models) | 21 | passed |
| **Total** | **136** | **all passed** |

Security scenarios verified: unsigned package rejected; tampered model file (valid signature, bad hash)
rejected; tampered manifest (signature mismatch) rejected; signature from an untrusted key rejected; unknown
key id rejected; extra file smuggled into a package rejected; non-zip rejected; shell script renamed
`.onnx` rejected; `.exe` rejected; TFLite content declared as ONNX rejected; invalid semver / dtype / class id
rejected; duplicate version and duplicate file conflict; package tampered in storage after signing fails
verification and release is refused; revoked version cannot be verified or released; Viewer gets 403 on
manage/sign/system endpoints; anonymous gets 401.

## Completed / pending

| Item | Status |
|------|--------|
| M1-01, M1-02, M1-04, M1-05, M1-06, M1-07, M1-09 (platform side), M1-10, SEC-04 (platform), SEC-06 | Verified by the tests above |
| M1-08 signing with the local key provider, rotation, old keys stay trusted | Verified |
| M1-08 Vault Transit signer | Implemented; **not executed** (no Vault on this PC; exercised in Phase 11 with the compose `full` profile) |
| MinIO storage adapter | Implemented; **not executed** (no Docker on this PC; tests use the file-system adapter). Will be exercised in Phase 11 |
| cosign interoperability | Signature format verified by an independent .NET ECDSA/DER check and documented in `scripts/verify-package-with-cosign.sh`; the cosign binary could not be downloaded in this session (blocked), so the script has **not been run** yet. Spec B-07 interoperability remains "asserted after the test passes" |
| M1-03 automatic metadata extraction from ONNX graphs | Pending (Python `inspect` endpoint, Phase 5); manual specs are validated now |
| M1-09 campaign guard ("only Released versions deployable") | Pending (Phase 7) |
| Agent-side verification (M2-05) | Pending (Phase 5, reuses `EdgeAI.Shared/Packaging/PackageVerifier`) |
