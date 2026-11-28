# Production packaging

This bundle is the packaging candidate for MVP-015.3. Pilot hardening and release qualification are follow-up work. Use an isolated Compose project, separate from development and demo. Package verification uses fictional data on disposable local volumes.

## Install from images

After private candidate distribution is approved, copy only `compose.yaml` and the external configuration to the target. Use `.env.example` as a template for an operator-owned `.env`. Set `DICTATIA_API_IMAGE` and `DICTATIA_WEB_IMAGE` to the approved versioned OCI references or index digests. Pin PostgreSQL 17 to the selected tested tag or digest. The same bundle selects the native platform on Linux AMD64 and ARM64. Docker Compose v2.24 or later is required for the optional `api.env` file. Neither a source checkout nor a builder is required on the target.

Set a unique Compose project name using `-p` if operating multiple installations. Only Caddy binds a host port. The API and database have no published ports. The separate database network is internal and inaccessible from the edge. The dedicated edge subnet and Caddy IP are configurable together with `DICTATIA_EDGE_SUBNET` and `DICTATIA_EDGE_IP`. Select a subnet distinct from the host and other Docker networks. The API accepts forwarded headers from that Caddy address. The API can reach configured outbound providers through its edge network.

### HTTPS modes

- **Caddy terminates TLS.** Use an HTTPS site address such as `https://dictatia.example.test` and set `DICTATIA_EDGE_PORT=8443`. Match `DICTATIA_PUBLIC_APP_URL` to the browser-facing HTTPS origin, including a nonstandard port. `DICTATIA_CADDY_TLS_DIRECTIVE=tls internal` selects the private CA. Import its CA certificate into authorized clients using a trusted transfer. For public ACME, leave the directive empty and arrange reachable standard port 443 at the edge for TLS-ALPN validation. The bundle exposes one edge port and does not provide a public HTTP redirect listener.
- **An existing HTTPS proxy terminates TLS.** Use an HTTP Caddy site address such as `http://dictatia.example.test`, set `DICTATIA_EDGE_PORT=8080`, leave the TLS directive empty, and keep `DICTATIA_PUBLIC_APP_URL` HTTPS. Bind the mapped port only on loopback or an isolated private interface. Forward the original Host and trusted scheme/client address. Configure `DICTATIA_TRUSTED_PROXY_CIDRS` for the immediate trusted proxy as seen by Caddy. Have the external ingress discard untrusted client-supplied forwarding headers. Validate the real proxy and port mapping in the pilot security package.

Use the default loopback binding or an equivalently restricted route while claiming the first owner. The existing bootstrap flow atomically denies subsequent setup. The packaging bundle does not make a publicly routed bootstrap safe. Reserve public exposure and broader hardening for their approved validation. The edge hides API health and runtime OpenAPI from its public routes. Use Compose health/status and an authorized local operator path for diagnostics.

### External settings and secrets

- Treat `.env` and the optional `api.env` as private operator files. Put non-secret ASP.NET Core settings in `api.env`. The environment entries declared explicitly by Compose take precedence over that file. Keep SMTP, real AI and map integrations opt-in.
- Write the PostgreSQL password to the file referenced by `DICTATIA_POSTGRES_PASSWORD_FILE`. In `DICTATIA_API_SECRETS_DIR`, create a file named `ConnectionStrings__Postgres` containing the full API connection string. Use the same password and the deployment database identity. A placeholder example is `Host=postgres;Database=dictatia;Username=dictatia;Password=<DB_PASSWORD>;GSS Encryption Mode=Disable`. Write only the value inside each file. Use the API directory for any additional secrets, for example `Smtp__Password` or `AIProcessing__Provider__ApiKey`. Key-per-file settings override normal environment settings.
- Use dedicated read-only mounts. Limit API secret directory/file access to the operator and the API's image user, and ensure its directory is traversable. Determine the non-root API UID/GID with `docker run --rm --entrypoint id <API_IMAGE>` and apply the appropriate host ownership or ACL for the Docker user mapping. Limit the password file to the operator and the PostgreSQL initialization process. Keep these files outside the source tree, image contexts and diagnostic output.
- Optional memory limits are configured with `DICTATIA_WEB_MEMORY_LIMIT`, `DICTATIA_API_MEMORY_LIMIT` and `DICTATIA_DB_MEMORY_LIMIT`. Zero leaves the Docker limit unset. Choose limits after measuring representative load. Docker rotates logs by default at 10 MB per file, keeping three files per container. `DICTATIA_LOG_MAX_SIZE` and `DICTATIA_LOG_MAX_FILES` override those values.
- Preserve named volumes for PostgreSQL, audio, Data Protection keys and Caddy state. Docker initializes fresh API volumes from the image's directories, which are owned by the API user and have mode `0700`. Use local durable storage for active PostgreSQL. A remote backup destination belongs to the backup procedure, not to the active DB volume. Ordinary restart and recreation preserve these volumes. Keep the same project name to retain volume identity.

Once approved, authenticate for private pulls using a read-only registry credential, then run:

```sh
docker compose -p dictatia-production config --quiet
docker compose -p dictatia-production pull
docker compose -p dictatia-production up -d --no-build --wait
docker compose -p dictatia-production ps
```

The Caddy HTTPS state and Data Protection keys are sensitive persistent data. Keep restrictive permissions and apply the upcoming coordinated backup and recovery procedure before retaining non-disposable data.

The PostgreSQL image initializes `POSTGRES_USER` as its bootstrap administrator. Before the pilot, qualify a separate application role and migration privileges as part of the security package. Also validate proxy behavior and request limits with the expected audio workload.

## Verify without publishing

The [Production packaging workflow](../../.github/workflows/production-packaging.yml) builds local OCI indexes and inspects both target platform digests. The frontend build tools and .NET SDK run on the builder's native architecture. Buildx uses emulation for target-specific image assembly where required. Separate GitHub-hosted AMD64 and ARM64 runners build and smoke-test the images natively. An ARM64 Pi run is separate evidence. The workflow does not push images.

For local verification, use the same image build commands and run `python3 deploy/production/smoke.py amd64 <API_IMAGE> <WEB_IMAGE>` from the repository. Select `arm64` for a native or emulated ARM64 engine. The smoke uses temporary secrets, a clean project, and a temporary certificate. It checks architectures, runtime contents, fresh volume ownership, effective Docker memory and log settings, SPA and API routing, database readiness and extensions, cookie and CSRF behavior, and audio conversion and persistence. It removes only the disposable project's resources.

These upstream indexes advertised both target platforms during package verification. The CI job resolves and reports the exact indexes again on each build.

| Image | Observed index digest |
|---|---|
| `mcr.microsoft.com/dotnet/sdk:10.0` | `sha256:8c6edfb26c85153f236d26efebd9ad349aec403583f343f201ee67838b23658d` |
| `mcr.microsoft.com/dotnet/aspnet:10.0` | `sha256:aac50ceef10391e78a899e3d2ccd00bbafa2dcb56ccf4586cbccf00edb84fc21` |
| `node:24-alpine` | `sha256:116b800c3754b440ee0aa3ed2f20f5bf3d99a554bfd9adeea09ea8017f6e85f5` |
| `caddy:2.11.9-alpine` | `sha256:003a97808e781aa9f7e75cc2f43d34d461099031faf5e20faefb9f61126836f0` |
| `postgres:17-alpine` | `sha256:f9cf3e1f0066f0eb0c48707d864f0ac5941e9ff454a072077d97a4d278d07d73` |

Private delivery will use an owner-approved GHCR publication step for both OCI images, with a versioned candidate tag and recorded index digests. Publish permissions belong only to that authorized step. Target hosts get read-only pull access.
