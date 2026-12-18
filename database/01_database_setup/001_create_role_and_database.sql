-- Creates the login role and the empty database of the platform. Safe to repeat: existing objects are left alone.
-- Nothing is dropped and no password is written here; set it afterwards, typed at the prompt:
--   psql -h localhost -U postgres -d postgres -c "\password edgeai_app"
--
-- Run as a PostgreSQL administrator with psql (the file uses \gexec, which other tools do not understand):
--   psql -h localhost -U postgres -d postgres -v ON_ERROR_STOP=1 -f database/01_database_setup/001_create_role_and_database.sql
-- Other names: add  -v app_role=my_role -v app_db=my_database
-- Use a database of its own for this platform. Do not point it at the database of another product.

\if :{?app_role}
\else
\set app_role edgeai_app
\endif
\if :{?app_db}
\else
\set app_db edgeai_dev
\endif

SELECT format('CREATE ROLE %I LOGIN', :'app_role')
WHERE NOT EXISTS (SELECT FROM pg_roles WHERE rolname = :'app_role') \gexec

SELECT format('CREATE DATABASE %I OWNER %I ENCODING ''UTF8''', :'app_db', :'app_role')
WHERE NOT EXISTS (SELECT FROM pg_database WHERE datname = :'app_db') \gexec

-- Only the owner and administrators may connect; devices never do, they talk to the API.
SELECT format('REVOKE CONNECT ON DATABASE %I FROM PUBLIC', :'app_db') \gexec
SELECT format('GRANT CONNECT ON DATABASE %I TO %I', :'app_db', :'app_role') \gexec

SELECT datname AS database, pg_get_userbyid(datdba) AS owner, pg_encoding_to_char(encoding) AS encoding
FROM pg_database WHERE datname = :'app_db';
