"""Smoke the actual production images in a disposable, isolated Compose project."""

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
from pathlib import Path

MEMORY_MIB = {"postgres": 512, "api": 768, "web": 128}


def require(condition, message):
    if not condition:
        raise RuntimeError(message)


def smoke(arch, api_image, web_image):
    project = "dictatia-package-smoke-" + uuid.uuid4().hex[:12]
    with tempfile.TemporaryDirectory(prefix=project + "-") as folder:
        root = Path(folder)
        shutil.copyfile(Path(__file__).with_name("compose.yaml"), root / "compose.yaml")
        (root / "platform.yaml").write_text(
            "services:\n" + "".join(f"  {service}:\n    platform: linux/{arch}\n" for service in ("postgres", "api", "web")),
            encoding="utf-8",
        )
        secret_dir = root / "secrets" / "api"
        secret_dir.mkdir(parents=True)
        db_password = secrets.token_hex(24)
        password_file = secret_dir.parent / "postgres-password"
        password_file.write_text(db_password, encoding="ascii")
        password_file.chmod(0o600)
        connection = secret_dir / "ConnectionStrings__Postgres"
        connection.write_text(
            f"Host=postgres;Database=dictatia;Username=dictatia;Password={db_password};GSS Encryption Mode=Disable",
            encoding="ascii",
        )
        # Only this private temporary project mounts the fixture secret directory.
        connection.chmod(0o444)
        secret_dir.chmod(0o755)
        with socket.socket() as listener:
            listener.bind(("127.0.0.1", 0))
            host_port = listener.getsockname()[1]
        origin = f"https://localhost:{host_port}"
        env = {
            key: value for key, value in os.environ.items()
            if not key.startswith(("COMPOSE_", "DICTATIA_"))
        }
        env.update(
            DICTATIA_API_IMAGE=api_image,
            DICTATIA_WEB_IMAGE=web_image,
            DICTATIA_SITE_ADDRESS="https://localhost",
            DICTATIA_PUBLIC_APP_URL=origin,
            DICTATIA_HOST_PORT=str(host_port),
            DICTATIA_CADDY_TLS_DIRECTIVE="tls internal",
            DICTATIA_POSTGRES_PASSWORD_FILE="./secrets/postgres-password",
            DICTATIA_API_SECRETS_DIR="./secrets/api",
            DICTATIA_DB_MEMORY_LIMIT=f"{MEMORY_MIB['postgres']}m",
            DICTATIA_API_MEMORY_LIMIT=f"{MEMORY_MIB['api']}m",
            DICTATIA_WEB_MEMORY_LIMIT=f"{MEMORY_MIB['web']}m",
            DICTATIA_LOG_MAX_SIZE="7m",
            DICTATIA_LOG_MAX_FILES="2",
        )
        command = ["docker", "compose", "-p", project, "-f", "compose.yaml", "-f", "platform.yaml"]

        def compose(*args, capture=False, check=True):
            return subprocess.run(
                [*command, *args], cwd=root, env=env, check=check, capture_output=capture,
            ).stdout

        def run_service(service, *args):
            return compose("exec", "-T", service, *args, capture=True).decode().strip()

        def request(client, path, expected=200, data=None, headers=None):
            req = urllib.request.Request(origin + path, data=data, headers=headers or {})
            try:
                response = client.open(req, timeout=20)
            except urllib.error.HTTPError as error:
                response = error
            with response:
                require(response.status == expected, f"{path}: expected {expected}, received {response.status}")
                return response.read(), response.headers

        try:
            compose("config", "--quiet")
            compose("up", "-d", "--no-build", "--wait", "--wait-timeout", "240")
            certificate = run_service("web", "cat", "/data/caddy/pki/authorities/local/root.crt")
            tls = ssl.create_default_context(cadata=certificate)
            jar = http.cookiejar.CookieJar()
            browser = urllib.request.build_opener(
                urllib.request.ProxyHandler({}), urllib.request.HTTPSHandler(context=tls),
                urllib.request.HTTPCookieProcessor(jar),
            )
            anonymous = urllib.request.build_opener(urllib.request.ProxyHandler({}), urllib.request.HTTPSHandler(context=tls))

            require(run_service("postgres", "psql", "-U", "dictatia", "-d", "dictatia", "-Atc",
                                "select extname from pg_extension where extname = 'pg_trgm'") == "pg_trgm", "pg_trgm not installed")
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
            asset = re.search(rb'src="(/assets/[^"]+\.js)"', html)
            require(asset, "No compiled script in SPA response")
            _, headers = request(browser, asset.group(1).decode("ascii"))
            require("immutable" in headers.get("Cache-Control", ""), "Asset cache policy missing")
            for path in ("/assets/missing.js", "/api/v1/missing", "/health/ready", "/openapi/v1.json"):
                request(browser, path, 404)
            status, _ = request(browser, "/api/v1/auth/bootstrap/status")
            require(json.loads(status)["available"], "Clean database did not allow bootstrap")

            credentials = json.dumps({
                "email": "operator@example.test",
                "displayName": "Packaging smoke",
                "password": "Aa1!" + secrets.token_hex(20),
            }).encode()
            json_headers = {"Content-Type": "application/json"}
            request(anonymous, "/api/v1/auth/bootstrap", 403, credentials, json_headers)
            token, _ = request(browser, "/api/v1/auth/csrf")
            request(browser, "/api/v1/auth/bootstrap", 201, credentials,
                    {**json_headers, "X-CSRF-TOKEN": json.loads(token)["token"]})
            require(any(cookie.name == "dictatia.session" and cookie.secure for cookie in jar), "Missing secure session cookie")
            request(browser, "/api/v1/auth/me")
            status, _ = request(browser, "/api/v1/auth/bootstrap/status")
            require(not json.loads(status)["available"], "Bootstrap remained open after claiming the instance")

            buffer = io.BytesIO()
            with wave.open(buffer, "wb") as audio:
                audio.setparams((1, 2, 8000, 8000, "NONE", "not compressed"))
                audio.writeframes(b"\x00\x00" * 8000)
            clip = buffer.getvalue()
            boundary = uuid.uuid4().hex
            payload = (
                f'--{boundary}\r\nContent-Disposition: form-data; name="audio"; filename="smoke.wav"\r\n'
                "Content-Type: audio/wav\r\n\r\n"
            ).encode() + clip + f"\r\n--{boundary}--\r\n".encode()
            token, _ = request(browser, "/api/v1/auth/csrf")
            note, _ = request(browser, "/api/v1/private-notes", 201, payload, {
                "Content-Type": f"multipart/form-data; boundary={boundary}",
                "X-CSRF-TOKEN": json.loads(token)["token"],
                "Idempotency-Key": uuid.uuid4().hex,
            })
            audio_path = f"/api/v1/private-notes/{json.loads(note)['id']}/audio"
            request(anonymous, audio_path, 401)
            mp3, headers = request(browser, audio_path + "?format=mp3")
            require(mp3 and headers.get_content_type() == "audio/mpeg", "FFmpeg conversion failed")

            compose("up", "-d", "--no-build", "--force-recreate", "--wait", "--wait-timeout", "240")
            request(browser, "/api/v1/auth/me")
            original, _ = request(browser, audio_path)
            require(original == clip, "Original audio or note lost after recreation")
            require(certificate == run_service("web", "cat", "/data/caddy/pki/authorities/local/root.crt"), "TLS state changed")
            print("Production smoke passed: HTTPS, SPA/API, PostgreSQL, secure session, private audio and recreation.", flush=True)
        except (RuntimeError, subprocess.CalledProcessError):
            compose("ps", check=False)
            raise
        finally:
            # This project and all of its volumes were created only for this run.
            compose("down", "--volumes", "--remove-orphans")


if __name__ == "__main__":
    if len(sys.argv) != 4 or sys.argv[1] not in ("amd64", "arm64"):
        raise SystemExit("Usage: smoke.py amd64|arm64 API_IMAGE WEB_IMAGE")
    smoke(*sys.argv[1:])
