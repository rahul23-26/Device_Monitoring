# 03 - Recommended Project Structure

Monorepo with two long-lived development branches (`developement-backend`, `devlopment-frontend`)
merged into `main` through pull requests.

```
Device_Monitoring/
├── README.md
├── .gitignore
├── .editorconfig
├── Directory.Build.props                 # net10.0, nullable, warnings-as-errors, analyzers
├── Directory.Packages.props              # central package versions
├── EdgeAI.sln
│
├── src/                                  # [backend branch]
│   ├── EdgeAI.API/                       # ASP.NET Core Web API (composition root)
│   │   ├── Controllers/                  # Auth, Models, Devices, DeviceGroups, Deployments, Telemetry, Drift, Users, Roles, Audit, Notifications, SystemConfig, Agent
│   │   ├── Authentication/               # JwtOptions, DeviceCertificateAuthHandler, PermissionPolicyProvider
│   │   ├── Middleware/                    # ExceptionHandling (ProblemDetails), RequestLogging, CorrelationId
│   │   ├── Filters/                       # AuditActionFilter, IdempotencyFilter
│   │   ├── Extensions/                    # ServiceCollection / builder extensions
│   │   ├── appsettings.json               # no secrets - placeholders only
│   │   └── Program.cs
│   ├── EdgeAI.Application/
│   │   ├── Abstractions/                  # IObjectStorage, IPackageSigner, ISignatureVerifier, IDeviceCommandPublisher, ITelemetryQueue, ICertificateAuthority, ICacheStore, IDistributedLock, IClock
│   │   ├── Auth/                          # AuthService, TokenService, PasswordHasher
│   │   ├── Models/                        # ModelService, ModelVersionService, PackagingService, SigningService, dtos/, validators/
│   │   ├── Devices/                       # DeviceService, DeviceGroupService, EnrollmentService, CertificateService, dtos/, validators/
│   │   ├── Deployments/                   # CampaignService, CompatibilityValidator, RolloutPlanner, RollbackService, dtos/
│   │   ├── Telemetry/                     # TelemetryIngestService, DashboardQueryService, DriftService, dtos/
│   │   ├── Audit/                         # IAuditWriter, AuditQueryService
│   │   ├── Notifications/
│   │   ├── SystemConfig/
│   │   └── Common/                        # PagedResult<T>, Errors, Result types, mapping
│   ├── EdgeAI.Domain/
│   │   ├── Entities/                      # one class per table
│   │   ├── Enums/                         # DeviceStatus, CampaignStatus, TargetStatus, ModelFormat, ModelVersionStatus, DriftLevel ...
│   │   ├── StateMachines/                 # CampaignStateMachine, TargetStateMachine, ModelVersionLifecycle
│   │   ├── Rules/                         # CompatibilityRule, CanaryPlanRule, HealthPolicy
│   │   └── Exceptions/
│   ├── EdgeAI.Infrastructure/
│   │   ├── Persistence/                   # EdgeAiDbContext, Configurations/, Migrations/, Repositories/, BulkInsert
│   │   ├── Storage/                       # MinioObjectStorage
│   │   ├── Messaging/                     # MqttDeviceCommandPublisher, MqttStatusSubscriber, KafkaTelemetryQueue, ChannelTelemetryQueue
│   │   ├── Caching/                       # ValkeyCacheStore, ValkeyDistributedLock
│   │   ├── Security/                      # VaultTransitSigner, LocalEcdsaSigner (dev), EcdsaSignatureVerifier, VaultPkiCertificateAuthority, LocalCertificateAuthority (dev)
│   │   ├── Secrets/                       # VaultSecretProvider (AppRole)
│   │   └── Observability/                 # Serilog, OpenTelemetry/Prometheus metrics
│   ├── EdgeAI.BackgroundServices/         # separate host (also runnable inside API for dev)
│   │   ├── Rollout/                       # RolloutOrchestratorService, CampaignSchedulerService
│   │   ├── Health/                        # CanaryHealthEvaluatorService, DevicePresenceService
│   │   ├── Telemetry/                     # TelemetryIngestionService (Kafka/channel consumer), RetentionService
│   │   ├── Drift/                         # DriftAnalysisService
│   │   ├── Notifications/                 # AlertDispatcherService
│   │   └── Program.cs
│   ├── EdgeAI.Shared/                     # AOT-safe contracts shared with the agent
│   │   ├── Manifest/                      # PackageManifest, ManifestFile, ManifestSerializer (source-generated JSON)
│   │   ├── Messages/                      # DeployCommand, RollbackCommand, ConfigCommand, DeploymentProgress, Presence
│   │   ├── Telemetry/                     # InferenceWindow, DeviceSample, FeatureStats
│   │   ├── Security/                      # Sha256Helper, EcdsaVerifier
│   │   └── Constants/                     # MqttTopics, DeviceClassCodes, PermissionCodes
│   └── EdgeAI.EdgeAgent/                  # Native AOT worker (linux-x64, linux-arm64)
│       ├── Configuration/                 # AgentOptions, agent.json schema
│       ├── Registration/                  # EnrollmentClient, CertificateStore, CsrBuilder
│       ├── Commands/                      # MqttCommandListener, CommandDispatcher
│       ├── Deployment/                    # PackageDownloader, PackageVerifier, PackageInstaller (symlink swap), HealthChecker
│       ├── Inference/                     # IInferenceRuntime, OnnxInProcessRuntime, HttpInferenceRuntime, InferencePipeline, WindowAggregator
│       ├── Sensors/                       # ISensorSource, SimulatedSensorSource, MqttSensorSource
│       ├── Telemetry/                     # SqliteBuffer, TelemetryUploader, ResourceSampler
│       ├── Simulation/                    # fault injection switches (disconnect, cpu spike) for the demo
│       └── Program.cs
│
├── tests/                                # [backend branch]
│   ├── EdgeAI.Domain.Tests/              # state machines, rules
│   ├── EdgeAI.Application.Tests/         # services with in-memory abstractions
│   ├── EdgeAI.API.Tests/                 # WebApplicationFactory API tests (auth, RBAC, validation, rate limit)
│   ├── EdgeAI.Infrastructure.Tests/      # database tests against PostgreSQL (Testcontainers or TEST_DB_CONNECTION)
│   ├── EdgeAI.EdgeAgent.Tests/           # verifier, installer, buffer, sync, runtime
│   ├── EdgeAI.Integration.Tests/         # end-to-end: packaging->signing->rollout->rollback->offline sync
│   ├── EdgeAI.Security.Tests/            # tampered packages, wrong key, expired cert, missing permission
│   └── performance/                      # k6 scripts: telemetry ingestion, dashboard, fleet deployment timing
│
├── frontend/                             # [frontend branch]
│   └── edge-ai-dashboard/                # Angular 21
│       ├── src/app/core/                 # auth (interceptor, guard, token store), api client (OpenAPI generated), layout (shell, sidebar, topbar), error handling, notifications
│       ├── src/app/shared/               # reusable components: data-table, kpi-card, status-chip, confirm-dialog, empty-state, loading, chart wrappers, filters
│       ├── src/app/features/
│       │   ├── auth/                     # login
│       │   ├── dashboard/                # main KPIs
│       │   ├── models/                   # registry, upload/packaging wizard, version management
│       │   ├── devices/                  # inventory, groups, device details
│       │   ├── deployments/              # campaign management, rollout monitoring, rollback history
│       │   ├── telemetry/                # edge telemetry dashboard, model performance, drift monitoring
│       │   ├── admin/                    # users and roles, audit logs, system configuration
│       │   └── notifications/
│       ├── src/environments/             # no secrets
│       └── proxy.conf.json
│
├── ai-services/                          # [backend branch] Python 3.13 + FastAPI
│   ├── model-inference/                  # edge-side runtime: /load, /infer, /health; ONNX Runtime + TFLite
│   ├── anomaly-detection/                # train.py, export_onnx.py, export_tflite.py, make_faulty.py, models/ (generated, git-ignored)
│   └── synthetic-data-generator/         # FastAPI control + MQTT publisher of sensor streams with injectable drift/anomalies
│
├── infrastructure/                       # [backend branch]
│   ├── docker/                           # Dockerfiles, compose.dev.yml, compose.full.yml, mosquitto/, kong/, vault/, minio/
│   ├── kubernetes/                       # raw manifests (namespaces, secrets via ExternalSecrets/Vault agent)
│   ├── helm/edgeai/                      # chart: api, workers, dashboard, agent-simulator, dependencies
│   ├── monitoring/                       # prometheus.yml, grafana dashboards (json), alert rules
│   └── jenkins/                          # Jenkins in Docker that knows the pipeline job; stages/ = one script per stage of the Jenkinsfile (root)
│
├── database/                             # [backend branch]
│   ├── 01_database_setup/                # role, database, defaults
│   ├── 02_tables/ 03_indexes/ 04_constraints/ 06_views/   # generated from the migrated catalog (scripts/export-database-scripts.mjs)
│   ├── 07_seed_data/                     # permissions, roles, device classes, settings; 1xx = demo data
│   ├── 08_migrations/                    # EF Core migrations as idempotent SQL, migration_history.md, baseline/
│   └── 09_validation/                    # verify_tables, verify_indexes, verify_relationships
│
└── documentation/
    ├── architecture/                     # this phase
    ├── database/
    ├── api/
    ├── deployment/
    ├── testing/
    ├── security/
    ├── user-manual/
    └── sdlc/
```
