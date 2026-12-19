START TRANSACTION;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261219070045_AutomaticTraining') THEN
    ALTER TABLE model_versions ADD anomaly_threshold double precision;
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261219070045_AutomaticTraining') THEN
    CREATE TABLE training_datasets (
        id uuid NOT NULL,
        device_id uuid NOT NULL,
        schema_key character varying(32) NOT NULL,
        features text[] NOT NULL,
        sample_count bigint NOT NULL,
        first_reading_at timestamp with time zone,
        last_reading_at timestamp with time zone,
        device_sample_count bigint,
        created_at timestamp with time zone NOT NULL DEFAULT (now()),
        updated_at timestamp with time zone NOT NULL DEFAULT (now()),
        CONSTRAINT pk_training_datasets PRIMARY KEY (id),
        CONSTRAINT fk_training_datasets_devices_device_id FOREIGN KEY (device_id) REFERENCES devices (id) ON DELETE CASCADE
    );
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261219070045_AutomaticTraining') THEN
    CREATE TABLE training_runs (
        id uuid NOT NULL,
        scope character varying(32) NOT NULL,
        trained_on character varying(32) NOT NULL,
        device_id uuid,
        device_class_id uuid,
        device_category_id uuid,
        device_codes text[] NOT NULL,
        schema_key character varying(32) NOT NULL,
        features text[] NOT NULL,
        left_out text[] NOT NULL,
        samples integer NOT NULL,
        training_samples integer NOT NULL,
        holdout_samples integer NOT NULL,
        components integer,
        explained_variance double precision,
        threshold double precision,
        false_alarm_rate double precision,
        current_false_alarm_rate double precision,
        current_model_version character varying(64),
        status character varying(32) NOT NULL,
        reason character varying(1024) NOT NULL,
        metrics jsonb NOT NULL,
        model_object_key character varying(512),
        baseline_stats jsonb,
        model_id uuid,
        model_version_id uuid,
        campaign_id uuid,
        agent_run_id uuid,
        started_at timestamp with time zone NOT NULL,
        finished_at timestamp with time zone,
        created_at timestamp with time zone NOT NULL DEFAULT (now()),
        updated_at timestamp with time zone NOT NULL DEFAULT (now()),
        CONSTRAINT pk_training_runs PRIMARY KEY (id),
        CONSTRAINT fk_training_runs_deployment_campaigns_campaign_id FOREIGN KEY (campaign_id) REFERENCES deployment_campaigns (id) ON DELETE SET NULL,
        CONSTRAINT fk_training_runs_device_categories_device_category_id FOREIGN KEY (device_category_id) REFERENCES device_categories (id) ON DELETE SET NULL,
        CONSTRAINT fk_training_runs_device_classes_device_class_id FOREIGN KEY (device_class_id) REFERENCES device_classes (id) ON DELETE SET NULL,
        CONSTRAINT fk_training_runs_devices_device_id FOREIGN KEY (device_id) REFERENCES devices (id) ON DELETE CASCADE,
        CONSTRAINT fk_training_runs_model_versions_model_version_id FOREIGN KEY (model_version_id) REFERENCES model_versions (id) ON DELETE SET NULL,
        CONSTRAINT fk_training_runs_models_model_id FOREIGN KEY (model_id) REFERENCES models (id) ON DELETE SET NULL
    );
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261219070045_AutomaticTraining') THEN
    CREATE TABLE training_readings (
        id bigint GENERATED ALWAYS AS IDENTITY,
        dataset_id uuid NOT NULL,
        ts timestamp with time zone NOT NULL,
        values double precision[] NOT NULL,
        CONSTRAINT pk_training_readings PRIMARY KEY (id),
        CONSTRAINT fk_training_readings_training_datasets_dataset_id FOREIGN KEY (dataset_id) REFERENCES training_datasets (id) ON DELETE CASCADE
    );
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261219070045_AutomaticTraining') THEN
    CREATE UNIQUE INDEX ix_training_datasets_device_id_schema_key ON training_datasets (device_id, schema_key);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261219070045_AutomaticTraining') THEN
    CREATE INDEX ix_training_datasets_schema_key ON training_datasets (schema_key);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261219070045_AutomaticTraining') THEN
    CREATE INDEX brin_training_readings_ts ON training_readings USING brin (ts);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261219070045_AutomaticTraining') THEN
    CREATE UNIQUE INDEX ix_training_readings_dataset_id_ts ON training_readings (dataset_id, ts);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261219070045_AutomaticTraining') THEN
    CREATE INDEX ix_training_runs_campaign_id ON training_runs (campaign_id);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261219070045_AutomaticTraining') THEN
    CREATE INDEX ix_training_runs_device_category_id ON training_runs (device_category_id);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261219070045_AutomaticTraining') THEN
    CREATE INDEX ix_training_runs_device_class_id ON training_runs (device_class_id);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261219070045_AutomaticTraining') THEN
    CREATE UNIQUE INDEX ix_training_runs_device_id_agent_run_id ON training_runs (device_id, agent_run_id) WHERE agent_run_id IS NOT NULL;
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261219070045_AutomaticTraining') THEN
    CREATE INDEX ix_training_runs_device_id_created_at ON training_runs (device_id, created_at DESC);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261219070045_AutomaticTraining') THEN
    CREATE INDEX ix_training_runs_model_id ON training_runs (model_id);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261219070045_AutomaticTraining') THEN
    CREATE INDEX ix_training_runs_model_version_id ON training_runs (model_version_id);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261219070045_AutomaticTraining') THEN
    CREATE INDEX ix_training_runs_scope_schema_key_created_at ON training_runs (scope, schema_key, created_at DESC);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261219070045_AutomaticTraining') THEN
    CREATE INDEX ix_training_runs_status ON training_runs (status);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261219070045_AutomaticTraining') THEN
    INSERT INTO __ef_migrations_history (migration_id, product_version)
    VALUES ('20261219070045_AutomaticTraining', '10.0.16');
    END IF;
END $EF$;
COMMIT;

