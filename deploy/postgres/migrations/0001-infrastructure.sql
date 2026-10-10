CREATE SCHEMA IF NOT EXISTS dictatia;

CREATE TABLE IF NOT EXISTS dictatia.schema_migrations
(
    version text PRIMARY KEY,
    applied_at timestamptz NOT NULL DEFAULT now()
);

INSERT INTO dictatia.schema_migrations (version)
VALUES ('0001-infrastructure')
ON CONFLICT (version) DO NOTHING;
