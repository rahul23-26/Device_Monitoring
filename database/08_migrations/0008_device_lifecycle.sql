START TRANSACTION;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261218114314_DeviceLifecycle') THEN
    ALTER TABLE devices ADD decommissioned_at timestamp with time zone;
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261218114314_DeviceLifecycle') THEN
    ALTER TABLE devices ADD hostname character varying(253);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261218114314_DeviceLifecycle') THEN
    ALTER TABLE devices ADD project character varying(128);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261218114314_DeviceLifecycle') THEN
    ALTER TABLE device_enrollment_tokens ADD device_code character varying(64);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261218114314_DeviceLifecycle') THEN
    CREATE INDEX ix_devices_project ON devices (project);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261218114314_DeviceLifecycle') THEN
    INSERT INTO __ef_migrations_history (migration_id, product_version)
    VALUES ('20261218114314_DeviceLifecycle', '10.0.16');
    END IF;
END $EF$;
COMMIT;

