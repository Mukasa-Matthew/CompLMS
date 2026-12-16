"""Experimental independent recovery anchor. Not integrated with LabMonitor dispatch.

Provision a private SQLite file with `python anchor.py init /absolute/path`; the serving
process will not create or repair it. Protect the file from application-server restores.
"""
import argparse
import hmac
import hashlib
import json
import os
from pathlib import Path
import re
import sqlite3
import ssl
import uuid
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer

MAX_COUNTER = 2**63 - 1
MAX_BODY = 65536


def normalize(value):
    if not isinstance(value, dict) or set(value) != {"installation", "epoch", "sequence", "generation", "revoked", "keyHash"}:
        raise ValueError("invalid state")
    for name in ("installation", "generation"):
        if not isinstance(value[name], str) or str(uuid.UUID(value[name])) != value[name]:
            raise ValueError("invalid identity")
    for name in ("epoch", "sequence"):
        if type(value[name]) is not int or not 0 <= value[name] <= MAX_COUNTER:
            raise ValueError("invalid counter")
    revoked = value["revoked"]
    if not isinstance(revoked, list) or len(revoked) > 256 or any(not isinstance(k, str) or not re.fullmatch(r"[0-9A-F]{64}", k) for k in revoked) or revoked != sorted(set(revoked)):
        raise ValueError("invalid revocation list")
    if not isinstance(value["keyHash"], str) or not re.fullmatch(r"[0-9A-F]{64}", value["keyHash"]):
        raise ValueError("invalid key state commitment")
    return value


def connect(path):
    # mode=rw prevents an unavailable or missing anchor from becoming a fresh one.
    db = sqlite3.connect(f"{Path(path).as_uri()}?mode=rw", uri=True, timeout=5, isolation_level=None)
    db.execute("PRAGMA synchronous=FULL")
    return db


def initialize(path, installation):
    installation = str(uuid.UUID(installation))
    if not os.path.isabs(path):
        raise ValueError("state path must be absolute")
    fd = os.open(path, os.O_CREAT | os.O_EXCL | os.O_WRONLY, 0o600)
    os.close(fd)
    try:
        with connect(path) as db:
            db.execute("CREATE TABLE anchor (id INTEGER PRIMARY KEY CHECK(id=1), installation TEXT NOT NULL, epoch INTEGER NOT NULL, sequence INTEGER NOT NULL, generation TEXT NOT NULL, key_hash TEXT NOT NULL)")
            db.execute("CREATE TABLE revoked (key_id TEXT PRIMARY KEY NOT NULL)")
            db.execute("INSERT INTO anchor VALUES (1, ?, 0, 0, ?, ?)", (installation, str(uuid.UUID(int=0)), hashlib.sha256(b'').hexdigest().upper()))
        parent = os.open(os.path.dirname(path), os.O_RDONLY | os.O_DIRECTORY)
        try:
            os.fsync(parent)
        finally:
            os.close(parent)
    except BaseException:
        # Preserve the unusable file for inspection; never silently initialize over it.
        raise


def read(db):
    row = db.execute("SELECT installation,epoch,sequence,generation,key_hash FROM anchor WHERE id=1").fetchone()
    if row is None:
        raise ValueError("anchor missing")
    state = dict(zip(("installation", "epoch", "sequence", "generation", "keyHash"), row))
    state["revoked"] = [r[0] for r in db.execute("SELECT key_id FROM revoked ORDER BY key_id")]
    return normalize(state)


def update(path, expected, desired):
    expected, desired = normalize(expected), normalize(desired)
    if desired["installation"] != expected["installation"] or desired["epoch"] < expected["epoch"] or desired["sequence"] < expected["sequence"]:
        raise ValueError("non-monotonic update")
    if desired["generation"] != expected["generation"] and desired["epoch"] <= expected["epoch"]:
        raise ValueError("generation requires a new epoch")
    if not set(expected["revoked"]).issubset(desired["revoked"]) or (desired["revoked"] != expected["revoked"] and desired["sequence"] <= expected["sequence"]):
        raise ValueError("revocations cannot be removed or changed without a new sequence")
    if desired["keyHash"] != expected["keyHash"] and desired["sequence"] <= expected["sequence"]:
        raise ValueError("key state changes require a new sequence")
    with connect(path) as db:
        db.execute("BEGIN IMMEDIATE")
        current = read(db)
        if current == desired:
            db.execute("COMMIT")
            return current
        if current != expected:
            db.execute("ROLLBACK")
            return None
        db.execute("UPDATE anchor SET epoch=?, sequence=?, generation=?, key_hash=? WHERE id=1", (desired["epoch"], desired["sequence"], desired["generation"], desired["keyHash"]))
        db.executemany("INSERT INTO revoked(key_id) VALUES (?)", [(k,) for k in desired["revoked"] if k not in expected["revoked"]])
        db.execute("COMMIT")
        return desired


def no_duplicates(pairs):
    result = {}
    for key, value in pairs:
        if key in result:
            raise ValueError("duplicate property")
        result[key] = value
    return result


class Handler(BaseHTTPRequestHandler):
    server_version = "RecoveryAnchor"
    sys_version = ""

    def setup(self):
        super().setup()
        self.connection.settimeout(10)

    def log_message(self, format, *args):
        pass  # Never log authorization headers or request bodies.

    def answer(self, status, payload):
        data = json.dumps(payload, separators=(",", ":")).encode()
        self.send_response(status)
        self.send_header("Content-Type", "application/json")
        self.send_header("Cache-Control", "no-store")
        self.send_header("Content-Length", str(len(data)))
        self.end_headers()
        self.wfile.write(data)

    def authorized(self):
        supplied = self.headers.get("Authorization", "")
        return hmac.compare_digest(supplied.encode(), ("Bearer " + self.server.token).encode())

    def do_GET(self):
        if not self.authorized():
            return self.answer(401, {"error": "unauthorized"})
        if self.path != "/v1/anchor":
            return self.answer(404, {"error": "not found"})
        try:
            with connect(self.server.state_path) as db:
                self.answer(200, read(db))
        except (sqlite3.Error, OSError, ValueError):
            self.answer(503, {"error": "anchor unavailable"})

    def do_POST(self):
        if not self.authorized():
            return self.answer(401, {"error": "unauthorized"})
        if self.path != "/v1/anchor/compare-and-set":
            return self.answer(404, {"error": "not found"})
        try:
            length = int(self.headers.get("Content-Length", "-1"))
            if not 0 < length <= MAX_BODY:
                raise ValueError("invalid length")
            payload = json.loads(self.rfile.read(length), object_pairs_hook=no_duplicates)
            if not isinstance(payload, dict) or set(payload) != {"expected", "desired"}:
                raise ValueError("invalid request")
            result = update(self.server.state_path, payload["expected"], payload["desired"])
            self.answer(200 if result else 409, result or {"error": "state changed"})
        except (ValueError, TypeError, json.JSONDecodeError, UnicodeDecodeError):
            self.answer(400, {"error": "invalid request"})
        except (sqlite3.Error, OSError):
            self.answer(503, {"error": "anchor unavailable"})


def main():
    parser = argparse.ArgumentParser()
    sub = parser.add_subparsers(dest="command", required=True)
    init = sub.add_parser("init")
    init.add_argument("path")
    init.add_argument("installation")
    serve = sub.add_parser("serve")
    serve.add_argument("path")
    serve.add_argument("--host", default="127.0.0.1")
    serve.add_argument("--port", type=int, default=8098)
    serve.add_argument("--cert")
    serve.add_argument("--key")
    args = parser.parse_args()
    if args.command == "init":
        initialize(args.path, args.installation)
        return
    token = os.environ.get("LABMONITOR_ANCHOR_TOKEN", "")
    if not re.fullmatch(r"[A-Za-z0-9_-]{43,256}", token):
        parser.error("LABMONITOR_ANCHOR_TOKEN must be a strong URL-safe secret")
    if not os.path.isabs(args.path) or os.path.islink(args.path):
        parser.error("state path must be absolute and not a symlink")
    with connect(args.path) as db:
        read(db)
    if args.host not in ("127.0.0.1", "::1") and not (args.cert and args.key):
        parser.error("non-loopback listeners require TLS certificate and key")
    server = ThreadingHTTPServer((args.host, args.port), Handler)
    server.state_path, server.token = args.path, token
    if args.cert and args.key:
        context = ssl.SSLContext(ssl.PROTOCOL_TLS_SERVER)
        context.load_cert_chain(args.cert, args.key)
        server.socket = context.wrap_socket(server.socket, server_side=True)
    server.serve_forever()


if __name__ == "__main__":
    main()
