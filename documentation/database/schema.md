# Database Schema (Phase 2 - column level)

Generated from `database/08_migrations/0001_initial_schema.sql` (EF Core migration `InitialSchema`), which is the
single source of truth, and extended by hand for the later migrations (last: `0005_device_data_source.sql`).
PostgreSQL 18 target; checked on 17.5 (no 18-only syntax). The same schema as separate scripts: `database/02_tables` to `06_views`.

Conventions
- `snake_case` identifiers, no quoting needed. Spec-name mapping is in `er-diagram.md` section 3.
- Entity tables use `uuid` primary keys generated as UUIDv7 by the application (`Guid.CreateVersion7()`).
- Append-only tables (`deployment_history`, `inference_telemetry`, `device_telemetry`, `model_drift_metrics`,
  `audit_logs`) use `bigint GENERATED ALWAYS AS IDENTITY`.
- Enum-like columns are `character varying(32)` holding the enum name (`Online`, `Canary`, ...), so SQL users and
  DBeaver can filter without a lookup table.
- JSON documents (`input_spec`, `manifest`, `configuration`, `input_stats`, `details`, ...) are `jsonb`.
- All timestamps are `timestamp with time zone`; `created_at`/`updated_at`/`received_at` default to `now()`.
- `deployment_campaigns` uses the system column `xmin` as an optimistic-concurrency token (no extra column).
- BRIN indexes on time columns of the high-volume tables; B-tree covering indexes for the dashboard access paths;
  partial unique index `ux_model_packages_current_per_version` enforces one current package per version.

Delete behaviour summary

| Relationship | On delete |
|--------------|-----------|
| model → model_versions → model_packages → model_signatures | CASCADE |
| model_versions ← deployment_campaigns, rollback_history | RESTRICT (history is preserved; versions are deprecated/revoked, not deleted) |
| device → device_group_mapping, device_certificates, deployment_targets, telemetry, drift | CASCADE (decommission) |
| device ← audit_logs.device_id, users ← audit_logs.user_id | SET NULL (audit rows outlive actors) |
| device_classes ← devices, compatibility, enrollment tokens | RESTRICT |
| users ← created_by / signed_by / verified_by | RESTRICT |
| deployment_campaigns → groups, targets, history, rollbacks | CASCADE |
| device_groups ← deployment_campaign_groups | RESTRICT (a group referenced by a campaign cannot be deleted) |

## Tables

### device_classes

| Column | Type | Null | Default | Key |
|--------|------|------|---------|-----|
| id | uuid | no |  | PK |
| code | character varying(32) | no |  | UK |
| name | character varying(128) | no |  |  |
| architecture | character varying(16) | no |  |  |
| supported_formats | text[] | no |  |  |
| min_memory_mb | integer | no |  |  |
| supports_local_python_runtime | boolean | no | FALSE |  |
| description | character varying(512) | yes |  |  |

Indexes: `UNIQUE (code)`

### device_groups

| Column | Type | Null | Default | Key |
|--------|------|------|---------|-----|
| id | uuid | no |  | PK |
| name | character varying(128) | no |  | UK |
| description | character varying(512) | yes |  |  |
| created_at | timestamp with time zone | no | (now()) |  |
| updated_at | timestamp with time zone | no | (now()) |  |

Indexes: `UNIQUE (name)`

### permissions

| Column | Type | Null | Default | Key |
|--------|------|------|---------|-----|
| id | uuid | no |  | PK |
| code | character varying(64) | no |  | UK |
| description | character varying(256) | yes |  |  |

Indexes: `UNIQUE (code)`

### roles

| Column | Type | Null | Default | Key |
|--------|------|------|---------|-----|
| id | uuid | no |  | PK |
| name | character varying(64) | no |  | UK |
| description | character varying(256) | yes |  |  |
| is_system | boolean | no | FALSE |  |

Indexes: `UNIQUE (name)`

### users

| Column | Type | Null | Default | Key |
|--------|------|------|---------|-----|
| id | uuid | no |  | PK |
| username | character varying(64) | no |  | UK |
| email | character varying(256) | no |  | UK |
| password_hash | character varying(512) | no |  |  |
| full_name | character varying(128) | no |  |  |
| is_active | boolean | no | TRUE |  |
| failed_login_count | integer | no | 0 |  |
| locked_until | timestamp with time zone | yes |  |  |
| last_login_at | timestamp with time zone | yes |  |  |
| created_at | timestamp with time zone | no | (now()) |  |
| updated_at | timestamp with time zone | no | (now()) |  |

Indexes: `UNIQUE (email)`, `UNIQUE (username)`

### role_permissions

| Column | Type | Null | Default | Key |
|--------|------|------|---------|-----|
| role_id | uuid | no |  | PK, FK → roles.id (CASCADE) |
| permission_id | uuid | no |  | PK, FK → permissions.id (CASCADE) |

Primary key: (role_id, permission_id)

Indexes: `(permission_id)`

### models

| Column | Type | Null | Default | Key |
|--------|------|------|---------|-----|
| id | uuid | no |  | PK |
| name | character varying(128) | no |  | UK |
| description | character varying(1024) | yes |  |  |
| task_type | character varying(64) | no |  |  |
| status | character varying(32) | no | 'Active' |  |
| created_by | uuid | no |  | FK → users.id (RESTRICT) |
| created_at | timestamp with time zone | no | (now()) |  |
| updated_at | timestamp with time zone | no | (now()) |  |

Indexes: `(created_by)`, `UNIQUE (name)`, `(status)`

### notifications

| Column | Type | Null | Default | Key |
|--------|------|------|---------|-----|
| id | uuid | no |  | PK |
| user_id | uuid | yes |  | FK → users.id (CASCADE) |
| type | character varying(64) | no |  |  |
| severity | character varying(32) | no |  |  |
| title | character varying(256) | no |  |  |
| message | character varying(2048) | no |  |  |
| entity_type | character varying(64) | yes |  |  |
| entity_id | uuid | yes |  |  |
| is_read | boolean | no | FALSE |  |
| created_at | timestamp with time zone | no | (now()) |  |

Indexes: `(entity_type, entity_id)`, `(user_id, is_read, created_at DESC)`

### refresh_tokens

| Column | Type | Null | Default | Key |
|--------|------|------|---------|-----|
| id | uuid | no |  | PK |
| user_id | uuid | no |  | FK → users.id (CASCADE) |
| token_hash | character varying(64) | no |  | UK |
| expires_at | timestamp with time zone | no |  |  |
| created_at | timestamp with time zone | no | (now()) |  |
| revoked_at | timestamp with time zone | yes |  |  |
| replaced_by_id | uuid | yes |  |  |
| created_by_ip | character varying(64) | yes |  |  |

Indexes: `UNIQUE (token_hash)`, `(user_id, expires_at)`

### system_configurations

| Column | Type | Null | Default | Key |
|--------|------|------|---------|-----|
| key | character varying(128) | no |  | PK |
| value | character varying(4096) | no |  |  |
| value_type | character varying(32) | no |  |  |
| description | character varying(512) | yes |  |  |
| is_secret_reference | boolean | no | FALSE |  |
| updated_by | uuid | yes |  | FK → users.id (SET NULL) |
| updated_at | timestamp with time zone | no | (now()) |  |

Indexes: `(updated_by)`

### user_roles

| Column | Type | Null | Default | Key |
|--------|------|------|---------|-----|
| user_id | uuid | no |  | PK, FK → users.id (CASCADE) |
| role_id | uuid | no |  | PK, FK → roles.id (CASCADE) |
| assigned_at | timestamp with time zone | no | (now()) |  |

Primary key: (user_id, role_id)

Indexes: `(role_id)`

### model_versions

| Column | Type | Null | Default | Key |
|--------|------|------|---------|-----|
| id | uuid | no |  | PK |
| model_id | uuid | no |  | FK → models.id (CASCADE) |
| version | character varying(32) | no |  |  |
| format | character varying(32) | no |  |  |
| input_spec | jsonb | no |  |  |
| output_spec | jsonb | no |  |  |
| baseline_stats | jsonb | yes |  |  |
| file_object_key | character varying(512) | no |  |  |
| original_file_name | character varying(256) | no |  |  |
| file_size_bytes | bigint | no |  |  |
| checksum_sha256 | character varying(64) | no |  |  |
| status | character varying(32) | no | 'Uploaded' |  |
| release_notes | character varying(2048) | yes |  |  |
| created_by | uuid | no |  | FK → users.id (RESTRICT) |
| created_at | timestamp with time zone | no | (now()) |  |
| updated_at | timestamp with time zone | no | (now()) |  |
| released_at | timestamp with time zone | yes |  |  |

Indexes: `(checksum_sha256)`, `(created_by)`, `UNIQUE (model_id, version)`, `(status)`

### deployment_campaigns

| Column | Type | Null | Default | Key |
|--------|------|------|---------|-----|
| id | uuid | no |  | PK |
| name | character varying(128) | no |  |  |
| description | character varying(1024) | yes |  |  |
| model_version_id | uuid | no |  | FK → model_versions.id (RESTRICT) |
| status | character varying(32) | no | 'Draft' |  |
| canary_percent | integer | no | 10 |  |
| health_window_seconds | integer | no | 60 |  |
| max_error_rate | numeric(5,4) | no | 0.05 |  |
| max_p95_latency_ms | integer | no | 500 |  |
| min_inference_samples | integer | no | 20 |  |
| auto_rollback | boolean | no | TRUE |  |
| offline_grace_minutes | integer | no | 30 |  |
| scheduled_at | timestamp with time zone | yes |  |  |
| started_at | timestamp with time zone | yes |  |  |
| canary_started_at | timestamp with time zone | yes |  |  |
| canary_passed_at | timestamp with time zone | yes |  |  |
| completed_at | timestamp with time zone | yes |  |  |
| failure_reason | character varying(1024) | yes |  |  |
| created_by | uuid | no |  | FK → users.id (RESTRICT) |
| created_at | timestamp with time zone | no | (now()) |  |
| updated_at | timestamp with time zone | no | (now()) |  |

Checks: `ck_deployment_campaigns_canary_percent CHECK (canary_percent BETWEEN 1 AND 100)`; `ck_deployment_campaigns_max_error_rate CHECK (max_error_rate >= 0 AND max_error_rate <= 1)`

Indexes: `(created_at DESC)`, `(created_by)`, `(model_version_id)`, `(scheduled_at) WHERE status = 'Scheduled'`, `(status)`

### device_model_compatibility

| Column | Type | Null | Default | Key |
|--------|------|------|---------|-----|
| model_version_id | uuid | no |  | PK, FK → model_versions.id (CASCADE) |
| device_class_id | uuid | no |  | PK, FK → device_classes.id (RESTRICT) |

Primary key: (model_version_id, device_class_id)

Indexes: `(device_class_id)`

### devices

| Column | Type | Null | Default | Key |
|--------|------|------|---------|-----|
| id | uuid | no |  | PK |
| device_code | character varying(64) | no |  | UK |
| name | character varying(128) | no |  |  |
| device_class_id | uuid | no |  | FK → device_classes.id (RESTRICT) |
| location | character varying(256) | yes |  |  |
| status | character varying(32) | no | 'Offline' |  |
| health | character varying(32) | no | 'Unknown' |  |
| last_seen_at | timestamp with time zone | yes |  |  |
| last_heartbeat_at | timestamp with time zone | yes |  |  |
| data_source | character varying(32) | no | 'Unknown' |  |
| test_faults | boolean | no | false |  |
| agent_version | character varying(32) | yes |  |  |
| os_version | character varying(128) | yes |  |  |
| ip_address | character varying(64) | yes |  |  |
| current_model_version_id | uuid | yes |  | FK → model_versions.id (SET NULL) |
| configuration | jsonb | no | ('{}'::jsonb) |  |
| hardware_info | jsonb | no | ('{}'::jsonb) |  |
| registered_at | timestamp with time zone | no | (now()) |  |
| updated_at | timestamp with time zone | no | (now()) |  |

Indexes: `(current_model_version_id)`, `(device_class_id)`, `UNIQUE (device_code)`, `(last_seen_at)`, `(location)`, `(status)`

`last_seen_at` is any contact of the device; `last_heartbeat_at` only the heartbeat. `data_source` is what the device
reported in its last heartbeat: `System` (the machine's own metrics), `Mqtt` (sensors), `Simulated` (generated) or
`Unknown` (an agent that does not say, and every row from before migration 0005). `test_faults` is true while a
demonstration fault switch is on; results of that time count as simulated.

### model_packages

| Column | Type | Null | Default | Key |
|--------|------|------|---------|-----|
| id | uuid | no |  | PK |
| model_version_id | uuid | no |  | FK → model_versions.id (CASCADE), UK |
| package_object_key | character varying(512) | no |  |  |
| manifest | jsonb | no |  |  |
| manifest_sha256 | character varying(64) | no |  |  |
| package_sha256 | character varying(64) | no |  |  |
| size_bytes | bigint | no |  |  |
| is_current | boolean | no | TRUE |  |
| created_by | uuid | no |  | FK → users.id (RESTRICT) |
| created_at | timestamp with time zone | no | (now()) |  |

Indexes: `(created_by)`, `UNIQUE (model_version_id) WHERE is_current`

### deployment_campaign_groups

| Column | Type | Null | Default | Key |
|--------|------|------|---------|-----|
| campaign_id | uuid | no |  | PK, FK → deployment_campaigns.id (CASCADE) |
| device_group_id | uuid | no |  | PK, FK → device_groups.id (RESTRICT) |

Primary key: (campaign_id, device_group_id)

Indexes: `(device_group_id)`

### rollback_history

| Column | Type | Null | Default | Key |
|--------|------|------|---------|-----|
| id | uuid | no |  | PK |
| campaign_id | uuid | no |  | FK → deployment_campaigns.id (CASCADE) |
| trigger_type | character varying(32) | no |  |  |
| trigger_reason | character varying(1024) | no |  |  |
| from_version_id | uuid | no |  | FK → model_versions.id (RESTRICT) |
| to_version_id | uuid | yes |  | FK → model_versions.id (RESTRICT) |
| detected_at | timestamp with time zone | no |  |  |
| started_at | timestamp with time zone | no |  |  |
| completed_at | timestamp with time zone | yes |  |  |
| duration_ms | integer | yes |  |  |
| devices_total | integer | no | 0 |  |
| devices_rolled_back | integer | no | 0 |  |
| devices_failed | integer | no | 0 |  |
| status | character varying(32) | no | 'InProgress' |  |
| initiated_by | uuid | yes |  | FK → users.id (SET NULL) |

Indexes: `(campaign_id)`, `(detected_at DESC)`, `(from_version_id)`, `(initiated_by)`, `(to_version_id)`

### audit_logs

| Column | Type | Null | Default | Key |
|--------|------|------|---------|-----|
| id | bigint | yes | identity | PK |
| occurred_at | timestamp with time zone | no | (now()) |  |
| actor_type | character varying(32) | no |  |  |
| user_id | uuid | yes |  | FK → users.id (SET NULL) |
| device_id | uuid | yes |  | FK → devices.id (SET NULL) |
| action | character varying(64) | no |  |  |
| entity_type | character varying(64) | yes |  |  |
| entity_id | uuid | yes |  |  |
| outcome | character varying(32) | no |  |  |
| ip_address | character varying(64) | yes |  |  |
| user_agent | character varying(512) | yes |  |  |
| request_id | character varying(64) | yes |  |  |
| details | jsonb | yes |  |  |

Indexes: `BRIN (occurred_at)`, `(action)`, `(device_id)`, `(entity_type, entity_id)`, `(user_id, occurred_at DESC)`

### deployment_targets

| Column | Type | Null | Default | Key |
|--------|------|------|---------|-----|
| id | uuid | no |  | PK |
| campaign_id | uuid | no |  | FK → deployment_campaigns.id (CASCADE) |
| device_id | uuid | no |  | FK → devices.id (CASCADE) |
| wave | character varying(32) | no |  |  |
| previous_version_id | uuid | yes |  | FK → model_versions.id (SET NULL) |
| status | character varying(32) | no | 'Pending' |  |
| last_error | character varying(1024) | yes |  |  |
| attempt_count | integer | no | 0 |  |
| notified_at | timestamp with time zone | yes |  |  |
| installed_at | timestamp with time zone | yes |  |  |
| healthy_at | timestamp with time zone | yes |  |  |
| failed_at | timestamp with time zone | yes |  |  |
| rolled_back_at | timestamp with time zone | yes |  |  |
| health_check_latency_ms | integer | yes |  |  |
| updated_at | timestamp with time zone | no | (now()) |  |

Indexes: `UNIQUE (campaign_id, device_id)`, `(campaign_id, status)`, `(campaign_id, wave)`, `(device_id)`, `(previous_version_id)`

### device_certificates

| Column | Type | Null | Default | Key |
|--------|------|------|---------|-----|
| id | uuid | no |  | PK |
| device_id | uuid | no |  | FK → devices.id (CASCADE) |
| serial_number | character varying(64) | no |  | UK |
| thumbprint_sha256 | character varying(64) | no |  | UK |
| subject | character varying(256) | no |  |  |
| not_before | timestamp with time zone | no |  |  |
| not_after | timestamp with time zone | no |  |  |
| status | character varying(32) | no | 'Active' |  |
| issued_at | timestamp with time zone | no | (now()) |  |
| revoked_at | timestamp with time zone | yes |  |  |
| revocation_reason | character varying(256) | yes |  |  |

Indexes: `(device_id, status)`, `UNIQUE (serial_number)`, `UNIQUE (thumbprint_sha256)`

### device_enrollment_tokens

| Column | Type | Null | Default | Key |
|--------|------|------|---------|-----|
| id | uuid | no |  | PK |
| token_hash | character varying(64) | no |  | UK |
| device_class_id | uuid | no |  | FK → device_classes.id (RESTRICT) |
| device_group_id | uuid | yes |  | FK → device_groups.id (SET NULL) |
| description | character varying(256) | yes |  |  |
| expires_at | timestamp with time zone | no |  |  |
| used_at | timestamp with time zone | yes |  |  |
| used_by_device_id | uuid | yes |  | FK → devices.id (SET NULL) |
| revoked_at | timestamp with time zone | yes |  |  |
| created_by | uuid | no |  | FK → users.id (RESTRICT) |
| created_at | timestamp with time zone | no | (now()) |  |

Indexes: `(created_by)`, `(device_class_id)`, `(device_group_id)`, `(expires_at)`, `UNIQUE (token_hash)`, `(used_by_device_id)`

### device_group_mapping

| Column | Type | Null | Default | Key |
|--------|------|------|---------|-----|
| device_id | uuid | no |  | PK, FK → devices.id (CASCADE) |
| group_id | uuid | no |  | PK, FK → device_groups.id (CASCADE) |
| added_at | timestamp with time zone | no | (now()) |  |

Primary key: (device_id, group_id)

Indexes: `(group_id)`

### device_telemetry

| Column | Type | Null | Default | Key |
|--------|------|------|---------|-----|
| id | bigint | yes | identity | PK |
| device_id | uuid | no |  | FK → devices.id (CASCADE) |
| collected_at | timestamp with time zone | no |  |  |
| cpu_percent | real | no |  |  |
| memory_used_mb | integer | no |  |  |
| memory_total_mb | integer | no |  |  |
| disk_used_mb | integer | no |  |  |
| disk_total_mb | integer | no |  |  |
| temperature_c | real | yes |  |  |
| uptime_seconds | bigint | no |  |  |
| network_rx_bytes | bigint | no |  |  |
| network_tx_bytes | bigint | no |  |  |
| buffered_items | integer | no |  |  |
| agent_version | character varying(32) | yes |  |  |
| model_version_id | uuid | yes |  | FK → model_versions.id (SET NULL) |
| received_at | timestamp with time zone | no | (now()) |  |

Indexes: `BRIN (collected_at)`, `(device_id, collected_at DESC)`, `(model_version_id)`

### inference_telemetry

| Column | Type | Null | Default | Key |
|--------|------|------|---------|-----|
| id | bigint | yes | identity | PK |
| device_id | uuid | no |  | FK → devices.id (CASCADE) |
| model_version_id | uuid | no |  | FK → model_versions.id (CASCADE) |
| batch_id | uuid | no |  |  |
| window_start | timestamp with time zone | no |  |  |
| window_end | timestamp with time zone | no |  |  |
| inference_count | integer | no |  |  |
| success_count | integer | no |  |  |
| failure_count | integer | no |  |  |
| anomaly_count | integer | no |  |  |
| latency_avg_ms | real | no |  |  |
| latency_p50_ms | real | no |  |  |
| latency_p95_ms | real | no |  |  |
| latency_max_ms | real | no |  |  |
| bytes_raw_input | bigint | no |  |  |
| bytes_uploaded | bigint | no |  |  |
| input_stats | jsonb | yes |  |  |
| error_samples | jsonb | yes |  |  |
| anomaly_samples | jsonb | yes |  |  |
| data_source | character varying(32) | no | 'Unknown' |  |
| received_at | timestamp with time zone | no | (now()) |  |

`data_source` is the origin of the input of this window (`System`, `Mqtt`, `Simulated`, `Unknown`); a window computed
while a fault switch was on is `Simulated`. The dashboard with `?source=real` counts `System` and `Mqtt` only.

Indexes: `BRIN (window_start)`, `UNIQUE (device_id, batch_id)`, `(device_id, window_start DESC)`, `(model_version_id, window_start DESC)`

### model_drift_metrics

| Column | Type | Null | Default | Key |
|--------|------|------|---------|-----|
| id | bigint | yes | identity | PK |
| model_version_id | uuid | no |  | FK → model_versions.id (CASCADE) |
| device_id | uuid | yes |  | FK → devices.id (CASCADE) |
| feature_name | character varying(64) | no |  |  |
| window_start | timestamp with time zone | no |  |  |
| window_end | timestamp with time zone | no |  |  |
| psi | real | no |  |  |
| mean_shift_z | real | no |  |  |
| baseline_mean | real | no |  |  |
| observed_mean | real | no |  |  |
| baseline_std | real | no |  |  |
| observed_std | real | no |  |  |
| sample_count | integer | no |  |  |
| drift_level | character varying(32) | no |  |  |
| computed_at | timestamp with time zone | no | (now()) |  |

Indexes: `BRIN (window_start)`, `(drift_level) WHERE drift_level <> 'None'`, `(device_id)`, `(model_version_id, feature_name, window_start DESC)`

### model_signatures

| Column | Type | Null | Default | Key |
|--------|------|------|---------|-----|
| id | uuid | no |  | PK |
| package_id | uuid | no |  | FK → model_packages.id (CASCADE) |
| algorithm | character varying(32) | no |  |  |
| key_id | character varying(128) | no |  |  |
| signature_base64 | character varying(1024) | no |  |  |
| signed_by | uuid | no |  | FK → users.id (RESTRICT) |
| signed_at | timestamp with time zone | no | (now()) |  |
| verification_status | character varying(32) | no | 'Pending' |  |
| verified_by | uuid | yes |  | FK → users.id (RESTRICT) |
| verified_at | timestamp with time zone | yes |  |  |
| verification_detail | character varying(1024) | yes |  |  |

Indexes: `(package_id, signed_at)`, `(signed_by)`, `(verified_by)`

### deployment_history

| Column | Type | Null | Default | Key |
|--------|------|------|---------|-----|
| id | bigint | yes | identity | PK |
| campaign_id | uuid | no |  | FK → deployment_campaigns.id (CASCADE) |
| target_id | uuid | yes |  | FK → deployment_targets.id (SET NULL) |
| event_type | character varying(64) | no |  |  |
| from_status | character varying(32) | yes |  |  |
| to_status | character varying(32) | yes |  |  |
| actor_type | character varying(32) | no |  |  |
| actor_id | uuid | yes |  |  |
| details | jsonb | yes |  |  |
| occurred_at | timestamp with time zone | no | (now()) |  |

Indexes: `(campaign_id, occurred_at)`, `(target_id)`

