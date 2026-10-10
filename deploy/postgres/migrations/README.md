# PostgreSQL migrations

MVP-001 uses the PostgreSQL image's ordered initialization scripts as the smallest
working migration mechanism. Scripts are mounted read-only into
`/docker-entrypoint-initdb.d` and run only when a new database volume is created.

The foundation creates only the `dictatia.schema_migrations` history table; it
does not create business tables. The first increment that introduces persistence
will define the application migration runner and forward-migration policy around
the approved data model.
