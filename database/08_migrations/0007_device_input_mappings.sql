START TRANSACTION;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261218055330_DeviceInputMappings') THEN
    CREATE TABLE device_input_mappings (
        id uuid NOT NULL,
        device_id uuid NOT NULL,
        model_id uuid NOT NULL,
        model_input character varying(128) NOT NULL,
        fields jsonb NOT NULL DEFAULT ('[]'::jsonb),
        max_age_seconds integer NOT NULL,
        updated_by uuid NOT NULL,
        updated_at timestamp with time zone NOT NULL DEFAULT (now()),
        CONSTRAINT pk_device_input_mappings PRIMARY KEY (id),
        CONSTRAINT ck_device_input_mappings_max_age CHECK (max_age_seconds between 1 and 86400),
        CONSTRAINT fk_device_input_mappings_devices_device_id FOREIGN KEY (device_id) REFERENCES devices (id) ON DELETE CASCADE,
        CONSTRAINT fk_device_input_mappings_models_model_id FOREIGN KEY (model_id) REFERENCES models (id) ON DELETE CASCADE
    );
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261218055330_DeviceInputMappings') THEN
    CREATE UNIQUE INDEX ix_device_input_mappings_device_id_model_id_model_input ON device_input_mappings (device_id, model_id, model_input);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261218055330_DeviceInputMappings') THEN
    CREATE INDEX ix_device_input_mappings_model_id ON device_input_mappings (model_id);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261218055330_DeviceInputMappings') THEN
    INSERT INTO __ef_migrations_history (migration_id, product_version)
    VALUES ('20261218055330_DeviceInputMappings', '10.0.16');
    END IF;
END $EF$;
COMMIT;

