START TRANSACTION;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261217104156_CommonModules') THEN
    ALTER TABLE users ADD organisation_id uuid;
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261217104156_CommonModules') THEN
    ALTER TABLE notifications ADD organisation_id uuid;
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261217104156_CommonModules') THEN
    ALTER TABLE devices ADD organisation_id uuid;
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261217104156_CommonModules') THEN
    ALTER TABLE device_groups ADD organisation_id uuid;
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261217104156_CommonModules') THEN
    ALTER TABLE device_enrollment_tokens ADD organisation_id uuid;
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261217104156_CommonModules') THEN
    ALTER TABLE deployment_campaigns ADD organisation_id uuid;
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261217104156_CommonModules') THEN
    CREATE TABLE anomaly_reviews (
        id uuid NOT NULL,
        device_id uuid NOT NULL,
        model_version_id uuid NOT NULL,
        window_start timestamp with time zone NOT NULL,
        window_end timestamp with time zone NOT NULL,
        inference_count integer NOT NULL,
        anomaly_count integer NOT NULL,
        max_score double precision,
        status character varying(32) NOT NULL,
        note character varying(1024),
        reviewed_by uuid,
        reviewed_at timestamp with time zone,
        created_at timestamp with time zone NOT NULL DEFAULT (now()),
        CONSTRAINT pk_anomaly_reviews PRIMARY KEY (id),
        CONSTRAINT fk_anomaly_reviews_devices_device_id FOREIGN KEY (device_id) REFERENCES devices (id) ON DELETE CASCADE,
        CONSTRAINT fk_anomaly_reviews_model_versions_model_version_id FOREIGN KEY (model_version_id) REFERENCES model_versions (id) ON DELETE CASCADE,
        CONSTRAINT fk_anomaly_reviews_users_reviewed_by FOREIGN KEY (reviewed_by) REFERENCES users (id) ON DELETE SET NULL
    );
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261217104156_CommonModules') THEN
    CREATE TABLE documents (
        id uuid NOT NULL,
        entity_type character varying(64) NOT NULL,
        entity_id uuid NOT NULL,
        file_name character varying(255) NOT NULL,
        content_type character varying(128) NOT NULL,
        size_bytes bigint NOT NULL,
        checksum_sha256 character varying(64) NOT NULL,
        object_key character varying(512) NOT NULL,
        description character varying(512),
        uploaded_by uuid NOT NULL,
        uploaded_at timestamp with time zone NOT NULL DEFAULT (now()),
        CONSTRAINT pk_documents PRIMARY KEY (id),
        CONSTRAINT fk_documents_users_uploaded_by FOREIGN KEY (uploaded_by) REFERENCES users (id) ON DELETE RESTRICT
    );
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261217104156_CommonModules') THEN
    CREATE TABLE model_evaluations (
        id uuid NOT NULL,
        model_version_id uuid NOT NULL,
        dataset character varying(128) NOT NULL,
        sample_count integer NOT NULL,
        passed boolean NOT NULL,
        metrics jsonb NOT NULL,
        checks jsonb NOT NULL,
        created_by uuid,
        created_at timestamp with time zone NOT NULL DEFAULT (now()),
        CONSTRAINT pk_model_evaluations PRIMARY KEY (id),
        CONSTRAINT fk_model_evaluations_model_versions_model_version_id FOREIGN KEY (model_version_id) REFERENCES model_versions (id) ON DELETE CASCADE,
        CONSTRAINT fk_model_evaluations_users_created_by FOREIGN KEY (created_by) REFERENCES users (id) ON DELETE SET NULL
    );
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261217104156_CommonModules') THEN
    CREATE TABLE organisations (
        id uuid NOT NULL,
        code character varying(32) NOT NULL,
        name character varying(128) NOT NULL,
        is_active boolean NOT NULL,
        created_at timestamp with time zone NOT NULL DEFAULT (now()),
        updated_at timestamp with time zone NOT NULL DEFAULT (now()),
        CONSTRAINT pk_organisations PRIMARY KEY (id)
    );
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261217104156_CommonModules') THEN
    CREATE TABLE webhook_connectors (
        id uuid NOT NULL,
        name character varying(128) NOT NULL,
        url character varying(1024) NOT NULL,
        events text[] NOT NULL,
        is_enabled boolean NOT NULL,
        created_by uuid NOT NULL,
        created_at timestamp with time zone NOT NULL DEFAULT (now()),
        updated_at timestamp with time zone NOT NULL DEFAULT (now()),
        CONSTRAINT pk_webhook_connectors PRIMARY KEY (id),
        CONSTRAINT fk_webhook_connectors_users_created_by FOREIGN KEY (created_by) REFERENCES users (id) ON DELETE RESTRICT
    );
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261217104156_CommonModules') THEN
    CREATE TABLE approval_requests (
        id uuid NOT NULL,
        action character varying(64) NOT NULL,
        entity_type character varying(64) NOT NULL,
        entity_id uuid NOT NULL,
        summary character varying(2048) NOT NULL,
        status character varying(32) NOT NULL,
        requested_by uuid NOT NULL,
        requested_at timestamp with time zone NOT NULL DEFAULT (now()),
        request_comment character varying(1024),
        decided_by uuid,
        decided_at timestamp with time zone,
        decision_comment character varying(1024),
        organisation_id uuid,
        CONSTRAINT pk_approval_requests PRIMARY KEY (id),
        CONSTRAINT ck_approval_requests_two_people CHECK (decided_by IS NULL OR status = 'Withdrawn' OR decided_by <> requested_by),
        CONSTRAINT fk_approval_requests_organisations_organisation_id FOREIGN KEY (organisation_id) REFERENCES organisations (id) ON DELETE RESTRICT,
        CONSTRAINT fk_approval_requests_users_decided_by FOREIGN KEY (decided_by) REFERENCES users (id) ON DELETE RESTRICT,
        CONSTRAINT fk_approval_requests_users_requested_by FOREIGN KEY (requested_by) REFERENCES users (id) ON DELETE RESTRICT
    );
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261217104156_CommonModules') THEN
    CREATE TABLE webhook_deliveries (
        id uuid NOT NULL,
        connector_id uuid NOT NULL,
        event_type character varying(64) NOT NULL,
        payload jsonb NOT NULL,
        status character varying(32) NOT NULL,
        attempts integer NOT NULL,
        response_code integer,
        last_error character varying(512),
        next_attempt_at timestamp with time zone NOT NULL,
        created_at timestamp with time zone NOT NULL DEFAULT (now()),
        delivered_at timestamp with time zone,
        CONSTRAINT pk_webhook_deliveries PRIMARY KEY (id),
        CONSTRAINT fk_webhook_deliveries_webhook_connectors_connector_id FOREIGN KEY (connector_id) REFERENCES webhook_connectors (id) ON DELETE CASCADE
    );
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261217104156_CommonModules') THEN
    CREATE INDEX ix_users_organisation_id ON users (organisation_id);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261217104156_CommonModules') THEN
    CREATE INDEX ix_notifications_organisation_id ON notifications (organisation_id);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261217104156_CommonModules') THEN
    CREATE INDEX ix_devices_organisation_id ON devices (organisation_id);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261217104156_CommonModules') THEN
    CREATE INDEX ix_device_groups_organisation_id ON device_groups (organisation_id);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261217104156_CommonModules') THEN
    CREATE INDEX ix_device_enrollment_tokens_organisation_id ON device_enrollment_tokens (organisation_id);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261217104156_CommonModules') THEN
    CREATE INDEX ix_deployment_campaigns_organisation_id ON deployment_campaigns (organisation_id);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261217104156_CommonModules') THEN
    CREATE UNIQUE INDEX ix_anomaly_reviews_device_id_window_start ON anomaly_reviews (device_id, window_start);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261217104156_CommonModules') THEN
    CREATE INDEX ix_anomaly_reviews_model_version_id ON anomaly_reviews (model_version_id);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261217104156_CommonModules') THEN
    CREATE INDEX ix_anomaly_reviews_reviewed_by ON anomaly_reviews (reviewed_by);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261217104156_CommonModules') THEN
    CREATE INDEX ix_anomaly_reviews_status_window_start ON anomaly_reviews (status, window_start DESC);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261217104156_CommonModules') THEN
    CREATE INDEX ix_approval_requests_decided_by ON approval_requests (decided_by);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261217104156_CommonModules') THEN
    CREATE INDEX ix_approval_requests_organisation_id ON approval_requests (organisation_id);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261217104156_CommonModules') THEN
    CREATE INDEX ix_approval_requests_requested_by ON approval_requests (requested_by);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261217104156_CommonModules') THEN
    CREATE INDEX ix_approval_requests_status_requested_at ON approval_requests (status, requested_at DESC);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261217104156_CommonModules') THEN
    CREATE UNIQUE INDEX ux_approval_requests_open ON approval_requests (entity_type, entity_id) WHERE status IN ('Pending', 'Approved');
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261217104156_CommonModules') THEN
    CREATE INDEX ix_documents_entity_type_entity_id ON documents (entity_type, entity_id);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261217104156_CommonModules') THEN
    CREATE INDEX ix_documents_uploaded_by ON documents (uploaded_by);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261217104156_CommonModules') THEN
    CREATE INDEX ix_model_evaluations_created_by ON model_evaluations (created_by);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261217104156_CommonModules') THEN
    CREATE INDEX ix_model_evaluations_model_version_id_created_at ON model_evaluations (model_version_id, created_at DESC);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261217104156_CommonModules') THEN
    CREATE UNIQUE INDEX ix_organisations_code ON organisations (code);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261217104156_CommonModules') THEN
    CREATE INDEX ix_webhook_connectors_created_by ON webhook_connectors (created_by);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261217104156_CommonModules') THEN
    CREATE UNIQUE INDEX ix_webhook_connectors_name ON webhook_connectors (name);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261217104156_CommonModules') THEN
    CREATE INDEX ix_webhook_deliveries_connector_id_created_at ON webhook_deliveries (connector_id, created_at DESC);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261217104156_CommonModules') THEN
    CREATE INDEX ix_webhook_deliveries_due ON webhook_deliveries (next_attempt_at) WHERE status = 'Pending';
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261217104156_CommonModules') THEN
    ALTER TABLE deployment_campaigns ADD CONSTRAINT fk_deployment_campaigns_organisations_organisation_id FOREIGN KEY (organisation_id) REFERENCES organisations (id) ON DELETE RESTRICT;
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261217104156_CommonModules') THEN
    ALTER TABLE device_enrollment_tokens ADD CONSTRAINT fk_device_enrollment_tokens_organisations_organisation_id FOREIGN KEY (organisation_id) REFERENCES organisations (id) ON DELETE RESTRICT;
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261217104156_CommonModules') THEN
    ALTER TABLE device_groups ADD CONSTRAINT fk_device_groups_organisations_organisation_id FOREIGN KEY (organisation_id) REFERENCES organisations (id) ON DELETE RESTRICT;
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261217104156_CommonModules') THEN
    ALTER TABLE devices ADD CONSTRAINT fk_devices_organisations_organisation_id FOREIGN KEY (organisation_id) REFERENCES organisations (id) ON DELETE RESTRICT;
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261217104156_CommonModules') THEN
    ALTER TABLE notifications ADD CONSTRAINT fk_notifications_organisations_organisation_id FOREIGN KEY (organisation_id) REFERENCES organisations (id) ON DELETE CASCADE;
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261217104156_CommonModules') THEN
    ALTER TABLE users ADD CONSTRAINT fk_users_organisations_organisation_id FOREIGN KEY (organisation_id) REFERENCES organisations (id) ON DELETE RESTRICT;
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261217104156_CommonModules') THEN
    INSERT INTO __ef_migrations_history (migration_id, product_version)
    VALUES ('20261217104156_CommonModules', '10.0.16');
    END IF;
END $EF$;
COMMIT;

