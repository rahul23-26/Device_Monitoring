# Database Design - ER Diagram (Phase 1)

Target: PostgreSQL 18 (migrations also run on 17). Naming: `snake_case`; mapping to the spec's table
names is in section 3. Full column-level definitions with types, defaults and indexes are delivered in
Phase 2 (`documentation/database/schema.md` + `database/08_migrations/`); this document fixes the entities,
keys and relationships that Phase 2 implements.

## 1. ER diagram

```mermaid
erDiagram
    users ||--o{ user_roles : has
    roles ||--o{ user_roles : has
    roles ||--o{ role_permissions : grants
    permissions ||--o{ role_permissions : in
    users ||--o{ refresh_tokens : owns

    models ||--o{ model_versions : has
    model_versions ||--o{ model_packages : packaged_as
    model_packages ||--o{ model_signatures : signed_by
    model_versions ||--o{ device_model_compatibility : targets
    device_classes ||--o{ device_model_compatibility : compatible_with

    device_classes ||--o{ devices : classifies
    devices ||--o{ device_group_mapping : member
    device_groups ||--o{ device_group_mapping : contains
    devices ||--o{ device_certificates : holds
    model_versions o|--o{ devices : currently_runs
    device_groups o|--o{ device_enrollment_tokens : for
    device_classes ||--o{ device_enrollment_tokens : for

    model_versions ||--o{ deployment_campaigns : deploys
    deployment_campaigns ||--o{ deployment_campaign_groups : selects
    device_groups ||--o{ deployment_campaign_groups : in
    deployment_campaigns ||--o{ deployment_targets : has
    devices ||--o{ deployment_targets : receives
    deployment_campaigns ||--o{ deployment_history : logs
    deployment_targets o|--o{ deployment_history : detail
    deployment_campaigns ||--o{ rollback_history : rolled_back_by

    devices ||--o{ inference_telemetry : reports
    model_versions ||--o{ inference_telemetry : for
    devices ||--o{ device_telemetry : reports
    model_versions ||--o{ model_drift_metrics : measured
    devices o|--o{ model_drift_metrics : on

    users o|--o{ notifications : receives
    users o|--o{ audit_logs : acted
    devices o|--o{ audit_logs : acted

    users {
        uuid id PK
        text username UK
        text email UK
        text password_hash
        text full_name
        bool is_active
        int failed_login_count
        timestamptz locked_until
        timestamptz last_login_at
        timestamptz created_at
        timestamptz updated_at
    }
    roles {
        uuid id PK
        text name UK
        text description
        bool is_system
    }
    permissions {
        uuid id PK
        text code UK
        text description
    }
    user_roles {
        uuid user_id PK, FK
        uuid role_id PK, FK
        timestamptz assigned_at
    }
    role_permissions {
        uuid role_id PK, FK
        uuid permission_id PK, FK
    }
    refresh_tokens {
        uuid id PK
        uuid user_id FK
        text token_hash UK
        timestamptz expires_at
        timestamptz revoked_at
        uuid replaced_by_id
        timestamptz created_at
    }
    models {
        uuid id PK
        text name UK
        text description
        text task_type
        text status
        uuid created_by FK
        timestamptz created_at
        timestamptz updated_at
    }
    model_versions {
        uuid id PK
        uuid model_id FK
        text version "UK(model_id, version)"
        text format "ONNX | TFLITE"
        jsonb input_spec
        jsonb output_spec
        jsonb baseline_stats
        text file_object_key
        bigint file_size_bytes
        text checksum_sha256
        text status "Uploaded..Deprecated"
        text release_notes
        uuid created_by FK
        timestamptz created_at
        timestamptz released_at
    }
    model_packages {
        uuid id PK
        uuid model_version_id FK
        text package_object_key
        jsonb manifest
        text manifest_sha256
        text package_sha256
        bigint size_bytes
        bool is_current
        uuid created_by FK
        timestamptz created_at
    }
    model_signatures {
        uuid id PK
        uuid package_id FK
        text algorithm "ECDSA_P256_SHA256"
        text key_id
        text signature_b64
        uuid signed_by FK
        timestamptz signed_at
        text verification_status
        uuid verified_by FK
        timestamptz verified_at
        text verification_detail
    }
    device_classes {
        uuid id PK
        text code UK
        text name
        text architecture
        text[] supported_formats
        int min_memory_mb
        bool supports_local_python_runtime
    }
    devices {
        uuid id PK
        text device_code UK
        text name
        uuid device_class_id FK
        text location
        text status "Online..Error"
        text health "Healthy | Degraded | Unhealthy | Unknown"
        timestamptz last_seen_at
        timestamptz last_heartbeat_at
        text data_source "System | Mqtt | Simulated | Unknown"
        bool test_faults
        text agent_version
        text os_version
        text ip_address
        uuid current_model_version_id FK
        jsonb configuration
        jsonb hardware_info
        timestamptz registered_at
        timestamptz updated_at
    }
    device_groups {
        uuid id PK
        text name UK
        text description
        timestamptz created_at
    }
    device_group_mapping {
        uuid device_id PK, FK
        uuid group_id PK, FK
        timestamptz added_at
    }
    device_certificates {
        uuid id PK
        uuid device_id FK
        text serial_number UK
        text thumbprint_sha256 UK
        text subject
        timestamptz not_before
        timestamptz not_after
        text status "Active | Revoked | Expired"
        timestamptz issued_at
        timestamptz revoked_at
        text revocation_reason
    }
    device_model_compatibility {
        uuid model_version_id PK, FK
        uuid device_class_id PK, FK
    }
    device_enrollment_tokens {
        uuid id PK
        text token_hash UK
        uuid device_class_id FK
        uuid device_group_id FK
        timestamptz expires_at
        timestamptz used_at
        uuid used_by_device_id FK
        uuid created_by FK
        timestamptz created_at
    }
    deployment_campaigns {
        uuid id PK
        text name
        uuid model_version_id FK
        text status "Draft..RolledBack"
        int canary_percent
        int health_window_seconds
        numeric max_error_rate
        int max_p95_latency_ms
        bool auto_rollback
        int offline_grace_minutes
        timestamptz scheduled_at
        timestamptz started_at
        timestamptz canary_started_at
        timestamptz canary_passed_at
        timestamptz completed_at
        text failure_reason
        uuid created_by FK
        timestamptz created_at
        timestamptz updated_at
        xid row_version
    }
    deployment_campaign_groups {
        uuid campaign_id PK, FK
        uuid device_group_id PK, FK
    }
    deployment_targets {
        uuid id PK
        uuid campaign_id FK "UK(campaign_id, device_id)"
        uuid device_id FK
        text wave "Canary | Full"
        uuid previous_version_id FK
        text status "Pending..RolledBack"
        text last_error
        int attempt_count
        timestamptz notified_at
        timestamptz installed_at
        timestamptz healthy_at
        timestamptz failed_at
        timestamptz updated_at
    }
    deployment_history {
        bigint id PK
        uuid campaign_id FK
        uuid target_id FK
        text event_type
        text from_status
        text to_status
        text actor_type "User | System | Device"
        uuid actor_id
        jsonb details
        timestamptz occurred_at
    }
    rollback_history {
        uuid id PK
        uuid campaign_id FK
        text trigger_type "Auto | Manual"
        text trigger_reason
        uuid from_version_id FK
        uuid to_version_id FK
        timestamptz detected_at
        timestamptz started_at
        timestamptz completed_at
        int duration_ms
        int devices_total
        int devices_rolled_back
        int devices_failed
        text status
        uuid initiated_by FK
    }
    inference_telemetry {
        bigint id PK
        uuid device_id FK "UK(device_id, batch_id)"
        uuid model_version_id FK
        uuid batch_id
        timestamptz window_start
        timestamptz window_end
        int inference_count
        int success_count
        int failure_count
        int anomaly_count
        real latency_avg_ms
        real latency_p50_ms
        real latency_p95_ms
        real latency_max_ms
        bigint bytes_raw_input
        bigint bytes_uploaded
        jsonb input_stats
        jsonb error_samples
        jsonb anomaly_samples
        text data_source "System | Mqtt | Simulated | Unknown"
        timestamptz received_at
    }
    device_telemetry {
        bigint id PK
        uuid device_id FK
        timestamptz collected_at
        real cpu_percent
        int memory_used_mb
        int memory_total_mb
        int disk_used_mb
        int disk_total_mb
        real temperature_c
        bigint uptime_seconds
        bigint network_rx_bytes
        bigint network_tx_bytes
        int buffered_items
        text agent_version
        uuid model_version_id FK
        timestamptz received_at
    }
    model_drift_metrics {
        bigint id PK
        uuid model_version_id FK
        uuid device_id FK
        text feature_name
        timestamptz window_start
        timestamptz window_end
        real psi
        real mean_shift_z
        real baseline_mean
        real observed_mean
        real baseline_std
        real observed_std
        int sample_count
        text drift_level "None | Warning | Critical"
        timestamptz computed_at
    }
    notifications {
        uuid id PK
        uuid user_id FK
        text type
        text severity "Info | Warning | Critical"
        text title
        text message
        text entity_type
        uuid entity_id
        bool is_read
        timestamptz created_at
    }
    audit_logs {
        bigint id PK
        timestamptz occurred_at
        text actor_type "User | Device | System"
        uuid user_id FK
        uuid device_id FK
        text action
        text entity_type
        uuid entity_id
        text outcome "Success | Denied | Failed"
        inet ip_address
        text user_agent
        text request_id
        jsonb details
    }
    system_configurations {
        text key PK
        text value
        text value_type
        text description
        bool is_secret_reference
        uuid updated_by FK
        timestamptz updated_at
    }
```

## 2. Relationship and integrity rules

| Rule | Enforcement |
|------|-------------|
| A model version is unique per model | `UNIQUE (model_id, version)` |
| Exactly one current package per version | partial unique index `ON model_packages(model_version_id) WHERE is_current` |
| A device belongs to exactly one class | `devices.device_class_id NOT NULL` FK |
| Compatibility is explicit | `device_model_compatibility` composite PK; deployment validation joins it against each target's class |
| One target row per device per campaign | `UNIQUE (campaign_id, device_id)` |
| Telemetry batches are idempotent | `UNIQUE (device_id, batch_id)` + `ON CONFLICT DO NOTHING` |
| Campaign status transitions are legal | enforced in the domain state machine; optimistic concurrency via `xmin` (`row_version`) |
| Deleting a model with campaigns is prevented | FK `ON DELETE RESTRICT` on `deployment_campaigns.model_version_id` |
| Deleting a device cascades its mappings, certificates and targets but not audit rows | FK `ON DELETE CASCADE` on mappings/certs/targets; `ON DELETE SET NULL` on `audit_logs.device_id` |
| Enrollment token single use | `used_at IS NULL` checked inside a transaction with `FOR UPDATE` |

## 3. Mapping to the spec's table list

| Spec table | Physical table | Note |
|------------|----------------|------|
| Users | `users` | |
| Roles | `roles` | |
| Permissions | `permissions` | |
| UserRoles | `user_roles` | |
| ModelRegistry | `models` | |
| ModelVersions | `model_versions` | |
| ModelPackages | `model_packages` | |
| ModelSignatures | `model_signatures` | |
| DeviceRegistry | `devices` | |
| DeviceGroups | `device_groups` | |
| DeviceGroupMapping | `device_group_mapping` | |
| DeviceCertificates | `device_certificates` | |
| DeviceModelCompatibility | `device_model_compatibility` | |
| DeploymentCampaigns | `deployment_campaigns` | |
| DeploymentTargets | `deployment_targets` | |
| DeploymentHistory | `deployment_history` | |
| RollbackHistory | `rollback_history` | |
| InferenceTelemetry | `inference_telemetry` | |
| DeviceTelemetry | `device_telemetry` | |
| ModelDriftMetrics | `model_drift_metrics` | |
| Notifications | `notifications` | |
| AuditLogs | `audit_logs` | |
| SystemConfigurations | `system_configurations` | |

### Additional tables (each justified)

| Table | Why it is required |
|-------|--------------------|
| `role_permissions` | Roles and permissions are many-to-many; without it "server-side permission checks" cannot be data-driven. |
| `refresh_tokens` | `POST /api/auth/refresh` with rotation and revocation requires persisted, hashed refresh tokens. |
| `device_classes` | "Device classification" and "compatible device classes" need a referenced entity (architecture, supported formats, runtime capability), not a free-text column. |
| `device_enrollment_tokens` | "Secure device authentication" at first contact: one-time, expiring, hashed tokens bound to a class and optional group. |
| `deployment_campaign_groups` | A campaign selects one or more device groups (spec: "Select device groups"); many-to-many. |

No other tables are added. Role/permission seed data, device classes and default system configuration
are delivered as seed scripts in Phase 2.

## 4. Index plan (summary; full DDL in Phase 2)

| Table | Indexes |
|-------|---------|
| `devices` | `(status)`, `(device_class_id)`, `(last_seen_at)`, GIN on `configuration` only if filtering by config is needed (not planned) |
| `device_group_mapping` | PK `(device_id, group_id)` + `(group_id)` |
| `deployment_targets` | UK `(campaign_id, device_id)`, `(device_id)`, `(campaign_id, status)` |
| `deployment_history` | `(campaign_id, occurred_at)` |
| `inference_telemetry` | UK `(device_id, batch_id)`, `(device_id, window_start DESC)`, `(model_version_id, window_start DESC)`, BRIN `(window_start)` |
| `device_telemetry` | `(device_id, collected_at DESC)`, BRIN `(collected_at)` |
| `model_drift_metrics` | `(model_version_id, feature_name, window_start DESC)`, `(drift_level) WHERE drift_level <> 'None'` |
| `audit_logs` | BRIN `(occurred_at)`, `(entity_type, entity_id)`, `(user_id, occurred_at DESC)` |
| `notifications` | `(user_id, is_read, created_at DESC)` |
| `model_versions` | UK `(model_id, version)`, `(status)` |
| `device_certificates` | UK `serial_number`, UK `thumbprint_sha256`, `(device_id, status)` |
