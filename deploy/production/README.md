# Production packaging

This bundle is the private-pilot candidate for MVP-015.3. Use an isolated Compose project, separate from development and demo. Verification uses fictional data on disposable local volumes.

## Install from images

After private candidate distribution is approved, extract the installation bundle on the target. Use `.env.example` as a template for an operator-owned `.env`. Set `DICTATIA_API_IMAGE` and `DICTATIA_WEB_IMAGE` to the approved versioned OCI references or index digests. Pin PostgreSQL 17 to the selected tested tag or digest. The bundle with `images.json` already pins the three indexes and selects the native platform on Linux AMD64 and ARM64. Docker Compose v2.24 or later is required for the optional `api.env` file. Neither a source checkout nor a builder is required on the target.

Set a unique Compose project name using `-p` if operating multiple installations. Only Caddy binds a host port. The API and database have no published ports. The separate database network is internal and inaccessible from the edge. The dedicated edge subnet and Caddy IP are configurable together with `DICTATIA_EDGE_SUBNET` and `DICTATIA_EDGE_IP`. Select a subnet distinct from the host and other Docker networks. The API accepts forwarded headers from that Caddy address. The API can reach configured outbound providers through its edge network.

### HTTPS modes

Both modes use `DICTATIA_PUBLIC_APP_URL` as the canonical browser-facing `https://` origin and `DICTATIA_PUBLIC_AUTHORITY` as its bare host and optional nonstandard port. Omit the default HTTPS port from both values. Keep the origin stable for cookies and browser-local data.

- **External TLS proxy, the pilot default.** Set `DICTATIA_INGRESS_MODE=external-proxy`, use an HTTP site address such as `http://dictatia.example.test`, and set `DICTATIA_EDGE_PORT=8080`. Supply the certificate and its chain to the existing proxy. Set `DICTATIA_BIND_ADDRESS` to loopback for a trusted host-local proxy or a private listening interface for a separate proxy. Restrict the published port to that proxy in the network ACL or Docker-aware host firewall. Docker port publishing can bypass rules that inspect only the host's input chain. Verify denial from an unauthorized peer. Configure `DICTATIA_TRUSTED_PROXY_CIDRS` with the immediate proxy address as seen by Caddy, preferably `/32` or `/128`. If translation obscures the source, verify that only the proxy can reach the mapped port before trusting the resulting address. Keep the proxy off Dictatia's internal networks.
- At the external edge, accept only the configured hostname, and, if offering HTTP, redirect it to the fixed HTTPS origin. Preserve the public authority as `Host`. Discard client-supplied `Forwarded`, `X-Forwarded-*` and `X-Original-*`. Set one `X-Forwarded-Proto: https` and one `X-Forwarded-For` with the verified client IP and no port, brackets or chain. Caddy admits the configured transport peer only and sends the API the canonical host, HTTPS scheme and one client IP. Give the external proxy a body limit of at least 210763776 bytes if the full private-note upload limit is required. Keep its network hop private because this hop carries HTTP.
- **Direct Caddy TLS.** Set `DICTATIA_INGRESS_MODE=caddy-tls`, use an HTTPS site address and set `DICTATIA_EDGE_PORT=8443`. `DICTATIA_CADDY_TLS_DIRECTIVE=tls internal` selects the private CA. Transfer its CA certificate securely to authorized clients. For an operator-supplied certificate, mount the certificate chain and key read-only via a Compose override and set `DICTATIA_CADDY_TLS_DIRECTIVE` to `tls /run/tls/certificate.pem /run/tls/private-key.pem`. Give the Caddy image user read access. If using public ACME separately, leave the directive empty and arrange reachability to standard port 443 for TLS-ALPN. Direct Caddy TLS exposes one HTTPS port. It uses the transport client IP regardless of received forwarding headers.

The edge blocks owner setup submissions, API health and runtime OpenAPI. Compose health checks and authorized container-local commands provide operational access. The browser-facing app receives HSTS, MIME protection, a same-origin microphone policy and a narrowly scoped CSP that preserves static assets, map tiles and inline styles used by the PWA. Caddy limits private-note POST/PATCH requests to 201 MiB and other API requests to 27 MiB. Endpoint limits still apply, including 25 MiB per private audio clip and 200 MiB aggregate.

### External settings and secrets

- Keep deployment and Compose interpolation values in `.env`. Copy `api.env.example` to `api.env` for optional non-secret API settings, or set `DICTATIA_API_ENV_FILE` to its location. API configuration loads packaged `appsettings.json`, then container environment variables, then mounted key-per-file settings. Within the container environment, explicit Compose entries override `api.env`. In particular, enable SMTP with `DICTATIA_SMTP_ENABLED`, set the AI job provider with `DICTATIA_AI_JOB_PROVIDER` and configure the canonical origin with `DICTATIA_PUBLIC_APP_URL`, all in `.env`. Production owns the ingress, migration and persistent storage settings in Compose. Keep private provider credentials in their designated files.
- Development aliases such as `DICTATIA_SMTP_HOST`, `DICTATIA_OTP_LIFETIME_MINUTES`, `DICTATIA_AI_JOB_TRANSCRIPTION_MODEL`, `DICTATIA_AI_ACTIVITY_SUMMARIES_ENABLED` and `DICTATIA_FFMPEG_PATH` have no effect in the production `.env`. Use the corresponding `Smtp__Host`, `EmailVerification__CodeLifetimeMinutes`, `AIProcessing__Provider__TranscriptionModel`, `AI__ActivitySummaries__Enabled` and `PrivateNotes__AudioConversion__FfmpegPath` in `api.env`. The supplied template enumerates the functional keys and shipped defaults.
- Set `DICTATIA_POSTGRES_PASSWORD_FILE`, `DICTATIA_POSTGRES_APP_PASSWORD_FILE` and `DICTATIA_POSTGRES_MIGRATION_PASSWORD_FILE` to three distinct password files. Use strong generated passwords. In each of the directories referenced by `DICTATIA_API_SECRETS_DIR` and `DICTATIA_MIGRATION_SECRETS_DIR`, create a separate `ConnectionStrings__Postgres` file. Use `Host=postgres;Database=dictatia;Username=dictatia_app;Password=<APP_PASSWORD>;GSS Encryption Mode=Disable` for the API and `Host=postgres;Database=dictatia;Username=dictatia_migrator;Password=<MIGRATION_PASSWORD>;GSS Encryption Mode=Disable` for the job. Use the corresponding password from its file. Follow Npgsql quoting rules if using delimiters in a password. Additional runtime secrets, for example `Smtp__Password`, belong in the API directory. Key-per-file settings override environment settings.
- Use dedicated read-only mounts. Limit access to the operator and the image user of the service that reads each file. Use `docker run --rm --entrypoint id <API_IMAGE>` to check the API/migration UID and `docker run --rm --entrypoint id <POSTGRES_IMAGE> postgres` for the PostgreSQL initialization user. Apply host ownership, group permission or ACL for the Docker user mapping. The PostgreSQL initialization user must be able to read the two role password files after the image drops privileges. Keep secrets outside the source tree, images and diagnostic output.
- Optional memory limits are configured with `DICTATIA_WEB_MEMORY_LIMIT`, `DICTATIA_API_MEMORY_LIMIT` and `DICTATIA_DB_MEMORY_LIMIT`. Zero leaves the Docker limit unset. Choose limits after measuring representative load. Docker rotates logs by default at 10 MB per file, keeping three files per container. `DICTATIA_LOG_MAX_SIZE` and `DICTATIA_LOG_MAX_FILES` override those values.
- Preserve named volumes for PostgreSQL, audio, Data Protection keys and Caddy state. Docker initializes fresh API volumes from the image's directories, which are owned by the API user and have mode `0700`. The production API also creates new files with a restrictive umask. Use local durable storage for active PostgreSQL. A remote backup destination belongs to the backup procedure, not to the active DB volume. Ordinary restart and recreation preserve these volumes. Keep the same project name to retain volume identity.

| Feature | Where to configure | Required values and defaults |
| --- | --- | --- |
| SMTP, sender, invitations, email verification and recovery | `.env` enables SMTP. `api.env` uses `Smtp__*`, `Email__*`, `Invitations__*`, `EmailVerification__*` and `PasswordRecovery__*`. | SMTP defaults off. When enabled, supply a mail host and a valid sender address. The default is port 587 with StartTLS. TLS from connection start uses `SslOnConnect`. Provide both authentication files when the server requires authentication. |
| Activity summaries | `api.env` uses `AI__ActivitySummaries__*`. | Disabled by default. To enable, set `AI__ActivitySummaries__Enabled=true`, supply its own key file and use a trusted HTTPS endpoint with a compatible model. |
| Private notes, AI jobs and assistant queries | `.env` selects `DICTATIA_AI_JOB_PROVIDER`. `api.env` uses `AIProcessing__Provider__*`, `AIProcessing__ResultLimits__*` and `AIProcessing__Worker__*`. | The default `Fake` makes no provider calls. `OpenAI` requires its key file and supported transcription/extraction models. The provider endpoint is fixed. Omit the reasoning effort by setting it empty when the selected model requires that. Worker polling, leases, result sizes and token limits use the bounded defaults in the template. |
| Recording and audio conversion | `api.env` uses `PrivateNotes__Audio__*` and `PrivateNotes__AudioConversion__*` for the limits and executable settings in the template. | The image supplies FFmpeg. Keep the Compose-managed storage path and named volume. Conversion defaults to a 30-second timeout, two concurrent conversions and a 32 MiB output limit. |
| Geoapify address suggestions | Add `Geoapify__ApiKey` to the API secret directory. | Optional. Without a key, manual address entry remains available. The adapter sends the typed address fragment and country to its configured service. |
| Basemap tiles | Set `DICTATIA_MAP_TILE_URL` and `DICTATIA_MAP_TILE_ATTRIBUTION` in `.env`. | Disabled by default. Uses public frontend configuration independent of Geoapify. |

The following names are relative to the respective read-only secret directories. Keep each file to a single setting value and grant read access only to the service that consumes it.

| Directory | File | Requirement |
| --- | --- | --- |
| API | `ConnectionStrings__Postgres` | Required for the runtime role. |
| Migration | `ConnectionStrings__Postgres` | Required for the schema owner used by the migration job. |
| API | `Smtp__Username`, `Smtp__Password` | Required as a pair for authenticated SMTP. |
| API | `AI__ActivitySummaries__ApiKey` | Required when activity summaries are enabled. |
| API | `AIProcessing__Provider__ApiKey` | Required when real AI processing or assistant queries are enabled with OpenAI. |
| API | `Geoapify__ApiKey` | Optional to enable address suggestions. |

After changing an API setting or a credential, validate the Compose configuration and recreate the API using the existing project. Re-run database initialization or migration only through the approved database procedure.

```sh
docker compose -p dictatia-production config --quiet
docker compose -p dictatia-production up -d --no-build --no-deps --force-recreate --wait api
```

### Basemap tiles

To enable raster tiles, set both public values in `.env`. A typical provider configuration looks like:

```dotenv
DICTATIA_MAP_TILE_URL=https://tiles.example.test/{z}/{x}/{y}.png
DICTATIA_MAP_TILE_ATTRIBUTION=Example Map Data Contributors
```

Use a single HTTPS DNS hostname with an optional port and `{z}`, `{x}` and `{y}` in the path. The validator rejects credentials, query strings and fragments. Provide plain-text UTF-8 attribution of at most 200 bytes. The response contains only the public map settings and an invalid-configuration flag. Keep URLs free of tokens and choose a provider that allows browser tile requests from the app origin. Caddy serves `/map-tiles.json` with `Cache-Control: no-store` and permits image requests only to the selected tile origin, the same site and inline image data. The current app registers no service worker. Any future service worker must keep this configuration request network-only. Use normal browser caching for tiles. The browser contacts the provider directly, so the provider receives the client IP and viewed map area. Both maps and coordinate editors follow the same setting. Missing or invalid settings keep the accessible records list and saved coordinates available.

For the optional public OpenStreetMap service, use exactly `https://tile.openstreetmap.org/{z}/{x}/{y}.png` with `© OpenStreetMap contributors`. The client links the attribution to the OSM copyright page for this origin. Preserve the browser Referer and cache policy. The service has limited capacity and no availability guarantee. Verify usage, attribution and privacy requirements or choose a suitable alternative. See the [OSMF Tile Usage Policy](https://operations.osmfoundation.org/policies/tiles/).

After changing or clearing the values, recreate the web service and reload the application:

```sh
docker compose -p dictatia-production up -d --no-build --no-deps --force-recreate --wait web
```

Once installation is approved, copy `.env.example` to `.env` and complete the settings and secrets above. Check that the API, web and PostgreSQL references all end in `@sha256:<digest>`. Select a stable Compose project name. Authenticate with explicit package read access using a classic token scoped to `read:packages`. Supply it by standard input from a protected secret source:

```sh
docker login ghcr.io --username <OPERATOR> --password-stdin
```

Keep credentials outside the bundle and use a credential helper or protected Docker configuration directory. Then run:

```sh
docker compose -p dictatia-production config --quiet
docker compose -p dictatia-production pull
docker compose -p dictatia-production up -d --no-build --wait
docker compose -p dictatia-production ps
```

PostgreSQL initializes the database and extensions on an empty volume as `dictatia_admin`. The one-shot `migrate` task uses the API image and owns the application schema as `dictatia_migrator`, then exits. The runtime API starts after a successful migration and uses only `dictatia_app` with data access and no schema, role or migration-history privileges. The initialization script applies to clean volumes. Existing data volumes require an assessed migration procedure. An initialization failure can leave a partially initialized volume. Inspect the failure before retrying and preserve any data-bearing volume.

If `migrate` fails, run `docker compose -p dictatia-production logs migrate`. The task reports the PostgreSQL SQLSTATE or failure type without database exception details or connection strings. Check the migration connection, network and schema ownership before retrying the same `up` command. Never rerun initialization against a data-bearing volume to fix a failed migration. Successful migrations are tracked and reapplying them on recreation preserves the recorded history.

### Claim the first owner

Only an operator with access to execute a command in the API container can submit the first-owner request. Network users see the login screen, even before setup. Use a password manager or protected local editor to prepare a temporary operator-readable file outside the checkout with JSON keys `email`, `displayName`, and `password`. Restrict file access before entering the password. Feed it by standard input to the packaged command:

```sh
docker compose -p dictatia-production exec -T api dictatia-bootstrap-owner < /path/to/protected/bootstrap-owner.json
```

New passwords use 12–128 UTF-16 code units and at least one ASCII uppercase letter (`A–Z`), lowercase letter (`a–z`), digit (`0–9`) and character outside the ASCII letter and digit ranges, such as a punctuation symbol. This policy applies to bootstrap, invitation registration, password recovery and password changes.

The helper submits over API-container loopback, retrieves its own CSRF token and prints the HTTP status for the submission. The input goes through standard input, so the password stays out of command arguments and shell history. Expect `201` for the winning submission and `409` after initialization, including concurrent attempts. If it returns `422`, check the email, display name and password against the documented rules. The helper prints guidance without reading the response body. Remove the temporary input file following the operator's secure handling procedure. Sign in from the canonical HTTPS origin. Restrict Docker operator access and do not publish the API port.

The Caddy HTTPS state and Data Protection keys are sensitive persistent data. Keep restrictive permissions and verify the coordinated recovery procedure before retaining non-disposable data.

### Verify and update

Confirm that `postgres`, `api` and `web` are healthy and `migrate` exited successfully with `docker compose -p dictatia-production ps -a`. From an authorized browser, check certificate trust, sign-in and a reload of a deep link. With fictional data, record or upload a short audio clip and confirm playback after recreating the serving containers. From a peer outside the approved route, confirm the Caddy interconnect and technical API routes are unavailable. Record the native platform and digests used for the check.

For an approved update, first take the coordinated backups and assess schema compatibility. Change the pinned image references in `.env`, validate the Compose configuration, and repeat `pull`, `up` and the checks above. Reuse the same Compose project name and named volumes. Avoid `down --volumes`. An incompatible schema change requires a tested restore procedure before any rollback.

The stabilization update adds the optional `api.env.example` template and basemap settings. Compare the new bundle with the installed files and merge the required settings into the operator-owned configuration. Preserve the existing image pins until the update is approved. Keep the external origin, Data Protection key ring, PostgreSQL and audio volumes, role credentials and current configuration intact. The changes here add no database migration. Exercise sign-in with a current session, existing AI proposals, private audio, refreshed map configuration and local bootstrap protection in an isolated upgrade rehearsal. New proposals can store explanation metadata that the previous candidate cannot read. After those writes, an image-only downgrade is unqualified. Rehearse restoring the coordinated pre-update state and account for subsequent writes.

The ETag correction in the third candidate changes the Web image and requires no new deployment settings or database migration. Keep the API routes `/api` and `/api/*` free of response compression and ETag rewriting at the external proxy. Reload any edit form opened before the update to obtain a current ETag.

### Coordinated backup and recovery

Treat each backup as one recovery point. Keep the database, role definitions and grants, original private audio, Data Protection keys, persistent ingress state, external configuration, required secret material and exact image references together. Record the PostgreSQL major version, relevant extensions, migration state and checksums in a private recovery manifest. Protect filesystem ownership and modes. Keep a recoverable, separately encrypted copy of any secret material kept outside the archive, and reference the matching version in the manifest.

1. **Quiesce writes.** Block ingress writes and stop the API and its hosted worker. Ensure no migration, backup or retention operation is running concurrently. Keep PostgreSQL available for the logical dump.
2. **Capture a matched set.** Use PostgreSQL's `pg_dump --format=custom` for the application database and `pg_dumpall --roles-only` for role definitions. Treat role dumps as secret material because they can contain password verifiers. Snapshot or copy the audio, Data Protection key and ingress volumes and the corresponding deployment files while writers remain stopped. Record the image digests and permissions. Resume service after the capture is consistent. [PostgreSQL database dumps](https://www.postgresql.org/docs/17/app-pgdump.html) · [Role dumps](https://www.postgresql.org/docs/17/app-pg-dumpall.html)
3. **Protect and verify.** Encrypt the matched set, verify its integrity with SHA-256 against trusted recovery metadata and keep a protected off-host copy. Test that the decryption material can be recovered independently. Run retention only after a new backup has completed and passed verification. Keep the previous known-good recovery point through an update.
4. **Restore in isolation.** Verify integrity and decrypt into a restricted temporary location. Create an isolated Compose project with fresh volumes and the saved image digests. Disable external mail, AI, address and map services initially. Prepare PostgreSQL roles before restoring owned objects and grants, reconciling any roles and database objects created by Compose initialization. Use `pg_restore` and verify database contents, extensions and migration history. Restore the matching audio, Data Protection keys and ingress state with their original ownership and restrictive permissions before allowing the application to write. Restore the matching configuration and credentials from protected storage. [PostgreSQL restore](https://www.postgresql.org/docs/17/app-pgrestore.html)
5. **Validate recovery.** Check readiness, sign-in, restored records and private audio. Verify access denial for a non-owner and safe resumption of pending work in a fictional rehearsal. Record recovery time and any data loss. Restore the full pre-update point if rollback also requires undoing data changes, and account for writes made after that point.

Backup scheduling, retention enforcement, alerts, external storage, firewalls and monitoring belong to the operator. An integrity check or successful decryption validates the archive. A functional restore establishes recoverability for the tested format, state and procedure.

The initial MVP recovery objectives are 60 minutes for RTO and 24 hours for RPO, with the RPO conditional on a successful daily backup. Record end-to-end recovery time through functional validation and compare the latest usable recovery point with the disruption time. A missed or failed daily backup can increase potential data loss beyond 24 hours.

## Verify without publishing

The [Production packaging workflow](../../.github/workflows/production-packaging.yml) builds local OCI indexes and inspects both target platform digests. The frontend build tools and .NET SDK run on the builder's native architecture. Buildx uses emulation for target-specific image assembly where required. Separate GitHub-hosted AMD64 and ARM64 runners build and smoke-test the images natively. An ARM64 Pi run is separate evidence. The workflow does not push images.

For local verification, use the same image build commands and run `python3 deploy/production/smoke.py amd64 <API_IMAGE> <WEB_IMAGE>` from the repository. Select `arm64` for a native or emulated ARM64 engine. Both HTTPS modes run by default. Pass `external-proxy` or `caddy-tls` to select a single mode. The smoke checks disposable installations, TLS with a test CA, ingress and bootstrap denials, source-IP rate limiting, database roles, fresh volumes, cookies and CSRF, audio limits and persistence after recreation. The external TLS proxy is a test fixture and is absent from the installation bundle.

To also exercise the app in Chromium, make Python Playwright available in a test environment and set `DICTATIA_SMOKE_BROWSER_EXECUTABLE` to an installed Chromium-based browser. The external-proxy smoke covers deep links, sign-in, recording from a synthetic microphone, uploads, runtime maps with a controlled tile fixture and switching languages. Independent HTTP tests validate the test CA with normal certificate verification.

These upstream indexes advertised both target platforms during package verification. The CI job resolves and reports the exact indexes again on each build.

| Image | Observed index digest |
|---|---|
| `mcr.microsoft.com/dotnet/sdk:10.0` | `sha256:8c6edfb26c85153f236d26efebd9ad349aec403583f343f201ee67838b23658d` |
| `mcr.microsoft.com/dotnet/aspnet:10.0` | `sha256:aac50ceef10391e78a899e3d2ccd00bbafa2dcb56ccf4586cbccf00edb84fc21` |
| `node:24-alpine` | `sha256:116b800c3754b440ee0aa3ed2f20f5bf3d99a554bfd9adeea09ea8017f6e85f5` |
| `caddy:2.11.9-alpine` | `sha256:003a97808e781aa9f7e75cc2f43d34d461099031faf5e20faefb9f61126836f0` |
| `postgres:17-alpine` | `sha256:f9cf3e1f0066f0eb0c48707d864f0ac5941e9ff454a072077d97a4d278d07d73` |

## Official image distribution

The repository stays private during the pilot. The distribution policy calls for future public source under Apache License 2.0 and private official images in GHCR. Keep the packages unlinked and manage their permissions independently. Publish both architectures only through the separately authorized workflow. Use a versioned candidate tag for discovery and record source SHA, OCI index digests and platform digests. Install by OCI index digest, using `ghcr.io/example/dictatia-api@sha256:<API_INDEX_DIGEST>` and `ghcr.io/example/dictatia-web@sha256:<WEB_INDEX_DIGEST>` as reference formats. Also pin the upstream PostgreSQL image to the selected tested index digest.

Grant explicit package read access to the operator identity. For a host pull use `docker login ghcr.io --username <OPERATOR> --password-stdin` with a securely supplied classic token scoped for `read:packages`. Use a credential helper or a protected Docker configuration directory. Keep registry credentials out of the bundle and use the token only for pulling. See [GHCR authentication](https://docs.github.com/en/packages/working-with-a-github-packages-registry/working-with-the-container-registry#authenticating-to-the-container-registry) and [package visibility and access](https://docs.github.com/en/packages/learn-github-packages/configuring-a-packages-access-control-and-visibility).

The [manual candidate workflow](../../.github/workflows/publish-private-candidate.yml) must be present on the default branch. Dispatch it on that branch with the reviewed draft PR number and its full source SHA. The gate requires successful push CI, pull-request CI and production packaging CI for that SHA. The branch containing the workflow and the application commit may differ.

Before dispatch, the owner reviews package access and verifies the packages remain independent of the repository. Configure the `ghcr-candidate` environment with `GHCR_CANDIDATE_TOKEN`, an owner classic token scoped to package writes and reads only. The workflow checks the owner identity, package access and visibility and uses the documented private initial visibility for previously absent packages in that personal namespace. It publishes without a source-repository link. Configure `GHCR_READ_USER` and the separate `GHCR_CANDIDATE_READ_TOKEN` in the `ghcr-candidate-read` environment for authenticated smoke pulls. For a first publication the owner may use a separate owner read-only credential until explicit read access is granted to the operator identity. Restrict both environments to the approved default-branch workflow. Never configure the write credential on the target host.

The current workflow explicitly requires a private, personally owned source repository. If the owner authorizes public source distribution, review that gate separately before using the publisher again. A future workflow change must preserve approved-SHA and source-CI checks, protected environments, private package-level visibility and permissions, no repository linkage and anonymous-pull denial. Source visibility and package visibility remain separate decisions.

The workflow verifies both published platforms, rejects anonymous manifest access, and then tests both HTTPS modes using immutable references on native AMD64 and ARM64 runners. The resulting `dictatia-private-candidate-*` Actions artifact contains `dictatia-installation.zip` with `compose.yaml`, `.env.example`, `api.env.example`, a standalone operator guide and `images.json` with source SHA, workflow run, tag and digests. After publication, rerun the existing CI and production packaging checks for the same source SHA. Review their results and the package ACLs before sharing the bundle. The [candidate evidence](../../docs/planning/MVP-015.3-RELEASE-READINESS-PLAN.md#third-candidate-qualification) records the third candidate source, OCI digests and validation. The installation bundle carries the digest inventory. [First public release preparation](../../docs/planning/BACKLOG.md#rel-pub-001--first-public-release-preparation) separately requires prioritized FFmpeg evaluation, exact-image dependency assessment, verification of provenance and a software bill of materials, and TLS operation checks. Keep pilot access restricted pending evaluation and disposition of any material FFmpeg risk. Public exposure and release require separate owner approval. A failed partial publication is not an approved candidate. Inspect the registry, resolve the failure and use a fresh authorized run.

## Build from source

Use a checkout of the intended source revision and a local Docker Buildx builder. Select `linux/amd64` or `linux/arm64` for the destination. The following builds local production tags without a registry account:

```sh
PLATFORM=linux/amd64
docker buildx build --platform "$PLATFORM" --load --target production -t dictatia-api:local -f src/backend/Dictatia.Api/Dockerfile .
docker buildx build --platform "$PLATFORM" --load -t dictatia-web:local -f src/frontend/Dockerfile.production .
```

Use those tags as `DICTATIA_API_IMAGE` and `DICTATIA_WEB_IMAGE`. From the installation directory, run `docker compose pull postgres`, then `docker compose up -d --no-build --wait` with the external configuration and secrets described above.
