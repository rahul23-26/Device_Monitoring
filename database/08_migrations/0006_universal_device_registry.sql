START TRANSACTION;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261218052731_UniversalDeviceRegistry') THEN
    ALTER TABLE devices ADD connection_type character varying(48);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261218052731_UniversalDeviceRegistry') THEN
    ALTER TABLE devices ADD device_type_id uuid;
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261218052731_UniversalDeviceRegistry') THEN
    ALTER TABLE devices ADD firmware_version character varying(64);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261218052731_UniversalDeviceRegistry') THEN
    ALTER TABLE devices ADD integration_mode character varying(32) NOT NULL DEFAULT 'NativeEdgeAgent';
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261218052731_UniversalDeviceRegistry') THEN
    ALTER TABLE devices ADD manufacturer_id uuid;
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261218052731_UniversalDeviceRegistry') THEN
    ALTER TABLE devices ADD model_number character varying(128);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261218052731_UniversalDeviceRegistry') THEN
    ALTER TABLE devices ADD serial_number character varying(128);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261218052731_UniversalDeviceRegistry') THEN
    CREATE TABLE device_adapter_configurations (
        id uuid NOT NULL,
        device_id uuid NOT NULL,
        adapter_key character varying(48) NOT NULL,
        settings jsonb NOT NULL DEFAULT ('{}'::jsonb),
        poll_interval_seconds integer NOT NULL DEFAULT 10,
        enabled boolean NOT NULL DEFAULT FALSE,
        keep_original_payload boolean NOT NULL DEFAULT FALSE,
        updated_by uuid NOT NULL,
        created_at timestamp with time zone NOT NULL DEFAULT (now()),
        updated_at timestamp with time zone NOT NULL DEFAULT (now()),
        CONSTRAINT pk_device_adapter_configurations PRIMARY KEY (id),
        CONSTRAINT ck_device_adapter_configurations_poll CHECK (poll_interval_seconds between 1 and 86400),
        CONSTRAINT fk_device_adapter_configurations_devices_device_id FOREIGN KEY (device_id) REFERENCES devices (id) ON DELETE CASCADE
    );
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261218052731_UniversalDeviceRegistry') THEN
    CREATE TABLE device_capabilities (
        id uuid NOT NULL,
        device_id uuid NOT NULL,
        name character varying(64) NOT NULL,
        value character varying(1024) NOT NULL,
        source character varying(32) NOT NULL,
        recorded_at timestamp with time zone NOT NULL DEFAULT (now()),
        recorded_by uuid,
        CONSTRAINT pk_device_capabilities PRIMARY KEY (id),
        CONSTRAINT fk_device_capabilities_devices_device_id FOREIGN KEY (device_id) REFERENCES devices (id) ON DELETE CASCADE
    );
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261218052731_UniversalDeviceRegistry') THEN
    CREATE TABLE device_categories (
        id uuid NOT NULL,
        code character varying(32) NOT NULL,
        name character varying(128) NOT NULL,
        description character varying(512),
        sort_order integer NOT NULL,
        is_active boolean NOT NULL DEFAULT TRUE,
        CONSTRAINT pk_device_categories PRIMARY KEY (id)
    );
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261218052731_UniversalDeviceRegistry') THEN
    CREATE TABLE device_connections (
        id uuid NOT NULL,
        device_id uuid NOT NULL,
        adapter_key character varying(48) NOT NULL,
        gateway_device_id uuid,
        state character varying(32) NOT NULL,
        connected_since timestamp with time zone,
        last_reading_at timestamp with time zone,
        last_error_at timestamp with time zone,
        last_error_code character varying(96),
        reconnects bigint NOT NULL,
        read_errors bigint NOT NULL,
        timeouts bigint NOT NULL,
        sampling_gaps bigint NOT NULL,
        readings_published bigint NOT NULL,
        bad_readings bigint NOT NULL,
        diagnostics jsonb NOT NULL DEFAULT ('{}'::jsonb),
        updated_at timestamp with time zone NOT NULL DEFAULT (now()),
        CONSTRAINT pk_device_connections PRIMARY KEY (id),
        CONSTRAINT fk_device_connections_devices_device_id FOREIGN KEY (device_id) REFERENCES devices (id) ON DELETE CASCADE,
        CONSTRAINT fk_device_connections_devices_gateway_device_id FOREIGN KEY (gateway_device_id) REFERENCES devices (id) ON DELETE SET NULL
    );
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261218052731_UniversalDeviceRegistry') THEN
    CREATE TABLE device_health_history (
        id uuid NOT NULL,
        device_id uuid NOT NULL,
        recorded_at timestamp with time zone NOT NULL,
        health character varying(32) NOT NULL,
        metrics jsonb NOT NULL DEFAULT ('{}'::jsonb),
        detail character varying(512),
        CONSTRAINT pk_device_health_history PRIMARY KEY (id),
        CONSTRAINT fk_device_health_history_devices_device_id FOREIGN KEY (device_id) REFERENCES devices (id) ON DELETE CASCADE
    );
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261218052731_UniversalDeviceRegistry') THEN
    CREATE TABLE device_protocols (
        device_id uuid NOT NULL,
        protocol character varying(48) NOT NULL,
        source character varying(32) NOT NULL,
        recorded_at timestamp with time zone NOT NULL DEFAULT (now()),
        CONSTRAINT pk_device_protocols PRIMARY KEY (device_id, protocol),
        CONSTRAINT fk_device_protocols_devices_device_id FOREIGN KEY (device_id) REFERENCES devices (id) ON DELETE CASCADE
    );
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261218052731_UniversalDeviceRegistry') THEN
    CREATE TABLE device_relationships (
        id uuid NOT NULL,
        parent_device_id uuid NOT NULL,
        child_device_id uuid NOT NULL,
        type character varying(32) NOT NULL,
        notes character varying(256),
        created_at timestamp with time zone NOT NULL DEFAULT (now()),
        CONSTRAINT pk_device_relationships PRIMARY KEY (id),
        CONSTRAINT ck_device_relationships_not_itself CHECK (parent_device_id <> child_device_id),
        CONSTRAINT fk_device_relationships_devices_child_device_id FOREIGN KEY (child_device_id) REFERENCES devices (id) ON DELETE CASCADE,
        CONSTRAINT fk_device_relationships_devices_parent_device_id FOREIGN KEY (parent_device_id) REFERENCES devices (id) ON DELETE CASCADE
    );
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261218052731_UniversalDeviceRegistry') THEN
    CREATE TABLE gateway_sync_history (
        id uuid NOT NULL,
        gateway_device_id uuid NOT NULL,
        started_at timestamp with time zone NOT NULL,
        finished_at timestamp with time zone,
        items_sent bigint NOT NULL,
        items_pending bigint NOT NULL,
        status character varying(32) NOT NULL,
        detail character varying(512),
        CONSTRAINT pk_gateway_sync_history PRIMARY KEY (id),
        CONSTRAINT fk_gateway_sync_history_devices_gateway_device_id FOREIGN KEY (gateway_device_id) REFERENCES devices (id) ON DELETE CASCADE
    );
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261218052731_UniversalDeviceRegistry') THEN
    CREATE TABLE gateways (
        device_id uuid NOT NULL,
        connected_device_count integer,
        mqtt_status character varying(32),
        model_runtime_status character varying(64),
        buffered_items bigint,
        last_sync_at timestamp with time zone,
        updated_at timestamp with time zone NOT NULL DEFAULT (now()),
        CONSTRAINT pk_gateways PRIMARY KEY (device_id),
        CONSTRAINT fk_gateways_devices_device_id FOREIGN KEY (device_id) REFERENCES devices (id) ON DELETE CASCADE
    );
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261218052731_UniversalDeviceRegistry') THEN
    CREATE TABLE manufacturers (
        id uuid NOT NULL,
        name character varying(128) NOT NULL,
        website character varying(256),
        notes character varying(512),
        CONSTRAINT pk_manufacturers PRIMARY KEY (id)
    );
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261218052731_UniversalDeviceRegistry') THEN
    CREATE TABLE model_device_compatibility (
        id uuid NOT NULL,
        model_version_id uuid NOT NULL,
        device_id uuid NOT NULL,
        result character varying(32) NOT NULL,
        execution_path character varying(16) NOT NULL,
        execution_device_id uuid,
        checks jsonb NOT NULL,
        evaluated_at timestamp with time zone NOT NULL DEFAULT (now()),
        evaluated_by uuid,
        CONSTRAINT pk_model_device_compatibility PRIMARY KEY (id),
        CONSTRAINT fk_model_device_compatibility_devices_device_id FOREIGN KEY (device_id) REFERENCES devices (id) ON DELETE CASCADE,
        CONSTRAINT fk_model_device_compatibility_devices_execution_device_id FOREIGN KEY (execution_device_id) REFERENCES devices (id) ON DELETE SET NULL,
        CONSTRAINT fk_model_device_compatibility_model_versions_model_version_id FOREIGN KEY (model_version_id) REFERENCES model_versions (id) ON DELETE CASCADE
    );
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261218052731_UniversalDeviceRegistry') THEN
    CREATE TABLE model_inputs (
        id uuid NOT NULL,
        model_version_id uuid NOT NULL,
        ordinal integer NOT NULL,
        name character varying(256) NOT NULL,
        element_type character varying(32) NOT NULL,
        shape jsonb,
        kind character varying(32) NOT NULL,
        CONSTRAINT pk_model_inputs PRIMARY KEY (id),
        CONSTRAINT fk_model_inputs_model_versions_model_version_id FOREIGN KEY (model_version_id) REFERENCES model_versions (id) ON DELETE CASCADE
    );
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261218052731_UniversalDeviceRegistry') THEN
    CREATE TABLE model_metadata (
        model_version_id uuid NOT NULL,
        ir_version bigint NOT NULL,
        producer_name character varying(128),
        producer_version character varying(64),
        domain character varying(128),
        graph_name character varying(256),
        description character varying(2048),
        opsets jsonb NOT NULL,
        operators jsonb NOT NULL,
        node_count integer NOT NULL,
        initializer_count integer NOT NULL,
        initializer_elements bigint NOT NULL,
        external_files jsonb NOT NULL,
        properties jsonb NOT NULL,
        extracted_at timestamp with time zone NOT NULL DEFAULT (now()),
        CONSTRAINT pk_model_metadata PRIMARY KEY (model_version_id),
        CONSTRAINT fk_model_metadata_model_versions_model_version_id FOREIGN KEY (model_version_id) REFERENCES model_versions (id) ON DELETE CASCADE
    );
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261218052731_UniversalDeviceRegistry') THEN
    CREATE TABLE model_outputs (
        id uuid NOT NULL,
        model_version_id uuid NOT NULL,
        ordinal integer NOT NULL,
        name character varying(256) NOT NULL,
        element_type character varying(32) NOT NULL,
        shape jsonb,
        kind character varying(32) NOT NULL,
        CONSTRAINT pk_model_outputs PRIMARY KEY (id),
        CONSTRAINT fk_model_outputs_model_versions_model_version_id FOREIGN KEY (model_version_id) REFERENCES model_versions (id) ON DELETE CASCADE
    );
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261218052731_UniversalDeviceRegistry') THEN
    CREATE TABLE model_validation_results (
        id uuid NOT NULL,
        model_version_id uuid NOT NULL,
        check_name character varying(64) NOT NULL,
        outcome character varying(16) NOT NULL,
        detail character varying(1024) NOT NULL,
        validated_at timestamp with time zone NOT NULL DEFAULT (now()),
        CONSTRAINT pk_model_validation_results PRIMARY KEY (id),
        CONSTRAINT fk_model_validation_results_model_versions_model_version_id FOREIGN KEY (model_version_id) REFERENCES model_versions (id) ON DELETE CASCADE
    );
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261218052731_UniversalDeviceRegistry') THEN
    CREATE TABLE projects (
        id uuid NOT NULL,
        code character varying(32) NOT NULL,
        name character varying(128) NOT NULL,
        customer character varying(128),
        description character varying(512),
        organisation_id uuid,
        is_active boolean NOT NULL DEFAULT TRUE,
        health_policy jsonb NOT NULL DEFAULT ('{}'::jsonb),
        deployment_policy jsonb NOT NULL DEFAULT ('{}'::jsonb),
        created_at timestamp with time zone NOT NULL DEFAULT (now()),
        updated_at timestamp with time zone NOT NULL DEFAULT (now()),
        CONSTRAINT pk_projects PRIMARY KEY (id),
        CONSTRAINT fk_projects_organisations_organisation_id FOREIGN KEY (organisation_id) REFERENCES organisations (id) ON DELETE RESTRICT
    );
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261218052731_UniversalDeviceRegistry') THEN
    CREATE TABLE device_types (
        id uuid NOT NULL,
        category_id uuid NOT NULL,
        code character varying(48) NOT NULL,
        name character varying(128) NOT NULL,
        default_integration_mode character varying(32) NOT NULL,
        description character varying(512),
        is_active boolean NOT NULL DEFAULT TRUE,
        CONSTRAINT pk_device_types PRIMARY KEY (id),
        CONSTRAINT fk_device_types_device_categories_category_id FOREIGN KEY (category_id) REFERENCES device_categories (id) ON DELETE RESTRICT
    );
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261218052731_UniversalDeviceRegistry') THEN
    CREATE TABLE adapter_errors (
        id uuid NOT NULL,
        adapter_key character varying(48) NOT NULL,
        project_id uuid,
        device_id uuid,
        gateway_id uuid,
        model_id uuid,
        deployment_id uuid,
        component character varying(96) NOT NULL,
        category character varying(32) NOT NULL,
        severity character varying(16) NOT NULL,
        error_code character varying(128) NOT NULL,
        original_error character varying(4000) NOT NULL,
        message character varying(512) NOT NULL,
        occurred_at timestamp with time zone NOT NULL,
        correlation_id character varying(64) NOT NULL,
        resolution character varying(16) NOT NULL DEFAULT 'Open',
        resolved_by uuid,
        resolved_at timestamp with time zone,
        occurrences bigint NOT NULL DEFAULT 1,
        last_occurred_at timestamp with time zone NOT NULL,
        CONSTRAINT pk_adapter_errors PRIMARY KEY (id),
        CONSTRAINT fk_adapter_errors_deployment_campaigns_deployment_id FOREIGN KEY (deployment_id) REFERENCES deployment_campaigns (id) ON DELETE SET NULL,
        CONSTRAINT fk_adapter_errors_devices_device_id FOREIGN KEY (device_id) REFERENCES devices (id) ON DELETE CASCADE,
        CONSTRAINT fk_adapter_errors_devices_gateway_id FOREIGN KEY (gateway_id) REFERENCES devices (id) ON DELETE SET NULL,
        CONSTRAINT fk_adapter_errors_models_model_id FOREIGN KEY (model_id) REFERENCES models (id) ON DELETE SET NULL,
        CONSTRAINT fk_adapter_errors_projects_project_id FOREIGN KEY (project_id) REFERENCES projects (id) ON DELETE SET NULL
    );
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261218052731_UniversalDeviceRegistry') THEN
    CREATE TABLE device_errors (
        id uuid NOT NULL,
        project_id uuid,
        device_id uuid,
        gateway_id uuid,
        model_id uuid,
        deployment_id uuid,
        component character varying(96) NOT NULL,
        category character varying(32) NOT NULL,
        severity character varying(16) NOT NULL,
        error_code character varying(128) NOT NULL,
        original_error character varying(4000) NOT NULL,
        message character varying(512) NOT NULL,
        occurred_at timestamp with time zone NOT NULL,
        correlation_id character varying(64) NOT NULL,
        resolution character varying(16) NOT NULL DEFAULT 'Open',
        resolved_by uuid,
        resolved_at timestamp with time zone,
        occurrences bigint NOT NULL DEFAULT 1,
        last_occurred_at timestamp with time zone NOT NULL,
        CONSTRAINT pk_device_errors PRIMARY KEY (id),
        CONSTRAINT fk_device_errors_deployment_campaigns_deployment_id FOREIGN KEY (deployment_id) REFERENCES deployment_campaigns (id) ON DELETE SET NULL,
        CONSTRAINT fk_device_errors_devices_device_id FOREIGN KEY (device_id) REFERENCES devices (id) ON DELETE CASCADE,
        CONSTRAINT fk_device_errors_devices_gateway_id FOREIGN KEY (gateway_id) REFERENCES devices (id) ON DELETE SET NULL,
        CONSTRAINT fk_device_errors_models_model_id FOREIGN KEY (model_id) REFERENCES models (id) ON DELETE SET NULL,
        CONSTRAINT fk_device_errors_projects_project_id FOREIGN KEY (project_id) REFERENCES projects (id) ON DELETE SET NULL
    );
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261218052731_UniversalDeviceRegistry') THEN
    CREATE TABLE device_readings (
        event_id uuid NOT NULL,
        project_id uuid,
        source_device_id uuid NOT NULL,
        gateway_id uuid,
        device_category character varying(128),
        device_type character varying(128),
        protocol character varying(48) NOT NULL,
        timestamp timestamp with time zone NOT NULL,
        metric_name character varying(128) NOT NULL,
        number_value double precision,
        boolean_value boolean,
        text_value character varying(2048),
        unit character varying(32),
        data_type character varying(16) NOT NULL,
        quality character varying(16) NOT NULL,
        quality_detail character varying(512),
        original_payload_reference character varying(512),
        schema_version integer NOT NULL DEFAULT 1,
        received_at timestamp with time zone NOT NULL DEFAULT (now()),
        CONSTRAINT pk_device_readings PRIMARY KEY (event_id),
        CONSTRAINT ck_device_readings_gateway_is_not_source CHECK (gateway_id is distinct from source_device_id),
        CONSTRAINT fk_device_readings_devices_gateway_id FOREIGN KEY (gateway_id) REFERENCES devices (id) ON DELETE SET NULL,
        CONSTRAINT fk_device_readings_devices_source_device_id FOREIGN KEY (source_device_id) REFERENCES devices (id) ON DELETE CASCADE,
        CONSTRAINT fk_device_readings_projects_project_id FOREIGN KEY (project_id) REFERENCES projects (id) ON DELETE SET NULL
    );
    COMMENT ON TABLE device_readings IS 'Canonical telemetry envelope: one row per metric value, whatever the device and protocol.';
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261218052731_UniversalDeviceRegistry') THEN
    CREATE TABLE project_devices (
        project_id uuid NOT NULL,
        device_id uuid NOT NULL,
        site character varying(128),
        location character varying(256),
        added_at timestamp with time zone NOT NULL DEFAULT (now()),
        CONSTRAINT pk_project_devices PRIMARY KEY (project_id, device_id),
        CONSTRAINT fk_project_devices_devices_device_id FOREIGN KEY (device_id) REFERENCES devices (id) ON DELETE CASCADE,
        CONSTRAINT fk_project_devices_projects_project_id FOREIGN KEY (project_id) REFERENCES projects (id) ON DELETE CASCADE
    );
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261218052731_UniversalDeviceRegistry') THEN
    CREATE INDEX ix_devices_device_type_id ON devices (device_type_id);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261218052731_UniversalDeviceRegistry') THEN
    CREATE INDEX ix_devices_integration_mode ON devices (integration_mode);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261218052731_UniversalDeviceRegistry') THEN
    CREATE INDEX ix_devices_manufacturer_id ON devices (manufacturer_id);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261218052731_UniversalDeviceRegistry') THEN
    CREATE INDEX ix_adapter_errors_deployment_id ON adapter_errors (deployment_id);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261218052731_UniversalDeviceRegistry') THEN
    CREATE INDEX ix_adapter_errors_device_id_occurred_at ON adapter_errors (device_id, occurred_at);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261218052731_UniversalDeviceRegistry') THEN
    CREATE INDEX ix_adapter_errors_gateway_id ON adapter_errors (gateway_id);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261218052731_UniversalDeviceRegistry') THEN
    CREATE INDEX ix_adapter_errors_model_id ON adapter_errors (model_id);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261218052731_UniversalDeviceRegistry') THEN
    CREATE INDEX ix_adapter_errors_project_id ON adapter_errors (project_id);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261218052731_UniversalDeviceRegistry') THEN
    CREATE INDEX ix_adapter_errors_resolution ON adapter_errors (resolution);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261218052731_UniversalDeviceRegistry') THEN
    CREATE INDEX ix_adapter_errors_severity_occurred_at ON adapter_errors (severity, occurred_at);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261218052731_UniversalDeviceRegistry') THEN
    CREATE UNIQUE INDEX ix_device_adapter_configurations_device_id ON device_adapter_configurations (device_id);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261218052731_UniversalDeviceRegistry') THEN
    CREATE UNIQUE INDEX ix_device_capabilities_device_id_name ON device_capabilities (device_id, name);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261218052731_UniversalDeviceRegistry') THEN
    CREATE UNIQUE INDEX ix_device_categories_code ON device_categories (code);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261218052731_UniversalDeviceRegistry') THEN
    CREATE UNIQUE INDEX ix_device_connections_device_id ON device_connections (device_id);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261218052731_UniversalDeviceRegistry') THEN
    CREATE INDEX ix_device_connections_gateway_device_id ON device_connections (gateway_device_id);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261218052731_UniversalDeviceRegistry') THEN
    CREATE INDEX ix_device_errors_deployment_id ON device_errors (deployment_id);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261218052731_UniversalDeviceRegistry') THEN
    CREATE INDEX ix_device_errors_device_id_occurred_at ON device_errors (device_id, occurred_at);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261218052731_UniversalDeviceRegistry') THEN
    CREATE INDEX ix_device_errors_gateway_id ON device_errors (gateway_id);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261218052731_UniversalDeviceRegistry') THEN
    CREATE INDEX ix_device_errors_model_id ON device_errors (model_id);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261218052731_UniversalDeviceRegistry') THEN
    CREATE INDEX ix_device_errors_project_id ON device_errors (project_id);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261218052731_UniversalDeviceRegistry') THEN
    CREATE INDEX ix_device_errors_resolution ON device_errors (resolution);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261218052731_UniversalDeviceRegistry') THEN
    CREATE INDEX ix_device_errors_severity_occurred_at ON device_errors (severity, occurred_at);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261218052731_UniversalDeviceRegistry') THEN
    CREATE INDEX ix_device_health_history_device_id_recorded_at ON device_health_history (device_id, recorded_at);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261218052731_UniversalDeviceRegistry') THEN
    CREATE INDEX ix_device_readings_gateway_id ON device_readings (gateway_id);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261218052731_UniversalDeviceRegistry') THEN
    CREATE INDEX ix_device_readings_project_id ON device_readings (project_id);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261218052731_UniversalDeviceRegistry') THEN
    CREATE INDEX ix_device_readings_source_device_id_metric_name_timestamp ON device_readings (source_device_id, metric_name, timestamp);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261218052731_UniversalDeviceRegistry') THEN
    CREATE INDEX ix_device_readings_timestamp ON device_readings (timestamp);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261218052731_UniversalDeviceRegistry') THEN
    CREATE UNIQUE INDEX ix_device_relationships_child_device_id_parent_device_id_type ON device_relationships (child_device_id, parent_device_id, type);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261218052731_UniversalDeviceRegistry') THEN
    CREATE INDEX ix_device_relationships_parent_device_id ON device_relationships (parent_device_id);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261218052731_UniversalDeviceRegistry') THEN
    CREATE UNIQUE INDEX ux_device_relationships_one_gateway ON device_relationships (child_device_id) WHERE type = 'Gateway';
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261218052731_UniversalDeviceRegistry') THEN
    CREATE INDEX ix_device_types_category_id ON device_types (category_id);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261218052731_UniversalDeviceRegistry') THEN
    CREATE UNIQUE INDEX ix_device_types_code ON device_types (code);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261218052731_UniversalDeviceRegistry') THEN
    CREATE INDEX ix_gateway_sync_history_gateway_device_id_started_at ON gateway_sync_history (gateway_device_id, started_at);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261218052731_UniversalDeviceRegistry') THEN
    CREATE UNIQUE INDEX ix_manufacturers_name ON manufacturers (name);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261218052731_UniversalDeviceRegistry') THEN
    CREATE INDEX ix_model_device_compatibility_device_id ON model_device_compatibility (device_id);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261218052731_UniversalDeviceRegistry') THEN
    CREATE INDEX ix_model_device_compatibility_execution_device_id ON model_device_compatibility (execution_device_id);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261218052731_UniversalDeviceRegistry') THEN
    CREATE UNIQUE INDEX ix_model_device_compatibility_model_version_id_device_id ON model_device_compatibility (model_version_id, device_id);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261218052731_UniversalDeviceRegistry') THEN
    CREATE UNIQUE INDEX ix_model_inputs_model_version_id_ordinal ON model_inputs (model_version_id, ordinal);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261218052731_UniversalDeviceRegistry') THEN
    CREATE UNIQUE INDEX ix_model_outputs_model_version_id_ordinal ON model_outputs (model_version_id, ordinal);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261218052731_UniversalDeviceRegistry') THEN
    CREATE INDEX ix_model_validation_results_model_version_id ON model_validation_results (model_version_id);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261218052731_UniversalDeviceRegistry') THEN
    CREATE INDEX ix_project_devices_device_id ON project_devices (device_id);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261218052731_UniversalDeviceRegistry') THEN
    CREATE UNIQUE INDEX ix_projects_code ON projects (code);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261218052731_UniversalDeviceRegistry') THEN
    CREATE INDEX ix_projects_organisation_id ON projects (organisation_id);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261218052731_UniversalDeviceRegistry') THEN
    ALTER TABLE devices ADD CONSTRAINT fk_devices_device_types_device_type_id FOREIGN KEY (device_type_id) REFERENCES device_types (id) ON DELETE RESTRICT;
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261218052731_UniversalDeviceRegistry') THEN
    ALTER TABLE devices ADD CONSTRAINT fk_devices_manufacturers_manufacturer_id FOREIGN KEY (manufacturer_id) REFERENCES manufacturers (id) ON DELETE RESTRICT;
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261218052731_UniversalDeviceRegistry') THEN
    INSERT INTO __ef_migrations_history (migration_id, product_version)
    VALUES ('20261218052731_UniversalDeviceRegistry', '10.0.16');
    END IF;
END $EF$;
COMMIT;

