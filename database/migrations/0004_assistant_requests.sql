START TRANSACTION;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261217132846_AssistantRequests') THEN
    CREATE TABLE assistant_requests (
        id uuid NOT NULL,
        kind character varying(64) NOT NULL,
        entity_type character varying(64),
        entity_id uuid,
        language character varying(8) NOT NULL,
        model character varying(64) NOT NULL,
        answer jsonb NOT NULL,
        input_tokens bigint NOT NULL,
        output_tokens bigint NOT NULL,
        cost_usd numeric(12,6) NOT NULL,
        duration_ms integer NOT NULL,
        created_by uuid,
        created_at timestamp with time zone NOT NULL DEFAULT (now()),
        CONSTRAINT pk_assistant_requests PRIMARY KEY (id),
        CONSTRAINT fk_assistant_requests_users_created_by FOREIGN KEY (created_by) REFERENCES users (id) ON DELETE SET NULL
    );
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261217132846_AssistantRequests') THEN
    CREATE INDEX ix_assistant_requests_created_at ON assistant_requests (created_at);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261217132846_AssistantRequests') THEN
    CREATE INDEX ix_assistant_requests_created_by ON assistant_requests (created_by);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261217132846_AssistantRequests') THEN
    CREATE INDEX ix_assistant_requests_entity_type_entity_id ON assistant_requests (entity_type, entity_id);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261217132846_AssistantRequests') THEN
    INSERT INTO __ef_migrations_history (migration_id, product_version)
    VALUES ('20261217132846_AssistantRequests', '10.0.16');
    END IF;
END $EF$;
COMMIT;

