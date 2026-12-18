-- Defaults of the platform database: every time is stored and compared in UTC, and a statement that waits
-- for a lock gives up instead of blocking the API. Safe to repeat.
--
-- Run in the platform database as its owner or an administrator:
--   psql -h localhost -U postgres -d edgeai_dev -v ON_ERROR_STOP=1 -f database/01_database_setup/002_session_defaults.sql

DO $$
BEGIN
    EXECUTE format('ALTER DATABASE %I SET timezone TO ''UTC''', current_database());
    EXECUTE format('ALTER DATABASE %I SET lock_timeout TO ''30s''', current_database());
    EXECUTE format('ALTER DATABASE %I SET idle_in_transaction_session_timeout TO ''5min''', current_database());
END $$;

SELECT current_database() AS database, version() AS server;
