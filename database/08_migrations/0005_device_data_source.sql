START TRANSACTION;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261217160134_DeviceDataSource') THEN
    ALTER TABLE inference_telemetry ADD data_source character varying(32) NOT NULL DEFAULT 'Unknown';
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261217160134_DeviceDataSource') THEN
    ALTER TABLE devices ADD data_source character varying(32) NOT NULL DEFAULT 'Unknown';
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261217160134_DeviceDataSource') THEN
    ALTER TABLE devices ADD last_heartbeat_at timestamp with time zone;
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261217160134_DeviceDataSource') THEN
    ALTER TABLE devices ADD test_faults boolean NOT NULL DEFAULT FALSE;
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261217160134_DeviceDataSource') THEN
    CREATE OR REPLACE VIEW device_latest_telemetry AS
    SELECT d.id AS device_id, s.collected_at, s.cpu_percent, s.memory_used_mb, s.memory_total_mb, s.disk_used_mb, s.disk_total_mb, s.buffered_items
    FROM devices d
    CROSS JOIN LATERAL (SELECT t.* FROM device_telemetry t WHERE t.device_id = d.id ORDER BY t.collected_at DESC LIMIT 1) s;
    COMMENT ON VIEW device_latest_telemetry IS 'Newest resource sample of each device; devices without samples are missing.';
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261217160134_DeviceDataSource') THEN
    INSERT INTO __ef_migrations_history (migration_id, product_version)
    VALUES ('20261217160134_DeviceDataSource', '10.0.16');
    END IF;
END $EF$;
COMMIT;

