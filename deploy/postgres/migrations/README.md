# PostgreSQL migrations

The MVP-001 initialization script creates the `dictatia.schema_migrations` history
table when a new PostgreSQL volume is created. It is intentionally limited to the
foundation schema.

MVP-002 adds the EF Core migration assembly under
`src/backend/Dictatia.Api/Identity/Infrastructure/Migrations`. The single API
instance applies pending EF migrations at startup while holding a PostgreSQL
advisory lock. Production operators can later invoke the same migration assembly
independently before starting the API.
