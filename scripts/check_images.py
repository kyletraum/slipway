#!/usr/bin/env python3
"""Start the built images as one hosted demo would, and use it as a visitor does.

A build that finishes says little: the page can be missing from the API's image, or the containers may
not start side by side. This starts PostgreSQL, the Migrator and the API on one shared network, with
nothing to order them and everything restarted if it exits, as Azure Container Apps does. It needs only
Docker, uses no named volume, and removes what it started.

The app's two containers also get the limits of the local deployment, which Azure does not offer: a
read-only file system and no privileges. An image that runs under them runs without them too.

    python scripts/check_images.py [<api image> <migrator image>]      # default: api:latest migrator:latest
"""
import http.client
import json
import re
import secrets
import subprocess
import sys
import time
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
READY_WITHIN = 90  # seconds
STAYS_UP_FOR = 5


def constant(path: str, name: str) -> str:
    """A name the code already holds, so that this script does not spell it out again."""
    found = re.search(rf'const string {name} = "([^"]+)"', (ROOT / path).read_text(encoding="utf-8"))
    if not found:
        raise SystemExit(f"images: {name} is not in {path}")
    return found.group(1)


def docker(*args: str) -> str:
    done = subprocess.run(["docker", *args], capture_output=True, text=True, encoding="utf-8", errors="replace")
    if done.returncode:
        raise RuntimeError(f"docker {args[0]} failed: {done.stderr.strip()}")
    return done.stdout.strip() or done.stderr.strip()


class Visitor:
    """A browser's part: it keeps cookies, and comes through the platform's HTTPS proxy."""

    def __init__(self, port: int):
        self.port, self.cookies = port, {}

    def ask(self, method: str, path: str, body=None, **headers: str):
        connection = http.client.HTTPConnection("127.0.0.1", self.port, timeout=10)
        try:
            connection.request(method, path, None if body is None else json.dumps(body), {
                "Host": "localhost",
                "X-Forwarded-Proto": "https",
                "X-Forwarded-For": "203.0.113.7",
                "Content-Type": "application/json",
                "Cookie": "; ".join(f"{k}={v}" for k, v in self.cookies.items()),
                **headers,
            })
            answer = connection.getresponse()
            for name, value in answer.getheaders():
                if name.lower() == "set-cookie":
                    key, _, rest = value.partition("=")
                    self.cookies[key] = rest.split(";")[0]
            return answer.status, answer.getheader("Content-Type") or "", answer.read().decode("utf-8", "replace")
        finally:
            connection.close()


def expect(what: str, holds: bool, saw="") -> None:
    print(f"images: {'ok  ' if holds else 'FAIL'} {what}")
    if not holds:
        raise AssertionError(f"{what} {str(saw)[:300]}")


def start(run: str, api: str, migrator: str, environment: str = "Demo", mailbox: bool = False) -> int:
    """Returns the app's port. A mailbox takes every email the app sends, and delivers none."""
    slug = constant("src/Naming/AppNames.cs", "Slug")
    postgres = "{}:{}@sha256:{}".format(
        *(constant("src/AppHost/PostgresImage.cs", part) for part in ("Repository", "Tag", "Sha256")))
    owner, login = secrets.token_hex(16), secrets.token_hex(16)
    server = f"Host=localhost;Port=5432;Database={slug}_dev"
    # The setup code uses 29 letters of an alphabet without i, l and o.
    setup_code = "".join(secrets.choice("abcdefghjkmnpqrstuvwxyz") for _ in range(29))

    group = ("--label", f"com.docker.compose.project={run}")  # one heading in Docker Desktop
    docker("run", "-d", "--name", f"{run}-postgres", *group, "--restart", "always", "--cpus", "0.25", "--memory", "512m",
           "-p", "127.0.0.1:0:8080", *(("-p", "127.0.0.1:0:8025") if mailbox else ()), "-e", f"POSTGRES_PASSWORD={owner}",
           "-e", "POSTGRES_HOST_AUTH_METHOD=" + constant("src/AppHost/PostgresImage.cs", "HostAuthMethod"),
           "-e", "POSTGRES_INITDB_ARGS=" + constant("src/AppHost/PostgresImage.cs", "InitDbArgs"), postgres)
    shared = (*group, "--network", f"container:{run}-postgres", "--restart", "always", "-e", f"DOTNET_ENVIRONMENT={environment}")
    limits = ("--read-only", "--tmpfs", "/tmp:size=64m", "--cap-drop", "ALL", "--security-opt", "no-new-privileges:true")
    # Container Apps restarts whatever exits, so the Migrator waits after its work instead of repeating it.
    docker("run", "-d", "--name", f"{run}-migrator", *shared, *limits, "--cpus", "0.25", "--memory", "512m",
           "-e", f"ConnectionStrings__app={server};Username=postgres;Password={owner}",
           "-e", f"DatabaseLogins__ApiPassword={login}",
           "--entrypoint", "sh", migrator, "-c", "dotnet /app/Migrator.dll && exec sleep infinity")
    mail = ()
    if mailbox:
        image = "{}:{}@sha256:{}".format(
            *(constant("src/AppHost/MailboxImage.cs", part) for part in ("Repository", "Tag", "Sha256")))
        docker("run", "-d", "--name", f"{run}-mailbox", *group, "--network", f"container:{run}-postgres", "--restart", "always",
               "--memory", "256m", "-e", "MP_DISABLE_VERSION_CHECK=true", image)
        mail = ("-e", "Email__Host=localhost", "-e", "Email__Port=1025", "-e", "Email__Security=None",
                "-e", f"Email__From={slug}@example.com", "-e", "Demo__TellAddress=owner@example.com")
    docker("run", "-d", "--name", f"{run}-api", *shared, *limits, "--cpus", "0.5", "--memory", "1g",
           "-e", f"ConnectionStrings__app={server};Username={slug}_api;Password={login}",
           "-e", f"Enrollment__SetupCode={setup_code}", "-e", "AllowedHosts=localhost",
           "-e", "Auth__AllowedOrigins=https://localhost", "-e", "Proxy__Trusted=true", *mail, api)
    return int(docker("port", f"{run}-postgres", "8080/tcp").splitlines()[0].rsplit(":", 1)[1])


def wait_until_ready(visitor: Visitor) -> None:
    began = time.monotonic()
    saw = None
    while time.monotonic() - began < READY_WITHIN:
        try:
            saw = visitor.ask("GET", "/api/v1/auth/state")
            if saw[0] == 200:
                print(f"images: ready after {time.monotonic() - began:.0f} s")
                return
        except (OSError, http.client.HTTPException) as error:
            saw = error
        time.sleep(1)
    raise AssertionError(f"not ready after {READY_WITHIN} s: {saw}")


def check(run: str, visitor: Visitor) -> None:
    status, kind, page = visitor.ask("GET", "/")
    script = re.search(r'<script[^>]+src="([^"]+)"', page)
    expect("the API's image holds the page", status == 200 and "text/html" in kind and script is not None, (status, page))
    status, kind, _ = visitor.ask("GET", script.group(1))
    expect("and the page's script", status == 200 and "javascript" in kind, (status, kind))

    status, _, body = visitor.ask("POST", "/api/v1/auth/demo", {})
    expect("a visitor comes in without an account", status == 200, (status, body))
    status, _, body = visitor.ask("GET", "/api/v1/events")
    events = json.loads(body) if status == 200 else []
    expect("and finds the sample events", len(events) > 0, (status, body))

    token = json.loads(visitor.ask("GET", "/api/v1/auth/csrf-token")[2])["token"]
    event = {**events[0], "title": "Changed by a visitor"}
    # Changing takes a confirmed address, and this copy sends no email.
    status, _, body = visitor.ask("PUT", f"/api/v1/events/{event['id']}", event, **{"X-CSRF-TOKEN": token})
    expect("and cannot change one", status == 403, (status, body))

    # The API shares the database's machine, which the image trusts by default. Its own login would then limit nothing.
    open_door = subprocess.run(["docker", "exec", f"{run}-postgres", "psql", "-w", "-h", "127.0.0.1", "-U", "postgres",
                                "-c", "SELECT 1"], capture_output=True, text=True, encoding="utf-8", errors="replace")
    expect("the database asks for a password, even next door",
           open_door.returncode != 0 and "no password supplied" in open_door.stderr, open_door.stdout + open_door.stderr)

    time.sleep(STAYS_UP_FOR)
    for part in ("postgres", "migrator", "api"):
        saw = docker("inspect", "--format", "{{.State.Running}} {{.RestartCount}}", f"{run}-{part}")
        expect(f"the {part} container is running, and never restarted", saw == "true 0", saw)
    for part in ("migrator", "api"):
        user = docker("inspect", "--format", "{{.Config.User}}", f"{run}-{part}")
        expect(f"the {part} does not run as root", user not in ("", "0", "root"), user)
        write = subprocess.run(["docker", "exec", "-u", "0", f"{run}-{part}", "sh", "-c", "echo x > /app/planted"],
                               capture_output=True, text=True, encoding="utf-8", errors="replace")
        expect(f"and cannot change the {part}'s own files", write.returncode != 0 and "Read-only" in write.stderr, write.stderr)


def main() -> int:
    images = sys.argv[1:] or ["api:latest", "migrator:latest"]
    if len(images) != 2:
        print(__doc__.strip().splitlines()[-1].strip(), file=sys.stderr)
        return 2
    run = f"{constant('src/Naming/AppNames.cs', 'Slug')}-check-{secrets.token_hex(4)}"
    try:
        port = start(run, *images)
        visitor = Visitor(port)
        wait_until_ready(visitor)
        check(run, visitor)
        return 0
    except (AssertionError, RuntimeError) as error:
        print(f"images: {error}", file=sys.stderr)
        for part in ("postgres", "migrator", "api"):
            logs = subprocess.run(["docker", "logs", "--tail", "25", f"{run}-{part}"],
                                  capture_output=True, text=True, encoding="utf-8", errors="replace")
            print(f"--- {part}\n{logs.stdout}{logs.stderr}", file=sys.stderr)
        return 1
    finally:
        # -v takes the unnamed volume PostgreSQL's image declares, and no other.
        for part in ("api", "migrator", "postgres"):
            subprocess.run(["docker", "rm", "-f", "-v", f"{run}-{part}"], capture_output=True)


if __name__ == "__main__":
    raise SystemExit(main())
