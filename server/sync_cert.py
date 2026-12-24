"""Copy a renewed, trusted TLS pair to the two Yunqiao services on Rocky Linux."""
import json
import os
import secrets
import shutil
import ssl
import subprocess
import sys
import tempfile
import time
from pathlib import Path

DEST = Path("/etc/yunqiao")
FILES = ("fullchain.pem", "privkey.pem")
UNITS = ("yunqiao.service", "yunqiao-relay.service")
ACTIVE = ".tls-active"
OPENSSL = "/usr/bin/openssl"


def run(*args, timeout=10):
    subprocess.run(args, check=True, timeout=timeout, stdin=subprocess.DEVNULL,
                   stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)


def validate(pair, host):
    cert, key = (str(pair / name) for name in FILES)
    # A non-interactive key load also checks that the leaf and key match.
    ssl.SSLContext(ssl.PROTOCOL_TLS_SERVER).load_cert_chain(cert, key, password=b"")
    run(OPENSSL, "x509", "-in", cert, "-noout", "-checkend", "86400")
    run(OPENSSL, "verify", "-purpose", "sslserver", "-verify_hostname", host,
        "-untrusted", cert, cert)


def sync_dir():
    fd = os.open(DEST, os.O_RDONLY | os.O_DIRECTORY)
    try:
        os.fsync(fd)
    finally:
        os.close(fd)


def stage(data):
    directory = Path(tempfile.mkdtemp(prefix=".tls-pair-", dir=DEST))
    try:
        for name, content in zip(FILES, data):
            path = directory / name
            with path.open("xb") as out:
                out.write(content)
                out.flush()
                shutil.chown(path, "root", "yqtls")
                path.chmod(0o640)
                os.fsync(out.fileno())
        shutil.chown(directory, "root", "yqtls")
        directory.chmod(0o750)
        return directory
    except Exception:
        discard(directory)
        raise


def discard(directory):
    for name in FILES:
        (directory / name).unlink(missing_ok=True)
    directory.rmdir()


def publish_link(path, relative_target):
    tmp = DEST / (".tls-link-" + secrets.token_hex(10))
    try:
        tmp.symlink_to(relative_target)
        os.replace(tmp, path)
        sync_dir()
    finally:
        tmp.unlink(missing_ok=True)


def migrate(current):
    # First run only. Both old paths keep pointing at the same contents until
    # the shared pointer changes. Interrupted migrations resume safely.
    active = DEST / ACTIVE
    if not active.is_symlink():
        publish_link(active, stage(current).name)
    old = active.resolve(strict=True)
    if old.parent != DEST or not old.name.startswith(".tls-pair-") or read_pair(old) != current:
        raise RuntimeError("unexpected certificate layout")
    for name in FILES:
        path = DEST / name
        rel = str(Path(ACTIVE) / name)
        if not path.is_symlink() or os.readlink(path) != rel:
            publish_link(path, rel)
    return old


def require_active():
    for unit in UNITS:
        run("/usr/bin/systemctl", "is-active", "--quiet", unit)


def restart():
    run("/usr/bin/systemctl", "restart", *UNITS, timeout=40)
    time.sleep(3)
    require_active()


def read_pair(directory):
    return tuple((directory / name).read_bytes() for name in FILES)


def sync():
    cfg = json.loads((DEST / "app.json").read_text(encoding="utf-8"))
    source = Path(cfg["cert_source"])
    if not source.is_absolute() or source.resolve() == DEST:
        raise ValueError("expected a separate absolute certificate directory")
    incoming = read_pair(source)
    current = read_pair(DEST)
    if incoming == current:
        return "unchanged"
    new = stage(incoming)
    try:
        validate(new, cfg["sni"])
        require_active()
        old = migrate(current)
        try:
            publish_link(DEST / ACTIVE, new.name)
            restart()
        except Exception:
            publish_link(DEST / ACTIVE, old.name)
            restart()
            raise
    finally:
        if (DEST / ACTIVE).resolve() != new:
            discard(new)
    discard(old)
    return "renewed"


if __name__ == "__main__":
    os.umask(0o077)
    try:
        print("Yunqiao TLS", sync())
    except Exception as exc:
        print("Yunqiao TLS sync failed", type(exc).__name__, file=sys.stderr)
        sys.exit(1)
