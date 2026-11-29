"""Smoke the actual production images in a disposable, isolated Compose project."""

import gzip
import hashlib
import http.client
import http.cookiejar
import io
import json
import os
import re
import secrets
import shutil
import socket
import ssl
import subprocess
import sys
import tempfile
import urllib.error
import urllib.request
import uuid
import wave
from concurrent.futures import ThreadPoolExecutor
from pathlib import Path
from threading import Barrier

MEMORY_MIB = {"postgres": 512, "api": 768, "web": 128}


def require(condition, message):
    if not condition:
        raise RuntimeError(message)


class NoRedirect(urllib.request.HTTPRedirectHandler):
    def redirect_request(self, req, fp, code, msg, headers, newurl):
        return None


def prepare_network(root, arch, mode, proxy_port, redirect_port, proxy_address):
    override = "services:\n" + "".join(
        f"  {service}:\n    platform: linux/{arch}\n" for service in ("postgres", "migrate", "api", "web")
    )
    if mode == "external-proxy":
        override += f"""  test-proxy:
    image: caddy:2.11.9-alpine
    platform: linux/{arch}
    ports:
      - '127.0.0.1:{proxy_port}:8443'
      - '127.0.0.1:{redirect_port}:8080'
    volumes:
      - ./ProxyFixture:/etc/caddy/Caddyfile:ro
      - test-proxy-data:/data
    networks:
      edge:
        ipv4_address: {proxy_address}
    depends_on:
      web:
        condition: service_healthy
    healthcheck:
      test: [CMD, wget, -q, -O, /dev/null, 'http://127.0.0.1:8081/ready']
      interval: 2s
      timeout: 3s
      retries: 20
volumes:
  test-proxy-data:
"""
        (root / "ProxyFixture").write_text(f"""{{
    admin off
    https_port 8443
    http_port 8080
    auto_https disable_redirects
    skip_install_trust
}}
http://127.0.0.1:8081 {{
    bind 127.0.0.1
    respond /ready 200
}}
http://localhost {{
    redir https://localhost:{proxy_port}{{uri}} 308
}}
https://localhost {{
    tls internal
    reverse_proxy web:8080 {{
        header_up Host localhost:{proxy_port}
        header_up X-Forwarded-Proto https
        header_up X-Forwarded-For {{remote_host}}
        header_up -X-Forwarded-Host
        header_up -Forwarded
    }}
}}
""", encoding="utf-8")
    (root / "platform.yaml").write_text(override, encoding="utf-8")


def verify_browser(executable, origin, credentials, configure_tiles):
    from playwright.sync_api import expect, sync_playwright

    with sync_playwright() as playwright:
        browser = playwright.chromium.launch(executable_path=executable, args=[
            "--use-fake-ui-for-media-stream", "--use-fake-device-for-media-stream",
        ])
        # The HTTP smoke separately verifies the fixture CA using normal TLS validation.
        context = browser.new_context(locale="en-US", ignore_https_errors=True, permissions=["microphone"])
        page = context.new_page()
        page.goto(origin + "/private-notes")
        page.get_by_role("heading", name="Sign in to Dictatia").wait_for()
        require(page.evaluate("window.isSecureContext"), "The browser did not open a secure context")
        page.locator('input[name="email"]').fill(credentials["email"])
        page.locator('input[name="password"]').fill(credentials["password"])
        with page.expect_response(lambda response: response.url.endswith("/api/v1/auth/login")) as login:
            page.get_by_role("button", name="Sign in", exact=True).click()
        require(login.value.status == 204, "Browser login failed")
        page.goto(origin + "/private-notes")
        page.get_by_role("button", name="New private note").click()
        page.get_by_role("button", name="Start recording").click()
        page.get_by_role("status", name="Recording: 1 s elapsed").wait_for()
        page.get_by_role("button", name="Stop recording").click()
        page.get_by_role("button", name="Save recording on this device").wait_for()
        with page.expect_response(lambda response: response.request.method == "POST"
                                  and response.url.endswith("/api/v1/private-notes")) as note:
            page.get_by_role("button", name="Save note").click()
        require(note.value.status == 201, "Browser recording upload failed")

        tile_requests = []

        def tile_fixture(route):
            tile_requests.append(route.request.url)
            route.fulfill(content_type="image/svg+xml", headers={"Access-Control-Allow-Origin": "*"},
                          body='<svg xmlns="http://www.w3.org/2000/svg" width="256" height="256"></svg>')

        page.route("https://tiles.example.test/**", tile_fixture)
        page.goto(origin + "/maps")
        page.get_by_text("Map tiles are disabled.", exact=False).wait_for()
        require(not tile_requests, "A browser requested external tiles while maps were disabled")
        configure_tiles("https://tiles.example.test/{z}/{x}/{y}.png", "Fictional terrain & maps")
        page.reload()
        page.locator(".leaflet-tile-loaded").first.wait_for()
        page.get_by_text("Fictional terrain & maps", exact=False).first.wait_for()
        require(tile_requests, "The browser did not request the configured provider")
        page.goto(origin + "/customers/new")
        page.locator(".address-coordinate-editor .leaflet-tile-loaded").first.wait_for()
        configure_tiles("", "")
        page.reload()
        page.get_by_text("Map tiles are disabled. Enter coordinates manually.").wait_for()

        page.goto(origin + "/customers")
        with page.expect_response(lambda response: response.request.method == "PUT"
                                  and response.url.endswith("/api/v1/auth/preferred-language")) as preference:
            page.get_by_role("combobox", name="Language").select_option("es-ES")
        require(preference.value.ok, "Saving the browser language failed")
        expect(page.locator("html")).to_have_attribute("lang", "es-ES")
        page.locator(".user-summary").get_by_text("Administrador", exact=True).wait_for()
        status = page.get_by_role("combobox", name="Filtrar por estado")
        status.click()
        page.get_by_role("option", name="Todos los estados").wait_for()
        status.press("Escape")
        country = page.get_by_role("combobox", name="Filtrar por país")
        country.click()
        page.get_by_role("option", name="España (ES)").wait_for()
        country.press("Escape")

        page.goto(origin + "/calendar")
        page.get_by_role("button", name="Agenda", exact=True).click()
        page.get_by_text("No hay eventos para mostrar", exact=True).wait_for()
        page.goto(origin + "/activities?newActivityTime=10%3A30")
        expect(page.get_by_role("alert").filter(has_text="Para indicar una hora de inicio, selecciona primero una fecha local.")).to_be_visible()
        page.goto(origin + "/maps")
        page.get_by_text("Los mapas base están desactivados.", exact=False).wait_for()
        browser.close()
    print("Chromium smoke passed: HTTPS login, microphone capture, upload, runtime maps and English/Spanish navigation.", flush=True)


def verify_optimistic_concurrency(send, sql_as_admin, csrf, note):
    write = {"X-CSRF-TOKEN": csrf}
    encodings = ("identity", "gzip", "zstd")
    text = "Fictional packaging regression record. " * 32

    def create(path, payload, etag=None):
        headers = {**write, "Content-Type": "application/json", "Idempotency-Key": uuid.uuid4().hex}
        if etag is not None:
            headers["If-Match"] = etag
        body, _ = send(path, 201, json.dumps(payload).encode(), headers)
        return json.loads(body)["id"]

    def get_versions(path):
        return [send(path, headers={"Accept-Encoding": encoding}) for encoding in encodings]

    def verify_versions(path, responses):
        body, headers = responses[0]
        etag = headers.get("ETag", "")
        require(re.fullmatch(r'"[^"]+"', etag), f"{path}: missing strong ETag")
        for encoding, (other_body, other_headers) in zip(encodings, responses):
            require(other_headers.get("Content-Encoding") is None and other_body == body
                    and other_headers.get("ETag") == etag,
                    f"{path}: {encoding} transformed the API representation or its ETag")
        return etag

    def patch(path, payload, etag, expected=200, encoding="identity"):
        return send(path, expected, json.dumps(payload).encode(), {
            **write, "Content-Type": "application/merge-patch+json",
            "If-Match": etag, "Accept-Encoding": encoding,
        }, method="PATCH")

    def update_twice(path, edit, read):
        before = get_versions(path)
        require(len(before[0][0]) > 512, f"{path}: response cannot exercise Caddy compression")
        original = before[0][1]["ETag"]
        # Try the negotiated validator first so the pre-fix image fails at the actual write.
        body, headers = patch(path, edit("first edit"), before[2][1]["ETag"], encoding="zstd")
        verify_versions(path, before)
        updated = headers["ETag"]
        require(updated and updated != original and read(json.loads(body)) == "first edit",
                f"{path}: first edit did not return the new version")
        body, headers = patch(path, edit("second edit"), updated, encoding="gzip")
        require(headers.get("ETag") not in (None, original, updated) and read(json.loads(body)) == "second edit",
                f"{path}: second edit did not return the new version")
        error, _ = patch(path, edit("stale edit"), original, expected=412)
        require(json.loads(error)["code"] == "precondition_failed", f"{path}: stale ETag was not rejected")
        after = get_versions(path)
        require(verify_versions(path, after) == headers["ETag"] and read(json.loads(after[0][0])) == "second edit",
                f"{path}: stored value or ETag changed after the stale write")

    customer = "/api/v1/customers/" + create("/api/v1/customers", {"legalName": "Fictional customer", "notes": text})
    activities = customer + "/activities"
    activity = activities + "/" + create(activities, {
        "title": "Fictional activity", "type": "CALL", "startsAtUtc": "2030-01-02T10:00:00Z", "notes": text,
    })
    update_twice(activity, lambda title: {"title": title}, lambda body: body["title"])

    # Seed only the provider outcome. Proposal creation and edits use the real versioned API.
    note_id = str(uuid.UUID(note["id"]))
    clip_id = str(uuid.UUID(note["audioClips"][0]["id"]))
    job_id = str(uuid.uuid4())
    fingerprint = hashlib.sha256(f"{uuid.UUID(note_id).hex}|{uuid.UUID(clip_id).hex}".encode()).hexdigest()
    result = json.dumps({
        "schemaVersion": 2, "status": "COMPLETED",
        "source": {"privateNoteId": note_id, "clipIds": [clip_id], "sourceFingerprint": fingerprint},
        "transcriptions": [{"clipId": clip_id, "transcript": text, "transcriptionProvider": "Fixture",
                            "transcriptionModel": "Fixture"}],
        "extraction": {"schemaVersion": 3, "summary": text, "keyPoints": [], "items": []},
    })
    sql_as_admin(f"""
        INSERT INTO dictatia."AIJobs" ("Id", "OwnerUserId", "PrivateNoteId", "SourceClipIds",
            "SourceFingerprint", "Status", "ResultJson", "CreatedAtUtc", "UpdatedAtUtc")
        SELECT '{job_id}', "OwnerUserId", "Id", ARRAY['{clip_id}'::uuid],
            '{fingerprint}', 'COMPLETED', $fixture${result}$fixture$::jsonb, now(), now()
        FROM dictatia."PrivateNotes" WHERE "Id" = '{note_id}'
    """)
    proposal = "/api/v1/ai-proposals/" + create(f"/api/v1/ai-jobs/{job_id}/proposal", {"timeZoneId": "Etc/UTC"})
    update_twice(proposal, lambda title: {"activity": {"title": title}}, lambda body: body["draft"]["activity"]["title"])

    owner, _ = send("/api/v1/auth/me")
    groups = "/api/v1/commercial-groups"
    contacts = customer + "/contacts"
    commitments = "/api/v1/commitments"
    notes = "/api/v1/private-notes/" + note_id
    for path, edit in (
        (customer, {"tradeName": "Fictional trading name"}),
        (groups + "/" + create(groups, {"name": "Fictional group", "description": text[:490]}), {"name": "Edited group"}),
        (contacts + "/" + create(contacts, {"name": "Fictional contact"}), {"name": "Edited contact"}),
        (commitments + "/" + create(commitments, {"description": text, "category": "TASK",
                                                  "assignedUserId": json.loads(owner)["id"]}), {"description": "Edited task"}),
        (notes, {"text": "Edited private note"}),
    ):
        etag = verify_versions(path, get_versions(path))
        _, headers = patch(path, edit, etag, encoding="zstd")
        require(headers.get("ETag") not in (None, etag), f"{path}: edit did not advance its version")

    addresses = customer + "/addresses"
    etag = verify_versions(customer, get_versions(customer))
    address = create(addresses, {"label": "Fictional office", "addressLine1": "Fictional street"}, etag)
    parent_etag = verify_versions(customer, get_versions(customer))
    require(parent_etag != etag, "Address creation did not advance the parent version")
    _, headers = patch(addresses + "/" + address, {"label": "Edited office"}, parent_etag, encoding="zstd")
    require(headers.get("ETag") not in (None, parent_etag), "Address edit did not advance the parent version")


def smoke(arch, api_image, web_image, mode):
    project = "dictatia-package-smoke-" + uuid.uuid4().hex[:12]
    with tempfile.TemporaryDirectory(prefix=project + "-") as folder:
        root = Path(folder)
        shutil.copyfile(Path(__file__).with_name("compose.yaml"), root / "compose.yaml")
        secret_dir = root / "secrets" / "api"
        secret_dir.mkdir(parents=True)
        (root / "api.env").write_text(
            "AI__ActivitySummaries__Enabled=true\n"
            "AI__ActivitySummaries__BaseUrl=https://summary.example.test/v1\n",
            encoding="ascii",
        )
        summary_key = secret_dir / "AI__ActivitySummaries__ApiKey"
        summary_key.write_text("fictitious-summary-credential", encoding="ascii")
        summary_key.chmod(0o444)
        migration_dir = secret_dir.parent / "migration"
        migration_dir.mkdir()
        database_passwords = []
        for role, directory in (("admin", None), ("app", secret_dir), ("migrator", migration_dir)):
            password = secrets.token_hex(24)
            database_passwords.append(password.encode())
            password_file = secret_dir.parent / f"{role}-password"
            password_file.write_text(password, encoding="ascii")
            password_file.chmod(0o600 if directory is None else 0o444)
            if directory is not None:
                # The temporary parent is private; only this directory is mounted into its service.
                directory.chmod(0o755)
                connection = directory / "ConnectionStrings__Postgres"
                connection.write_text(
                    f"Host=postgres;Database=dictatia;Username=dictatia_{role};Password={password};GSS Encryption Mode=Disable",
                    encoding="ascii",
                )
                connection.chmod(0o444)
        with socket.socket() as edge, socket.socket() as proxy, socket.socket() as redirect:
            for listener in (edge, proxy, redirect):
                listener.bind(("127.0.0.1", 0))
            host_port, proxy_port, redirect_port = [listener.getsockname()[1] for listener in (edge, proxy, redirect)]
        external = mode == "external-proxy"
        origin = f"https://localhost:{proxy_port if external else host_port}"
        network = "192.0.2" if arch == "amd64" else "198.51.100"
        proxy_address = network + ".13"
        prepare_network(root, arch, mode, proxy_port, redirect_port, proxy_address)
        env = {
            key: value for key, value in os.environ.items()
            if not key.startswith(("COMPOSE_", "DICTATIA_"))
        }
        env.update(
            DICTATIA_API_IMAGE=api_image,
            DICTATIA_WEB_IMAGE=web_image,
            DICTATIA_POSTGRES_IMAGE=os.environ.get("SMOKE_POSTGRES_IMAGE", "postgres:17-alpine"),
            DICTATIA_SITE_ADDRESS="http://localhost" if external else "https://localhost",
            DICTATIA_PUBLIC_APP_URL=origin,
            DICTATIA_PUBLIC_AUTHORITY=origin.split("://", 1)[1],
            DICTATIA_INGRESS_MODE=mode,
            DICTATIA_HOST_PORT=str(host_port),
            DICTATIA_EDGE_PORT="8080" if external else "8443",
            DICTATIA_CADDY_TLS_DIRECTIVE="" if external else "tls internal",
            DICTATIA_TRUSTED_PROXY_CIDRS=f"{proxy_address}/32" if external else "203.0.113.1/32",
            DICTATIA_EDGE_SUBNET=network + ".0/28",
            DICTATIA_EDGE_IP=network + ".14",
            DICTATIA_POSTGRES_PASSWORD_FILE="./secrets/admin-password",
            DICTATIA_POSTGRES_APP_PASSWORD_FILE="./secrets/app-password",
            DICTATIA_POSTGRES_MIGRATION_PASSWORD_FILE="./secrets/migrator-password",
            DICTATIA_API_SECRETS_DIR="./secrets/api",
            DICTATIA_MIGRATION_SECRETS_DIR="./secrets/migration",
            DICTATIA_DB_MEMORY_LIMIT=f"{MEMORY_MIB['postgres']}m",
            DICTATIA_API_MEMORY_LIMIT=f"{MEMORY_MIB['api']}m",
            DICTATIA_WEB_MEMORY_LIMIT=f"{MEMORY_MIB['web']}m",
            DICTATIA_LOG_MAX_SIZE="7m",
            DICTATIA_LOG_MAX_FILES="2",
        )
        command = ["docker", "compose", "-p", project, "-f", "compose.yaml", "-f", "platform.yaml"]

        def compose(*args, capture=False, check=True, data=None):
            return subprocess.run(
                [*command, *args], cwd=root, env=env, check=check, capture_output=capture, input=data,
            ).stdout

        def run_service(service, *args):
            return compose("exec", "-T", service, *args, capture=True).decode().strip()

        def sql_as_admin(sql):
            return run_service("postgres", "psql", "-X", "-U", "dictatia_admin", "-d", "dictatia",
                               "-Atqv", "ON_ERROR_STOP=1", "-c", sql)

        def request(client, path, expected=200, data=None, headers=None, method=None):
            url = path if path.startswith("http") else origin + path
            req = urllib.request.Request(url, data=data, headers=headers or {}, method=method)
            try:
                response = client.open(req, timeout=20)
            except urllib.error.HTTPError as error:
                response = error
            with response:
                require(response.status == expected, f"{path}: expected {expected}, received {response.status}")
                return response.read(), response.headers

        def check_tiles(url="", attribution="", tile_origin="", invalid=False):
            body, headers = request(anonymous, "/map-tiles.json")
            require(headers.get_content_type() == "application/json", "Runtime tile configuration is not JSON")
            require(headers.get("Cache-Control") == "no-store", "Runtime tile configuration may be cached")
            require(json.loads(body) == {"tileUrl": url, "attribution": attribution, "invalid": invalid},
                    "Runtime tile settings differ or contain unexpected fields")
            _, page_headers = request(anonymous, "/")
            directives = {
                parts[0]: parts[1:]
                for directive in page_headers.get("Content-Security-Policy", "").split(";")
                if (parts := directive.split())
            }
            expected_sources = ["'self'", "data:"] + ([tile_origin] if tile_origin else [])
            require(directives.get("img-src") == expected_sources, "Tile image CSP does not match the validated origin")

        def configure_tiles(url, credit):
            env.update(DICTATIA_MAP_TILE_URL=url, DICTATIA_MAP_TILE_ATTRIBUTION=credit)
            compose("up", "-d", "--no-build", "--no-deps", "--force-recreate", "--wait", "web")

        try:
            compose("config", "--quiet")
            if external:
                # A valid login with insufficient privileges must fail the migration itself.
                failed = subprocess.run(
                    [*command, "up", "-d", "--no-build", "--wait", "--wait-timeout", "240"], cwd=root,
                    env={**env, "DICTATIA_MIGRATION_SECRETS_DIR": "./secrets/api"}, capture_output=True,
                )
                require(failed.returncode != 0, "A failed migration allowed startup")
                require(not compose("ps", "-q", "--status", "running", "api", "web", capture=True).strip(),
                        "Serving containers started after migration failure")
                failure_log = compose("logs", "--no-color", "migrate", capture=True)
                require(b"Database migration failed (SQLSTATE 42501)" in failure_log,
                        "Missing classified migration privilege failure")
                require(not any(password in failure_log + failed.stdout + failed.stderr for password in database_passwords),
                        "Migration failure printed a database password")
            compose("up", "-d", "--no-build", "--wait", "--wait-timeout", "240")
            tls_host = "test-proxy" if external else "web"
            certificate = run_service(tls_host, "cat", "/data/caddy/pki/authorities/local/root.crt")
            tls = ssl.create_default_context(cadata=certificate)
            jar = http.cookiejar.CookieJar()
            browser = urllib.request.build_opener(
                urllib.request.ProxyHandler({}), urllib.request.HTTPSHandler(context=tls),
                urllib.request.HTTPCookieProcessor(jar),
            )
            anonymous = urllib.request.build_opener(urllib.request.ProxyHandler({}), urllib.request.HTTPSHandler(context=tls))
            check_tiles()

            require(run_service("postgres", "psql", "-U", "dictatia_admin", "-d", "dictatia", "-Atc",
                                "select extname from pg_extension where extname = 'pg_trgm'") == "pg_trgm", "pg_trgm not installed")
            compose("exec", "-T", "web", "sh", "-ec", '''
                ! wget -S -O /dev/null --header='X-Forwarded-For: 127.0.0.1' \
                    --header='X-Forwarded-Proto: https' --header='Content-Type: application/json' \
                    --post-data='{}' http://api:8080/api/v1/auth/bootstrap 2> /tmp/bootstrap-probe
                grep -q '404 Not Found' /tmp/bootstrap-probe
                rm /tmp/bootstrap-probe
            ''')
            migration = compose("ps", "--all", "-q", "migrate", capture=True).decode().strip()
            migration_status = subprocess.check_output(
                ["docker", "inspect", "--format", "{{.State.Status}}:{{.State.ExitCode}}", migration], cwd=root, env=env,
            ).decode().strip()
            require(migration_status == "exited:0", "Migration must exit before the API starts")
            migration_count_sql = 'SELECT count(*) FROM dictatia."__EFMigrationsHistory"'
            migration_count = int(sql_as_admin(migration_count_sql))
            require(migration_count > 0, "Clean installation recorded no migrations")
            database_as_api = '''export PGPASSWORD=$(cat /run/secrets/postgres-app-password)
            exec psql -X -h 127.0.0.1 -U dictatia_app -d dictatia -Atv ON_ERROR_STOP=1 -c "$1"'''
            grants = run_service("postgres", "sh", "-ec", database_as_api, "sql", '''
                SELECT current_user, rolsuper, rolcreaterole, rolcreatedb, rolbypassrls,
                       has_database_privilege(current_database(), 'CREATE'),
                       has_database_privilege(current_database(), 'TEMP'),
                       has_database_privilege('postgres', 'CONNECT'),
                       has_schema_privilege('dictatia', 'CREATE'),
                       has_table_privilege('dictatia."__EFMigrationsHistory"', 'SELECT')
                FROM pg_roles WHERE rolname = current_user
            ''')
            require(grants == "dictatia_app|f|f|f|f|f|f|f|f|f", f"Unexpected application privileges: {grants}")
            if external:
                # Objects created later by the migration role must inherit the runtime data grants.
                sql_as_admin("SET ROLE dictatia_migrator; CREATE TABLE dictatia.grant_probe "
                             "(id bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY, value text NOT NULL)")
                run_service("postgres", "sh", "-ec", database_as_api, "sql",
                            "INSERT INTO dictatia.grant_probe (value) VALUES ('initial')")
                run_service("postgres", "sh", "-ec", database_as_api, "sql",
                            "UPDATE dictatia.grant_probe SET value = 'updated'")
                require(run_service("postgres", "sh", "-ec", database_as_api, "sql",
                                    "SELECT value FROM dictatia.grant_probe WHERE id = 1") == "updated",
                        "A future migration's table did not inherit runtime data grants")
                require(run_service("postgres", "sh", "-ec", database_as_api, "sql",
                                    "SELECT nextval('dictatia.grant_probe_id_seq')") == "2",
                        "A future migration's sequence did not inherit runtime usage grants")
                run_service("postgres", "sh", "-ec", database_as_api, "sql", "DELETE FROM dictatia.grant_probe")
                sql_as_admin("SET ROLE dictatia_migrator; DROP TABLE dictatia.grant_probe")
            compose("exec", "-T", "postgres", "sh", "-ec", '''
                export PGPASSWORD=$(cat /run/secrets/postgres-app-password)
                error=$(psql -X -h 127.0.0.1 -U dictatia_app -d dictatia -Atv ON_ERROR_STOP=1 \
                    -c 'CREATE TABLE dictatia.denied_probe (value integer)' 2>&1) && exit 1
                printf '%s' "$error" | grep -q 'permission denied'
            ''')
            compose("exec", "-T", "api", "sh", "-ec", '''
                test -r /run/secrets/ConnectionStrings__Postgres
                test ! -w /run/secrets/ConnectionStrings__Postgres
                test -r /run/secrets/AI__ActivitySummaries__ApiKey
                test ! -w /run/secrets/AI__ActivitySummaries__ApiKey
                test "$(LC_ALL=C ls -A /run/secrets)" = "AI__ActivitySummaries__ApiKey
ConnectionStrings__Postgres"
            ''')
            runtime_secret = compose("exec", "-T", "api", "cat", "/run/secrets/ConnectionStrings__Postgres", capture=True)
            require(b"Username=dictatia_app;" in runtime_secret
                    and database_passwords[1] in runtime_secret
                    and all(password not in runtime_secret for password in (database_passwords[0], database_passwords[2])),
                    "Runtime API credential is not isolated")
            require(run_service("api", "id", "-u") != "0", "API runs as root")
            require(run_service("web", "id", "-u") != "0", "Web runs as root")
            for tool in ("dotnet --list-runtimes", "ffmpeg -version", "ffprobe -version"):
                print(run_service("api", *tool.split()).splitlines()[0], flush=True)
            compose("exec", "-T", "api", "test", "-s", "/etc/ssl/certs/ca-certificates.crt")
            compose("exec", "-T", "api", "sh", "-ec",
                    'test -z "$(dotnet --list-sdks)" && test ! -e /app/appsettings.Development.json')
            for service in ("api", "web"):
                compose("exec", "-T", service, "sh", "-ec",
                        "for tool in node npm gcc make git; do if command -v \"$tool\"; then exit 1; fi; done")
            compose("exec", "-T", "web", "test", "-f", "/srv/index.html")
            for directory in ("keys", "private-note-audio"):
                ownership = run_service("api", "stat", "-c", "%u:%a", f"/var/lib/dictatia/{directory}")
                require(ownership == f"{run_service('api', 'id', '-u')}:700", f"Unexpected permissions for {directory}")
                compose("exec", "-T", "api", "test", "-w", f"/var/lib/dictatia/{directory}")
            expected_machine = {"amd64": "x86_64", "arm64": "aarch64"}[arch]
            for service in ("postgres", "api", "web"):
                # Inspect the running variant. Inspecting a multi-platform image can select the host variant.
                machine = run_service(service, "uname", "-m")
                require(machine == expected_machine, f"{service} runs as {machine}, expected {expected_machine}")
                cid = compose("ps", "-q", service, capture=True).decode().strip()
                container = json.loads(subprocess.check_output(
                    ["docker", "inspect", "--size", cid], cwd=root, env=env,
                ))[0]
                host = container["HostConfig"]
                if service != "web":
                    require(not host["PortBindings"], f"{service} has published ports")
                require(host["Memory"] == MEMORY_MIB[service] * 1024**2, f"{service} memory limit is not active")
                require(host["LogConfig"] == {"Type": "json-file", "Config": {"max-size": "7m", "max-file": "2"}},
                        f"{service} log rotation is not configured")
                print(f"{service}: linux/{arch} ({machine}), {container['SizeRootFs']} root filesystem bytes", flush=True)

            html, headers = request(browser, "/customers/example")
            require(b"<title>Dictatia</title>" in html and headers.get("Cache-Control") == "no-cache", "Invalid SPA response")
            require(headers.get("Strict-Transport-Security") == "max-age=31536000", "Missing HSTS")
            require(headers.get("X-Content-Type-Options") == "nosniff", "Missing MIME protection")
            require("frame-ancestors 'none'" in headers.get("Content-Security-Policy", ""), "Missing frame protection")
            require("microphone=(self)" in headers.get("Permissions-Policy", ""), "Microphone permission missing")
            asset = re.search(rb'src="(/assets/[^"]+\.js)"', html)
            require(asset, "No compiled script in SPA response")
            asset_path = asset.group(1).decode("ascii")
            asset_body, headers = request(browser, asset_path, headers={"Accept-Encoding": "identity"})
            require("immutable" in headers.get("Cache-Control", ""), "Asset cache policy missing")
            require(len(asset_body) > 512, "Static fixture cannot exercise Caddy compression")
            for encoding in ("gzip", "zstd"):
                compressed, encoded = request(browser, asset_path, headers={"Accept-Encoding": encoding})
                require(encoded.get("Content-Encoding") == encoding and len(compressed) < len(asset_body),
                        f"Static asset was not compressed with {encoding}")
                require("immutable" in encoded.get("Cache-Control", ""), "Encoded asset cache policy missing")
                if encoding == "gzip":
                    require(gzip.decompress(compressed) == asset_body, "Compressed static asset changed content")
            for path in ("/assets/missing.js", "/api/v1/missing", "/health/ready", "/health/live", "/openapi/v1.json", "/swagger/index.html"):
                request(browser, path, 404)
            if external:
                forged = {"X-Forwarded-For": "192.0.2.10", "X-Forwarded-Proto": "https",
                          "X-Forwarded-Host": "untrusted.example.test", "Forwarded": "proto=https"}
                request(anonymous, f"http://localhost:{host_port}/", 403, headers=forged)
                no_redirect = urllib.request.build_opener(urllib.request.ProxyHandler({}), NoRedirect())
                _, moved = request(no_redirect, f"http://localhost:{redirect_port}/customers/example", 308, headers=forged)
                require(moved.get("Location") == origin + "/customers/example", "Unexpected redirect origin")
                request(browser, "/api/v1/auth/csrf", headers={**forged, "X-Forwarded-Proto": "http"})
                compose("exec", "-T", "test-proxy", "sh", "-ec", '''
                    ! wget -S -O /dev/null --header='Host: localhost' --header='X-Forwarded-Proto: http' \
                        --header='X-Forwarded-For: 192.0.2.10' http://web:8080/ 2> /tmp/tls-probe
                    grep -q '403 Forbidden' /tmp/tls-probe
                    ! wget -S -O /dev/null --header='Host: localhost:1' --header='X-Forwarded-Proto: https' \
                        --header='X-Forwarded-For: 192.0.2.10' http://web:8080/ 2> /tmp/tls-probe
                    grep -q '421 Misdirected Request' /tmp/tls-probe
                    rm /tmp/tls-probe
                ''')
            status, _ = request(browser, "/api/v1/auth/bootstrap/status")
            require(not json.loads(status)["available"], "Network clients must see the login flow on a clean installation")
            for path, size in (("/api/v1/auth/login", 28_311_553), ("/api/v1/private-notes", 210_763_777)):
                if external:
                    # Probe the Caddy boundary from the authorized proxy transport.
                    # A proxy is allowed to wait for the body from its own client.
                    compose("exec", "-T", "test-proxy", "sh", "-ec", r'''
                        response=$(printf 'POST %s HTTP/1.1\r\nHost: %s\r\nX-Forwarded-Proto: https\r\nX-Forwarded-For: 192.0.2.10\r\nContent-Length: %s\r\nExpect: 100-continue\r\nConnection: close\r\n\r\n' \
                            "$1" "$2" "$3" | nc -w 8 web 8080)
                        printf '%s\n' "$response" | grep -q '^HTTP/1.1 413 '
                    ''', "request-limit", path, env["DICTATIA_PUBLIC_AUTHORITY"], str(size))
                    continue
                with_edge = http.client.HTTPSConnection("localhost", proxy_port if external else host_port, context=tls, timeout=20)
                try:
                    with_edge.putrequest("POST", path)
                    with_edge.putheader("Content-Length", str(size))
                    with_edge.putheader("Expect", "100-continue")
                    with_edge.endheaders()
                    require(with_edge.getresponse().status == 413, f"Edge body limit was not applied to {path}")
                finally:
                    with_edge.close()

            candidates = [json.dumps({
                "email": f"operator-{index}@example.test", "displayName": "Packaging smoke",
                "password": "Aa1!" + secrets.token_hex(20),
            }).encode() for index in range(2)]
            json_headers = {"Content-Type": "application/json"}
            request(anonymous, "/api/v1/auth/bootstrap", 404, candidates[0], json_headers)
            request(anonymous, "/api/v1/auth/BOOTSTRAP/", 404, candidates[0], json_headers)
            invalid_password = "MissingSymbol1234"
            rejected_bootstrap = subprocess.run(
                [*command, "exec", "-T", "api", "dictatia-bootstrap-owner"], cwd=root, env=env,
                input=json.dumps({
                    "email": "invalid-operator@example.test", "displayName": "Packaging smoke",
                    "password": invalid_password,
                }).encode(), capture_output=True,
            )
            require(rejected_bootstrap.returncode != 0 and b"HTTP status: 422" in rejected_bootstrap.stdout and
                    b"non-alphanumeric character" in rejected_bootstrap.stderr and
                    invalid_password.encode() not in rejected_bootstrap.stdout + rejected_bootstrap.stderr,
                    "Owner bootstrap failed to report safe password-policy guidance")
            barrier = Barrier(2)

            def nominate(candidate):
                barrier.wait()
                return subprocess.run([*command, "exec", "-T", "api", "dictatia-bootstrap-owner"],
                                      cwd=root, env=env, input=candidate, capture_output=True)

            with ThreadPoolExecutor(max_workers=2) as pool:
                results = list(pool.map(nominate, candidates))
            require(sorted(result.stdout.strip() for result in results)
                    == [b"Owner setup HTTP status: 201", b"Owner setup HTTP status: 409"],
                    "Concurrent operator bootstrap did not select a single owner")
            winners = [index for index, result in enumerate(results) if result.returncode == 0]
            require(len(winners) == 1 and results[winners[0]].stdout.strip().endswith(b"201"),
                    "Bootstrap exit codes did not identify a single owner")
            credentials = candidates[winners[0]]
            require(sql_as_admin('SELECT count(*) FROM dictatia."Users"') == "1", "Bootstrap persisted more than one user")
            bootstrap_log = compose("logs", "--no-color", "api", "web", capture=True)
            output = bootstrap_log + b"".join(result.stdout + result.stderr for result in results)
            require(not any(json.loads(candidate)["password"].encode() in output for candidate in candidates),
                    "Bootstrap printed an owner password")
            login = json.loads(credentials)
            del login["displayName"]
            login = json.dumps(login).encode()
            request(anonymous, "/api/v1/auth/login", 403, login, json_headers)
            token, _ = request(browser, "/api/v1/auth/csrf")
            require(any(cookie.name == "dictatia.csrf" and cookie.secure for cookie in jar), "Missing secure CSRF cookie")
            request(browser, "/api/v1/auth/login", 403, login, {**json_headers, "X-CSRF-TOKEN": "invalid"})
            request(browser, "/api/v1/auth/login", 204, login, {**json_headers, "X-CSRF-TOKEN": json.loads(token)["token"]})
            require(any(cookie.name == "dictatia.session" and cookie.secure for cookie in jar), "Missing secure session cookie")
            request(browser, "/api/v1/auth/me")
            capability, _ = request(browser, "/api/v1/ai/activity-summary/capability")
            require(json.loads(capability)["available"] is True,
                    "The packaged API did not bind its optional api.env settings and mounted credential")
            status, _ = request(browser, "/api/v1/auth/bootstrap/status")
            require(not json.loads(status)["available"], "Bootstrap remained open after claiming the instance")

            buffer = io.BytesIO()
            with wave.open(buffer, "wb") as audio:
                audio.setparams((1, 2, 8000, 8000, "NONE", "not compressed"))
                audio.writeframes(b"\x00\x00" * 8000)
            clip = buffer.getvalue()
            token, _ = request(browser, "/api/v1/auth/csrf")
            def upload(content, expected):
                boundary = uuid.uuid4().hex
                payload = (
                    f'--{boundary}\r\nContent-Disposition: form-data; name="audio"; filename="smoke.wav"\r\n'
                    "Content-Type: audio/wav\r\n\r\n"
                ).encode() + content + f"\r\n--{boundary}--\r\n".encode()
                return request(browser, "/api/v1/private-notes", expected, payload, {
                    "Content-Type": f"multipart/form-data; boundary={boundary}",
                    "X-CSRF-TOKEN": json.loads(token)["token"],
                    "Idempotency-Key": uuid.uuid4().hex,
                })[0]

            note = upload(clip, 201)
            upload(b"not a wave", 422)
            upload(clip.ljust(26_214_401, b"\0"), 413)
            audio_path = f"/api/v1/private-notes/{json.loads(note)['id']}/audio"
            request(anonymous, audio_path, 401)
            mp3, headers = request(browser, audio_path + "?format=mp3")
            require(mp3 and headers.get_content_type() == "audio/mpeg", "FFmpeg conversion failed")
            def signed_in_request(*args, **kwargs):
                return request(browser, *args, **kwargs)

            verify_optimistic_concurrency(signed_in_request, sql_as_admin, json.loads(token)["token"], json.loads(note))
            print(f"Optimistic concurrency passed ({mode}): original ETags, consecutive edits and stale rejection.", flush=True)
            browser_path = os.environ.get("DICTATIA_SMOKE_BROWSER_EXECUTABLE")
            if external and browser_path:
                verify_browser(browser_path, origin, json.loads(credentials), configure_tiles)

            compose("up", "-d", "--no-build", "--force-recreate", "--wait", "--wait-timeout", "240")
            require(int(sql_as_admin(migration_count_sql)) == migration_count, "Recreating the stack changed migration history")
            request(browser, "/api/v1/auth/me")
            original, _ = request(browser, audio_path)
            require(original == clip, "Original audio or note lost after recreation")
            require(certificate == run_service(tls_host, "cat", "/data/caddy/pki/authorities/local/root.crt"), "TLS state changed")

            if external:
                # Use a separate cookie jar and vary identities to exercise the source-IP bucket.
                unauthenticated = urllib.request.build_opener(urllib.request.ProxyHandler({}), urllib.request.HTTPSHandler(context=tls),
                                                             urllib.request.HTTPCookieProcessor(http.cookiejar.CookieJar()))
                token, _ = request(unauthenticated, "/api/v1/auth/csrf")
                for index in range(31):
                    bad_login = json.dumps({"email": f"fixture-{index}@example.test", "password": "Fixture-invalid-1!"}).encode()
                    _, limit_headers = request(unauthenticated, "/api/v1/auth/login", 429 if index == 30 else 401, bad_login, {
                        **json_headers, "X-CSRF-TOKEN": json.loads(token)["token"],
                        "X-Forwarded-For": f"192.0.2.{index + 20}",
                        "Forwarded": f"for=192.0.2.{index + 20};proto=http;host=untrusted.example.test",
                        "X-Forwarded-Proto": "http", "X-Forwarded-Host": "untrusted.example.test",
                    })
                require(int(limit_headers.get("Retry-After", "0")) > 0, "Missing rate-limit retry time")
                # The API container is a second transport peer of the test proxy.
                compose("exec", "-T", "api", "sh", "-ec", '''
                    jar=$(mktemp)
                    trap 'rm -f "$jar"' EXIT
                    proxy() { curl -ksS --noproxy '*' --resolve "localhost:8443:$peer" "$@"; }
                    peer=$1
                    base=https://localhost:8443/api/v1/auth
                    csrf=$(proxy --fail --cookie-jar "$jar" "$base/csrf")
                    token=$(printf '%s' "$csrf" | sed -n 's/.*"token":"\\([A-Za-z0-9_-]*\\)".*/\\1/p')
                    status=$(proxy --cookie "$jar" --header "X-CSRF-TOKEN: $token" \\
                        --header 'Content-Type: application/json' --output /dev/null --write-out '%{http_code}' \\
                        --data '{"email":"second-peer@example.test","password":"Fixture-invalid-1!"}' "$base/login")
                    test "$status" = 401
                ''', "second-peer", proxy_address)

            compose("exec", "-T", "api", "sh", "-ec", '''
                for directory in keys private-note-audio; do
                    path=/var/lib/dictatia/$directory
                    test -n "$(find "$path" -type f -print -quit)"
                    test -z "$(find "$path" -type f \\( ! -user "$(id -u)" -o -perm /077 \\) -print -quit)"
                done
            ''')
            first_origin = "https://tiles.example.test"
            first_url = first_origin + "/{z}/{x}/{y}.png"
            credit = 'Fictional "Terrain" & Maps'
            configure_tiles(first_url, credit)
            check_tiles(first_url, credit, first_origin)
            second_origin = "https://other-tiles.example.test:8443"
            second_url = second_origin + "/raster/{z}/{x}/{y}.png"
            configure_tiles(second_url, "Fictional secondary provider")
            check_tiles(second_url, "Fictional secondary provider", second_origin)
            configure_tiles(second_url + "?key=fixture-only", "Fictional secondary provider")
            check_tiles(invalid=True)
            configure_tiles(second_url.replace(":8443", ":8443\n"), "Fictional secondary provider")
            check_tiles(invalid=True)
            configure_tiles("", "")
            check_tiles()
            print(f"Runtime map configuration passed ({mode}): disabled default, provider changes, serialization and CSP.", flush=True)
            print(f"Production smoke passed ({mode}): HTTPS, proxy trust, bootstrap, database privileges, audio and recreation.", flush=True)
        except (RuntimeError, OSError, subprocess.CalledProcessError):
            compose("ps", check=False)
            raise
        finally:
            # This project and all of its volumes were created only for this run.
            compose("down", "--volumes", "--remove-orphans")


if __name__ == "__main__":
    if (len(sys.argv) not in (4, 5) or sys.argv[1] not in ("amd64", "arm64")
            or len(sys.argv) == 5 and sys.argv[4] not in ("external-proxy", "caddy-tls")):
        raise SystemExit("Usage: smoke.py amd64|arm64 API_IMAGE WEB_IMAGE [external-proxy|caddy-tls]")
    for mode in sys.argv[4:] or ("external-proxy", "caddy-tls"):
        smoke(*sys.argv[1:4], mode)
