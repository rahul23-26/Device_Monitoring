CREATE TABLE IF NOT EXISTS __ef_migrations_history (
    migration_id character varying(150) NOT NULL,
    product_version character varying(32) NOT NULL,
    CONSTRAINT pk___ef_migrations_history PRIMARY KEY (migration_id)
);

START TRANSACTION;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261217064642_InitialSchema') THEN
    CREATE TABLE device_classes (
        id uuid NOT NULL,
        code character varying(32) NOT NULL,
        name character varying(128) NOT NULL,
        architecture character varying(16) NOT NULL,
        supported_formats text[] NOT NULL,
        min_memory_mb integer NOT NULL,
        supports_local_python_runtime boolean NOT NULL DEFAULT FALSE,
        description character varying(512),
        CONSTRAINT pk_device_classes PRIMARY KEY (id)
    );
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261217064642_InitialSchema') THEN
    CREATE TABLE device_groups (
        id uuid NOT NULL,
        name character varying(128) NOT NULL,
        description character varying(512),
        created_at timestamp with time zone NOT NULL DEFAULT (now()),
        updated_at timestamp with time zone NOT NULL DEFAULT (now()),
        CONSTRAINT pk_device_groups PRIMARY KEY (id)
    );
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261217064642_InitialSchema') THEN
    CREATE TABLE permissions (
        id uuid NOT NULL,
        code character varying(64) NOT NULL,
        description character varying(256),
        CONSTRAINT pk_permissions PRIMARY KEY (id)
    );
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261217064642_InitialSchema') THEN
    CREATE TABLE roles (
        id uuid NOT NULL,
        name character varying(64) NOT NULL,
        description character varying(256),
        is_system boolean NOT NULL DEFAULT FALSE,
        CONSTRAINT pk_roles PRIMARY KEY (id)
    );
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261217064642_InitialSchema') THEN
    CREATE TABLE users (
        id uuid NOT NULL,
        username character varying(64) NOT NULL,
        email character varying(256) NOT NULL,
        password_hash character varying(512) NOT NULL,
        full_name character varying(128) NOT NULL,
        is_active boolean NOT NULL DEFAULT TRUE,
        failed_login_count integer NOT NULL DEFAULT 0,
        locked_until timestamp with time zone,
        last_login_at timestamp with time zone,
        created_at timestamp with time zone NOT NULL DEFAULT (now()),
        updated_at timestamp with time zone NOT NULL DEFAULT (now()),
        CONSTRAINT pk_users PRIMARY KEY (id)
    );
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261217064642_InitialSchema') THEN
    CREATE TABLE role_permissions (
        role_id uuid NOT NULL,
        permission_id uuid NOT NULL,
        CONSTRAINT pk_role_permissions PRIMARY KEY (role_id, permission_id),
        CONSTRAINT fk_role_permissions_permissions_permission_id FOREIGN KEY (permission_id) REFERENCES permissions (id) ON DELETE CASCADE,
        CONSTRAINT fk_role_permissions_roles_role_id FOREIGN KEY (role_id) REFERENCES roles (id) ON DELETE CASCADE
    );
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261217064642_InitialSchema') THEN
    CREATE TABLE models (
        id uuid NOT NULL,
        name character varying(128) NOT NULL,
        description character varying(1024),
        task_type character varying(64) NOT NULL,
        status character varying(32) NOT NULL DEFAULT 'Active',
        created_by uuid NOT NULL,
        created_at timestamp with time zone NOT NULL DEFAULT (now()),
        updated_at timestamp with time zone NOT NULL DEFAULT (now()),
        CONSTRAINT pk_models PRIMARY KEY (id),
        CONSTRAINT fk_models_users_created_by FOREIGN KEY (created_by) REFERENCES users (id) ON DELETE RESTRICT
    );
    COMMENT ON TABLE models IS 'Spec: ModelRegistry';
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261217064642_InitialSchema') THEN
    CREATE TABLE notifications (
        id uuid NOT NULL,
        user_id uuid,
        type character varying(64) NOT NULL,
        severity character varying(32) NOT NULL,
        title character varying(256) NOT NULL,
        message character varying(2048) NOT NULL,
        entity_type character varying(64),
        entity_id uuid,
        is_read boolean NOT NULL DEFAULT FALSE,
        created_at timestamp with time zone NOT NULL DEFAULT (now()),
        CONSTRAINT pk_notifications PRIMARY KEY (id),
        CONSTRAINT fk_notifications_users_user_id FOREIGN KEY (user_id) REFERENCES users (id) ON DELETE CASCADE
    );
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261217064642_InitialSchema') THEN
    CREATE TABLE refresh_tokens (
        id uuid NOT NULL,
        user_id uuid NOT NULL,
        token_hash character varying(64) NOT NULL,
        expires_at timestamp with time zone NOT NULL,
        created_at timestamp with time zone NOT NULL DEFAULT (now()),
        revoked_at timestamp with time zone,
        replaced_by_id uuid,
        created_by_ip character varying(64),
        CONSTRAINT pk_refresh_tokens PRIMARY KEY (id),
        CONSTRAINT fk_refresh_tokens_users_user_id FOREIGN KEY (user_id) REFERENCES users (id) ON DELETE CASCADE
    );
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261217064642_InitialSchema') THEN
    CREATE TABLE system_configurations (
        key character varying(128) NOT NULL,
        value character varying(4096) NOT NULL,
        value_type character varying(32) NOT NULL,
        description character varying(512),
        is_secret_reference boolean NOT NULL DEFAULT FALSE,
        updated_by uuid,
        updated_at timestamp with time zone NOT NULL DEFAULT (now()),
        CONSTRAINT pk_system_configurations PRIMARY KEY (key),
        CONSTRAINT fk_system_configurations_users_updated_by FOREIGN KEY (updated_by) REFERENCES users (id) ON DELETE SET NULL
    );
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261217064642_InitialSchema') THEN
    CREATE TABLE user_roles (
        user_id uuid NOT NULL,
        role_id uuid NOT NULL,
        assigned_at timestamp with time zone NOT NULL DEFAULT (now()),
        CONSTRAINT pk_user_roles PRIMARY KEY (user_id, role_id),
        CONSTRAINT fk_user_roles_roles_role_id FOREIGN KEY (role_id) REFERENCES roles (id) ON DELETE CASCADE,
        CONSTRAINT fk_user_roles_users_user_id FOREIGN KEY (user_id) REFERENCES users (id) ON DELETE CASCADE
    );
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261217064642_InitialSchema') THEN
    CREATE TABLE model_versions (
        id uuid NOT NULL,
        model_id uuid NOT NULL,
        version character varying(32) NOT NULL,
        format character varying(32) NOT NULL,
        input_spec jsonb NOT NULL,
        output_spec jsonb NOT NULL,
        baseline_stats jsonb,
        file_object_key character varying(512) NOT NULL,
        original_file_name character varying(256) NOT NULL,
        file_size_bytes bigint NOT NULL,
        checksum_sha256 character varying(64) NOT NULL,
        status character varying(32) NOT NULL DEFAULT 'Uploaded',
        release_notes character varying(2048),
        created_by uuid NOT NULL,
        created_at timestamp with time zone NOT NULL DEFAULT (now()),
        updated_at timestamp with time zone NOT NULL DEFAULT (now()),
        released_at timestamp with time zone,
        CONSTRAINT pk_model_versions PRIMARY KEY (id),
        CONSTRAINT fk_model_versions_models_model_id FOREIGN KEY (model_id) REFERENCES models (id) ON DELETE CASCADE,
        CONSTRAINT fk_model_versions_users_created_by FOREIGN KEY (created_by) REFERENCES users (id) ON DELETE RESTRICT
    );
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261217064642_InitialSchema') THEN
    CREATE TABLE deployment_campaigns (
        id uuid NOT NULL,
        name character varying(128) NOT NULL,
        description character varying(1024),
        model_version_id uuid NOT NULL,
        status character varying(32) NOT NULL DEFAULT 'Draft',
        canary_percent integer NOT NULL DEFAULT 10,
        health_window_seconds integer NOT NULL DEFAULT 60,
        max_error_rate numeric(5,4) NOT NULL DEFAULT 0.05,
        max_p95_latency_ms integer NOT NULL DEFAULT 500,
        min_inference_samples integer NOT NULL DEFAULT 20,
        auto_rollback boolean NOT NULL DEFAULT TRUE,
        offline_grace_minutes integer NOT NULL DEFAULT 30,
        scheduled_at timestamp with time zone,
        started_at timestamp with time zone,
        canary_started_at timestamp with time zone,
        canary_passed_at timestamp with time zone,
        completed_at timestamp with time zone,
        failure_reason character varying(1024),
        created_by uuid NOT NULL,
        created_at timestamp with time zone NOT NULL DEFAULT (now()),
        updated_at timestamp with time zone NOT NULL DEFAULT (now()),
        CONSTRAINT pk_deployment_campaigns PRIMARY KEY (id),
        CONSTRAINT ck_deployment_campaigns_canary_percent CHECK (canary_percent BETWEEN 1 AND 100),
        CONSTRAINT ck_deployment_campaigns_max_error_rate CHECK (max_error_rate >= 0 AND max_error_rate <= 1),
        CONSTRAINT fk_deployment_campaigns_model_versions_model_version_id FOREIGN KEY (model_version_id) REFERENCES model_versions (id) ON DELETE RESTRICT,
        CONSTRAINT fk_deployment_campaigns_users_created_by FOREIGN KEY (created_by) REFERENCES users (id) ON DELETE RESTRICT
    );
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261217064642_InitialSchema') THEN
    CREATE TABLE device_model_compatibility (
        model_version_id uuid NOT NULL,
        device_class_id uuid NOT NULL,
        CONSTRAINT pk_device_model_compatibility PRIMARY KEY (model_version_id, device_class_id),
        CONSTRAINT fk_device_model_compatibility_device_classes_device_class_id FOREIGN KEY (device_class_id) REFERENCES device_classes (id) ON DELETE RESTRICT,
        CONSTRAINT fk_device_model_compatibility_model_versions_model_version_id FOREIGN KEY (model_version_id) REFERENCES model_versions (id) ON DELETE CASCADE
    );
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261217064642_InitialSchema') THEN
    CREATE TABLE devices (
        id uuid NOT NULL,
        device_code character varying(64) NOT NULL,
        name character varying(128) NOT NULL,
        device_class_id uuid NOT NULL,
        location character varying(256),
        status character varying(32) NOT NULL DEFAULT 'Offline',
        health character varying(32) NOT NULL DEFAULT 'Unknown',
        last_seen_at timestamp with time zone,
        agent_version character varying(32),
        os_version character varying(128),
        ip_address character varying(64),
        current_model_version_id uuid,
        configuration jsonb NOT NULL DEFAULT ('{}'::jsonb),
        hardware_info jsonb NOT NULL DEFAULT ('{}'::jsonb),
        registered_at timestamp with time zone NOT NULL DEFAULT (now()),
        updated_at timestamp with time zone NOT NULL DEFAULT (now()),
        CONSTRAINT pk_devices PRIMARY KEY (id),
        CONSTRAINT fk_devices_device_classes_device_class_id FOREIGN KEY (device_class_id) REFERENCES device_classes (id) ON DELETE RESTRICT,
        CONSTRAINT fk_devices_model_versions_current_model_version_id FOREIGN KEY (current_model_version_id) REFERENCES model_versions (id) ON DELETE SET NULL
    );
    COMMENT ON TABLE devices IS 'Spec: DeviceRegistry';
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261217064642_InitialSchema') THEN
    CREATE TABLE model_packages (
        id uuid NOT NULL,
        model_version_id uuid NOT NULL,
        package_object_key character varying(512) NOT NULL,
        manifest jsonb NOT NULL,
        manifest_sha256 character varying(64) NOT NULL,
        package_sha256 character varying(64) NOT NULL,
        size_bytes bigint NOT NULL,
        is_current boolean NOT NULL DEFAULT TRUE,
        created_by uuid NOT NULL,
        created_at timestamp with time zone NOT NULL DEFAULT (now()),
        CONSTRAINT pk_model_packages PRIMARY KEY (id),
        CONSTRAINT fk_model_packages_model_versions_model_version_id FOREIGN KEY (model_version_id) REFERENCES model_versions (id) ON DELETE CASCADE,
        CONSTRAINT fk_model_packages_users_created_by FOREIGN KEY (created_by) REFERENCES users (id) ON DELETE RESTRICT
    );
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261217064642_InitialSchema') THEN
    CREATE TABLE deployment_campaign_groups (
        campaign_id uuid NOT NULL,
        device_group_id uuid NOT NULL,
        CONSTRAINT pk_deployment_campaign_groups PRIMARY KEY (campaign_id, device_group_id),
        CONSTRAINT fk_deployment_campaign_groups_deployment_campaigns_campaign_id FOREIGN KEY (campaign_id) REFERENCES deployment_campaigns (id) ON DELETE CASCADE,
        CONSTRAINT fk_deployment_campaign_groups_device_groups_device_group_id FOREIGN KEY (device_group_id) REFERENCES device_groups (id) ON DELETE RESTRICT
    );
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261217064642_InitialSchema') THEN
    CREATE TABLE rollback_history (
        id uuid NOT NULL,
        campaign_id uuid NOT NULL,
        trigger_type character varying(32) NOT NULL,
        trigger_reason character varying(1024) NOT NULL,
        from_version_id uuid NOT NULL,
        to_version_id uuid,
        detected_at timestamp with time zone NOT NULL,
        started_at timestamp with time zone NOT NULL,
        completed_at timestamp with time zone,
        duration_ms integer,
        devices_total integer NOT NULL DEFAULT 0,
        devices_rolled_back integer NOT NULL DEFAULT 0,
        devices_failed integer NOT NULL DEFAULT 0,
        status character varying(32) NOT NULL DEFAULT 'InProgress',
        initiated_by uuid,
        CONSTRAINT pk_rollback_history PRIMARY KEY (id),
        CONSTRAINT fk_rollback_history_deployment_campaigns_campaign_id FOREIGN KEY (campaign_id) REFERENCES deployment_campaigns (id) ON DELETE CASCADE,
        CONSTRAINT fk_rollback_history_model_versions_from_version_id FOREIGN KEY (from_version_id) REFERENCES model_versions (id) ON DELETE RESTRICT,
        CONSTRAINT fk_rollback_history_model_versions_to_version_id FOREIGN KEY (to_version_id) REFERENCES model_versions (id) ON DELETE RESTRICT,
        CONSTRAINT fk_rollback_history_users_initiated_by FOREIGN KEY (initiated_by) REFERENCES users (id) ON DELETE SET NULL
    );
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261217064642_InitialSchema') THEN
    CREATE TABLE audit_logs (
        id bigint GENERATED ALWAYS AS IDENTITY,
        occurred_at timestamp with time zone NOT NULL DEFAULT (now()),
        actor_type character varying(32) NOT NULL,
        user_id uuid,
        device_id uuid,
        action character varying(64) NOT NULL,
        entity_type character varying(64),
        entity_id uuid,
        outcome character varying(32) NOT NULL,
        ip_address character varying(64),
        user_agent character varying(512),
        request_id character varying(64),
        details jsonb,
        CONSTRAINT pk_audit_logs PRIMARY KEY (id),
        CONSTRAINT fk_audit_logs_devices_device_id FOREIGN KEY (device_id) REFERENCES devices (id) ON DELETE SET NULL,
        CONSTRAINT fk_audit_logs_users_user_id FOREIGN KEY (user_id) REFERENCES users (id) ON DELETE SET NULL
    );
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261217064642_InitialSchema') THEN
    CREATE TABLE deployment_targets (
        id uuid NOT NULL,
        campaign_id uuid NOT NULL,
        device_id uuid NOT NULL,
        wave character varying(32) NOT NULL,
        previous_version_id uuid,
        status character varying(32) NOT NULL DEFAULT 'Pending',
        last_error character varying(1024),
        attempt_count integer NOT NULL DEFAULT 0,
        notified_at timestamp with time zone,
        installed_at timestamp with time zone,
        healthy_at timestamp with time zone,
        failed_at timestamp with time zone,
        rolled_back_at timestamp with time zone,
        health_check_latency_ms integer,
        updated_at timestamp with time zone NOT NULL DEFAULT (now()),
        CONSTRAINT pk_deployment_targets PRIMARY KEY (id),
        CONSTRAINT fk_deployment_targets_deployment_campaigns_campaign_id FOREIGN KEY (campaign_id) REFERENCES deployment_campaigns (id) ON DELETE CASCADE,
        CONSTRAINT fk_deployment_targets_devices_device_id FOREIGN KEY (device_id) REFERENCES devices (id) ON DELETE CASCADE,
        CONSTRAINT fk_deployment_targets_model_versions_previous_version_id FOREIGN KEY (previous_version_id) REFERENCES model_versions (id) ON DELETE SET NULL
    );
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261217064642_InitialSchema') THEN
    CREATE TABLE device_certificates (
        id uuid NOT NULL,
        device_id uuid NOT NULL,
        serial_number character varying(64) NOT NULL,
        thumbprint_sha256 character varying(64) NOT NULL,
        subject character varying(256) NOT NULL,
        not_before timestamp with time zone NOT NULL,
        not_after timestamp with time zone NOT NULL,
        status character varying(32) NOT NULL DEFAULT 'Active',
        issued_at timestamp with time zone NOT NULL DEFAULT (now()),
        revoked_at timestamp with time zone,
        revocation_reason character varying(256),
        CONSTRAINT pk_device_certificates PRIMARY KEY (id),
        CONSTRAINT fk_device_certificates_devices_device_id FOREIGN KEY (device_id) REFERENCES devices (id) ON DELETE CASCADE
    );
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261217064642_InitialSchema') THEN
    CREATE TABLE device_enrollment_tokens (
        id uuid NOT NULL,
        token_hash character varying(64) NOT NULL,
        device_class_id uuid NOT NULL,
        device_group_id uuid,
        description character varying(256),
        expires_at timestamp with time zone NOT NULL,
        used_at timestamp with time zone,
        used_by_device_id uuid,
        revoked_at timestamp with time zone,
        created_by uuid NOT NULL,
        created_at timestamp with time zone NOT NULL DEFAULT (now()),
        CONSTRAINT pk_device_enrollment_tokens PRIMARY KEY (id),
        CONSTRAINT fk_device_enrollment_tokens_device_classes_device_class_id FOREIGN KEY (device_class_id) REFERENCES device_classes (id) ON DELETE RESTRICT,
        CONSTRAINT fk_device_enrollment_tokens_device_groups_device_group_id FOREIGN KEY (device_group_id) REFERENCES device_groups (id) ON DELETE SET NULL,
        CONSTRAINT fk_device_enrollment_tokens_devices_used_by_device_id FOREIGN KEY (used_by_device_id) REFERENCES devices (id) ON DELETE SET NULL,
        CONSTRAINT fk_device_enrollment_tokens_users_created_by FOREIGN KEY (created_by) REFERENCES users (id) ON DELETE RESTRICT
    );
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261217064642_InitialSchema') THEN
    CREATE TABLE device_group_mapping (
        device_id uuid NOT NULL,
        group_id uuid NOT NULL,
        added_at timestamp with time zone NOT NULL DEFAULT (now()),
        CONSTRAINT pk_device_group_mapping PRIMARY KEY (device_id, group_id),
        CONSTRAINT fk_device_group_mapping_device_groups_group_id FOREIGN KEY (group_id) REFERENCES device_groups (id) ON DELETE CASCADE,
        CONSTRAINT fk_device_group_mapping_devices_device_id FOREIGN KEY (device_id) REFERENCES devices (id) ON DELETE CASCADE
    );
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261217064642_InitialSchema') THEN
    CREATE TABLE device_telemetry (
        id bigint GENERATED ALWAYS AS IDENTITY,
        device_id uuid NOT NULL,
        collected_at timestamp with time zone NOT NULL,
        cpu_percent real NOT NULL,
        memory_used_mb integer NOT NULL,
        memory_total_mb integer NOT NULL,
        disk_used_mb integer NOT NULL,
        disk_total_mb integer NOT NULL,
        temperature_c real,
        uptime_seconds bigint NOT NULL,
        network_rx_bytes bigint NOT NULL,
        network_tx_bytes bigint NOT NULL,
        buffered_items integer NOT NULL,
        agent_version character varying(32),
        model_version_id uuid,
        received_at timestamp with time zone NOT NULL DEFAULT (now()),
        CONSTRAINT pk_device_telemetry PRIMARY KEY (id),
        CONSTRAINT fk_device_telemetry_devices_device_id FOREIGN KEY (device_id) REFERENCES devices (id) ON DELETE CASCADE,
        CONSTRAINT fk_device_telemetry_model_versions_model_version_id FOREIGN KEY (model_version_id) REFERENCES model_versions (id) ON DELETE SET NULL
    );
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261217064642_InitialSchema') THEN
    CREATE TABLE inference_telemetry (
        id bigint GENERATED ALWAYS AS IDENTITY,
        device_id uuid NOT NULL,
        model_version_id uuid NOT NULL,
        batch_id uuid NOT NULL,
        window_start timestamp with time zone NOT NULL,
        window_end timestamp with time zone NOT NULL,
        inference_count integer NOT NULL,
        success_count integer NOT NULL,
        failure_count integer NOT NULL,
        anomaly_count integer NOT NULL,
        latency_avg_ms real NOT NULL,
        latency_p50_ms real NOT NULL,
        latency_p95_ms real NOT NULL,
        latency_max_ms real NOT NULL,
        bytes_raw_input bigint NOT NULL,
        bytes_uploaded bigint NOT NULL,
        input_stats jsonb,
        error_samples jsonb,
        anomaly_samples jsonb,
        received_at timestamp with time zone NOT NULL DEFAULT (now()),
        CONSTRAINT pk_inference_telemetry PRIMARY KEY (id),
        CONSTRAINT fk_inference_telemetry_devices_device_id FOREIGN KEY (device_id) REFERENCES devices (id) ON DELETE CASCADE,
        CONSTRAINT fk_inference_telemetry_model_versions_model_version_id FOREIGN KEY (model_version_id) REFERENCES model_versions (id) ON DELETE CASCADE
    );
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261217064642_InitialSchema') THEN
    CREATE TABLE model_drift_metrics (
        id bigint GENERATED ALWAYS AS IDENTITY,
        model_version_id uuid NOT NULL,
        device_id uuid,
        feature_name character varying(64) NOT NULL,
        window_start timestamp with time zone NOT NULL,
        window_end timestamp with time zone NOT NULL,
        psi real NOT NULL,
        mean_shift_z real NOT NULL,
        baseline_mean real NOT NULL,
        observed_mean real NOT NULL,
        baseline_std real NOT NULL,
        observed_std real NOT NULL,
        sample_count integer NOT NULL,
        drift_level character varying(32) NOT NULL,
        computed_at timestamp with time zone NOT NULL DEFAULT (now()),
        CONSTRAINT pk_model_drift_metrics PRIMARY KEY (id),
        CONSTRAINT fk_model_drift_metrics_devices_device_id FOREIGN KEY (device_id) REFERENCES devices (id) ON DELETE CASCADE,
        CONSTRAINT fk_model_drift_metrics_model_versions_model_version_id FOREIGN KEY (model_version_id) REFERENCES model_versions (id) ON DELETE CASCADE
    );
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261217064642_InitialSchema') THEN
    CREATE TABLE model_signatures (
        id uuid NOT NULL,
        package_id uuid NOT NULL,
        algorithm character varying(32) NOT NULL,
        key_id character varying(128) NOT NULL,
        signature_base64 character varying(1024) NOT NULL,
        signed_by uuid NOT NULL,
        signed_at timestamp with time zone NOT NULL DEFAULT (now()),
        verification_status character varying(32) NOT NULL DEFAULT 'Pending',
        verified_by uuid,
        verified_at timestamp with time zone,
        verification_detail character varying(1024),
        CONSTRAINT pk_model_signatures PRIMARY KEY (id),
        CONSTRAINT fk_model_signatures_model_packages_package_id FOREIGN KEY (package_id) REFERENCES model_packages (id) ON DELETE CASCADE,
        CONSTRAINT fk_model_signatures_users_signed_by FOREIGN KEY (signed_by) REFERENCES users (id) ON DELETE RESTRICT,
        CONSTRAINT fk_model_signatures_users_verified_by FOREIGN KEY (verified_by) REFERENCES users (id) ON DELETE RESTRICT
    );
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261217064642_InitialSchema') THEN
    CREATE TABLE deployment_history (
        id bigint GENERATED ALWAYS AS IDENTITY,
        campaign_id uuid NOT NULL,
        target_id uuid,
        event_type character varying(64) NOT NULL,
        from_status character varying(32),
        to_status character varying(32),
        actor_type character varying(32) NOT NULL,
        actor_id uuid,
        details jsonb,
        occurred_at timestamp with time zone NOT NULL DEFAULT (now()),
        CONSTRAINT pk_deployment_history PRIMARY KEY (id),
        CONSTRAINT fk_deployment_history_deployment_campaigns_campaign_id FOREIGN KEY (campaign_id) REFERENCES deployment_campaigns (id) ON DELETE CASCADE,
        CONSTRAINT fk_deployment_history_deployment_targets_target_id FOREIGN KEY (target_id) REFERENCES deployment_targets (id) ON DELETE SET NULL
    );
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261217064642_InitialSchema') THEN
    CREATE INDEX brin_audit_logs_occurred_at ON audit_logs USING brin (occurred_at);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261217064642_InitialSchema') THEN
    CREATE INDEX ix_audit_logs_action ON audit_logs (action);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261217064642_InitialSchema') THEN
    CREATE INDEX ix_audit_logs_device_id ON audit_logs (device_id);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261217064642_InitialSchema') THEN
    CREATE INDEX ix_audit_logs_entity_type_entity_id ON audit_logs (entity_type, entity_id);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261217064642_InitialSchema') THEN
    CREATE INDEX ix_audit_logs_user_id_occurred_at ON audit_logs (user_id, occurred_at DESC);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261217064642_InitialSchema') THEN
    CREATE INDEX ix_deployment_campaign_groups_device_group_id ON deployment_campaign_groups (device_group_id);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261217064642_InitialSchema') THEN
    CREATE INDEX ix_deployment_campaigns_created_at ON deployment_campaigns (created_at DESC);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261217064642_InitialSchema') THEN
    CREATE INDEX ix_deployment_campaigns_created_by ON deployment_campaigns (created_by);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261217064642_InitialSchema') THEN
    CREATE INDEX ix_deployment_campaigns_model_version_id ON deployment_campaigns (model_version_id);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261217064642_InitialSchema') THEN
    CREATE INDEX ix_deployment_campaigns_scheduled_at ON deployment_campaigns (scheduled_at) WHERE status = 'Scheduled';
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261217064642_InitialSchema') THEN
    CREATE INDEX ix_deployment_campaigns_status ON deployment_campaigns (status);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261217064642_InitialSchema') THEN
    CREATE INDEX ix_deployment_history_campaign_id_occurred_at ON deployment_history (campaign_id, occurred_at);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261217064642_InitialSchema') THEN
    CREATE INDEX ix_deployment_history_target_id ON deployment_history (target_id);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261217064642_InitialSchema') THEN
    CREATE UNIQUE INDEX ix_deployment_targets_campaign_id_device_id ON deployment_targets (campaign_id, device_id);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261217064642_InitialSchema') THEN
    CREATE INDEX ix_deployment_targets_campaign_id_status ON deployment_targets (campaign_id, status);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261217064642_InitialSchema') THEN
    CREATE INDEX ix_deployment_targets_campaign_id_wave ON deployment_targets (campaign_id, wave);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261217064642_InitialSchema') THEN
    CREATE INDEX ix_deployment_targets_device_id ON deployment_targets (device_id);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261217064642_InitialSchema') THEN
    CREATE INDEX ix_deployment_targets_previous_version_id ON deployment_targets (previous_version_id);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261217064642_InitialSchema') THEN
    CREATE INDEX ix_device_certificates_device_id_status ON device_certificates (device_id, status);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261217064642_InitialSchema') THEN
    CREATE UNIQUE INDEX ix_device_certificates_serial_number ON device_certificates (serial_number);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261217064642_InitialSchema') THEN
    CREATE UNIQUE INDEX ix_device_certificates_thumbprint_sha256 ON device_certificates (thumbprint_sha256);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261217064642_InitialSchema') THEN
    CREATE UNIQUE INDEX ix_device_classes_code ON device_classes (code);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261217064642_InitialSchema') THEN
    CREATE INDEX ix_device_enrollment_tokens_created_by ON device_enrollment_tokens (created_by);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261217064642_InitialSchema') THEN
    CREATE INDEX ix_device_enrollment_tokens_device_class_id ON device_enrollment_tokens (device_class_id);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261217064642_InitialSchema') THEN
    CREATE INDEX ix_device_enrollment_tokens_device_group_id ON device_enrollment_tokens (device_group_id);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261217064642_InitialSchema') THEN
    CREATE INDEX ix_device_enrollment_tokens_expires_at ON device_enrollment_tokens (expires_at);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261217064642_InitialSchema') THEN
    CREATE UNIQUE INDEX ix_device_enrollment_tokens_token_hash ON device_enrollment_tokens (token_hash);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261217064642_InitialSchema') THEN
    CREATE INDEX ix_device_enrollment_tokens_used_by_device_id ON device_enrollment_tokens (used_by_device_id);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261217064642_InitialSchema') THEN
    CREATE INDEX ix_device_group_mapping_group_id ON device_group_mapping (group_id);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261217064642_InitialSchema') THEN
    CREATE UNIQUE INDEX ix_device_groups_name ON device_groups (name);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261217064642_InitialSchema') THEN
    CREATE INDEX ix_device_model_compatibility_device_class_id ON device_model_compatibility (device_class_id);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261217064642_InitialSchema') THEN
    CREATE INDEX brin_device_telemetry_collected_at ON device_telemetry USING brin (collected_at);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261217064642_InitialSchema') THEN
    CREATE INDEX ix_device_telemetry_device_id_collected_at ON device_telemetry (device_id, collected_at DESC);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261217064642_InitialSchema') THEN
    CREATE INDEX ix_device_telemetry_model_version_id ON device_telemetry (model_version_id);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261217064642_InitialSchema') THEN
    CREATE INDEX ix_devices_current_model_version_id ON devices (current_model_version_id);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261217064642_InitialSchema') THEN
    CREATE INDEX ix_devices_device_class_id ON devices (device_class_id);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261217064642_InitialSchema') THEN
    CREATE UNIQUE INDEX ix_devices_device_code ON devices (device_code);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261217064642_InitialSchema') THEN
    CREATE INDEX ix_devices_last_seen_at ON devices (last_seen_at);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261217064642_InitialSchema') THEN
    CREATE INDEX ix_devices_location ON devices (location);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261217064642_InitialSchema') THEN
    CREATE INDEX ix_devices_status ON devices (status);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261217064642_InitialSchema') THEN
    CREATE INDEX brin_inference_telemetry_window_start ON inference_telemetry USING brin (window_start);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261217064642_InitialSchema') THEN
    CREATE UNIQUE INDEX ix_inference_telemetry_device_id_batch_id ON inference_telemetry (device_id, batch_id);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261217064642_InitialSchema') THEN
    CREATE INDEX ix_inference_telemetry_device_id_window_start ON inference_telemetry (device_id, window_start DESC);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261217064642_InitialSchema') THEN
    CREATE INDEX ix_inference_telemetry_model_version_id_window_start ON inference_telemetry (model_version_id, window_start DESC);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261217064642_InitialSchema') THEN
    CREATE INDEX brin_model_drift_metrics_window_start ON model_drift_metrics USING brin (window_start);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261217064642_InitialSchema') THEN
    CREATE INDEX ix_model_drift_metrics_active_drift ON model_drift_metrics (drift_level) WHERE drift_level <> 'None';
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261217064642_InitialSchema') THEN
    CREATE INDEX ix_model_drift_metrics_device_id ON model_drift_metrics (device_id);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261217064642_InitialSchema') THEN
    CREATE INDEX ix_model_drift_metrics_model_version_id_feature_name_window_st ON model_drift_metrics (model_version_id, feature_name, window_start DESC);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261217064642_InitialSchema') THEN
    CREATE INDEX ix_model_packages_created_by ON model_packages (created_by);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261217064642_InitialSchema') THEN
    CREATE UNIQUE INDEX ux_model_packages_current_per_version ON model_packages (model_version_id) WHERE is_current;
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261217064642_InitialSchema') THEN
    CREATE INDEX ix_model_signatures_package_id_signed_at ON model_signatures (package_id, signed_at);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261217064642_InitialSchema') THEN
    CREATE INDEX ix_model_signatures_signed_by ON model_signatures (signed_by);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261217064642_InitialSchema') THEN
    CREATE INDEX ix_model_signatures_verified_by ON model_signatures (verified_by);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261217064642_InitialSchema') THEN
    CREATE INDEX ix_model_versions_checksum_sha256 ON model_versions (checksum_sha256);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261217064642_InitialSchema') THEN
    CREATE INDEX ix_model_versions_created_by ON model_versions (created_by);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261217064642_InitialSchema') THEN
    CREATE UNIQUE INDEX ix_model_versions_model_id_version ON model_versions (model_id, version);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261217064642_InitialSchema') THEN
    CREATE INDEX ix_model_versions_status ON model_versions (status);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261217064642_InitialSchema') THEN
    CREATE INDEX ix_models_created_by ON models (created_by);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261217064642_InitialSchema') THEN
    CREATE UNIQUE INDEX ix_models_name ON models (name);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261217064642_InitialSchema') THEN
    CREATE INDEX ix_models_status ON models (status);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261217064642_InitialSchema') THEN
    CREATE INDEX ix_notifications_entity_type_entity_id ON notifications (entity_type, entity_id);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261217064642_InitialSchema') THEN
    CREATE INDEX ix_notifications_user_id_is_read_created_at ON notifications (user_id, is_read, created_at DESC);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261217064642_InitialSchema') THEN
    CREATE UNIQUE INDEX ix_permissions_code ON permissions (code);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261217064642_InitialSchema') THEN
    CREATE UNIQUE INDEX ix_refresh_tokens_token_hash ON refresh_tokens (token_hash);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261217064642_InitialSchema') THEN
    CREATE INDEX ix_refresh_tokens_user_id_expires_at ON refresh_tokens (user_id, expires_at);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261217064642_InitialSchema') THEN
    CREATE INDEX ix_role_permissions_permission_id ON role_permissions (permission_id);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261217064642_InitialSchema') THEN
    CREATE UNIQUE INDEX ix_roles_name ON roles (name);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261217064642_InitialSchema') THEN
    CREATE INDEX ix_rollback_history_campaign_id ON rollback_history (campaign_id);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261217064642_InitialSchema') THEN
    CREATE INDEX ix_rollback_history_detected_at ON rollback_history (detected_at DESC);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261217064642_InitialSchema') THEN
    CREATE INDEX ix_rollback_history_from_version_id ON rollback_history (from_version_id);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261217064642_InitialSchema') THEN
    CREATE INDEX ix_rollback_history_initiated_by ON rollback_history (initiated_by);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261217064642_InitialSchema') THEN
    CREATE INDEX ix_rollback_history_to_version_id ON rollback_history (to_version_id);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261217064642_InitialSchema') THEN
    CREATE INDEX ix_system_configurations_updated_by ON system_configurations (updated_by);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261217064642_InitialSchema') THEN
    CREATE INDEX ix_user_roles_role_id ON user_roles (role_id);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261217064642_InitialSchema') THEN
    CREATE UNIQUE INDEX ix_users_email ON users (email);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261217064642_InitialSchema') THEN
    CREATE UNIQUE INDEX ix_users_username ON users (username);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261217064642_InitialSchema') THEN
    INSERT INTO __ef_migrations_history (migration_id, product_version)
    VALUES ('20261217064642_InitialSchema', '10.0.16');
    END IF;
END $EF$;
COMMIT;

