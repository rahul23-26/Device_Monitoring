START TRANSACTION;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261217090910_TelemetryIngestion') THEN
    DROP INDEX ix_device_telemetry_device_id_collected_at;
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261217090910_TelemetryIngestion') THEN
    CREATE INDEX brin_inference_telemetry_received_at ON inference_telemetry USING brin (received_at);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261217090910_TelemetryIngestion') THEN
    CREATE INDEX brin_device_telemetry_received_at ON device_telemetry USING brin (received_at);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261217090910_TelemetryIngestion') THEN
    CREATE UNIQUE INDEX ix_device_telemetry_device_id_collected_at ON device_telemetry (device_id, collected_at DESC);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261217090910_TelemetryIngestion') THEN
    INSERT INTO __ef_migrations_history (migration_id, product_version)
    VALUES ('20261217090910_TelemetryIngestion', '10.0.16');
    END IF;
END $EF$;
COMMIT;

