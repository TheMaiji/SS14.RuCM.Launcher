"""Run Phase V on an isolated HTTPS origin using throwaway signing and TLS keys."""
from concurrent.futures import ThreadPoolExecutor
from functools import partial
import hashlib
import base64
from datetime import datetime, timedelta, timezone
from http.server import SimpleHTTPRequestHandler, ThreadingHTTPServer
import json
import os
from pathlib import Path
import shutil
import ssl
import struct
import subprocess
import sys
from tempfile import TemporaryDirectory
from threading import Thread
from zipfile import ZipFile

HERE = Path(__file__).resolve().parent
ARCHIVE = "Robust.Client_win-x64.zip"


def run(*args, ok=True, **kwargs):
    proc = subprocess.run(args, capture_output=True, timeout=180, **kwargs)
    assert (proc.returncode == 0) == ok, (args[0], proc.returncode, proc.stdout, proc.stderr)
    return proc


def replace(path, old, new):
    text = path.read_text(encoding="utf-8-sig")
    assert text.count(old) == 1, f"Cannot locate {old} in {path.name}"
    path.write_text(text.replace(old, new), encoding="utf-8")


class LabServer(SimpleHTTPRequestHandler):
    events = {}
    discord_messages = []
    event_attempts = []
    down = False
    corrupt = False

    def log_message(self, *_):
        pass

    def do_GET(self):
        if self.path.startswith("/engine/") and self.down:
            self.send_error(503)
        elif self.path.startswith("/engine/packages/") and self.corrupt:
            self.send_response(200)
            self.send_header("Content-Length", "3")
            self.end_headers()
            self.wfile.write(b"bad")
        else:
            super().do_GET()

    def do_POST(self):
        if self.path == "/discord?wait=true":
            payload = json.loads(self.rfile.read(int(self.headers["Content-Length"])))
            assert payload["allowed_mentions"] == {"parse": []}
            assert "RuCM" in payload["content"] and len(payload["content"]) < 2000
            self.discord_messages.append(payload)
            data = b'{"id":"42345"}'
            self.send_response(200)
            self.send_header("Content-Length", str(len(data)))
            self.end_headers()
            self.wfile.write(data)
            return
        assert self.path == "/alerts"
        data = json.loads(self.rfile.read(int(self.headers["Content-Length"])))
        event_id = self.headers["Idempotency-Key"]
        self.event_attempts.append(event_id)
        self.events.setdefault(event_id, data)
        self.send_response(204)
        self.end_headers()


def tls_certificate(work):
    ca, ca_key = work / "ca.pem", work / "ca-key.pem"
    server, key, csr = work / "tls.pem", work / "tls-key.pem", work / "tls.csr"
    extensions = work / "tls.ext"
    extensions.write_text("subjectAltName=DNS:localhost\nextendedKeyUsage=serverAuth\nauthorityKeyIdentifier=keyid,issuer\nsubjectKeyIdentifier=hash\nbasicConstraints=critical,CA:FALSE\nkeyUsage=critical,digitalSignature,keyEncipherment\n")
    run("openssl", "req", "-x509", "-newkey", "rsa:2048", "-nodes", "-days", "2", "-subj",
        "/CN=RuCM Local Test CA", "-addext", "basicConstraints=critical,CA:TRUE",
        "-addext", "subjectKeyIdentifier=hash", "-addext", "keyUsage=critical,keyCertSign,cRLSign",
        "-out", ca, "-keyout", ca_key)
    run("openssl", "req", "-new", "-newkey", "rsa:2048", "-nodes", "-subj", "/CN=localhost", "-out", csr, "-keyout", key)
    run("openssl", "x509", "-req", "-in", csr, "-CA", ca, "-CAkey", ca_key, "-CAcreateserial",
        "-days", "2", "-extfile", extensions, "-out", server)
    return ca, server, key


def prepare_lab(source, work, url):
    for name in ("RuCm.Distribution", "RuCm.ManifestTool"):
        shutil.copytree(source / name, work / name, ignore=shutil.ignore_patterns("obj", "bin"))
    for name in ("Launcher.props", "Directory.Packages.props"):
        shutil.copyfile(source / name, work / name)
    ops = work / "ops"
    shutil.copytree(HERE, ops, ignore=shutil.ignore_patterns("__pycache__"))
    replace(work / "RuCm.Distribution" / "EngineManifest.cs",
            "https://cdn.rumc.dev/engine/", url + "/engine/")
    replace(ops / "release.py", "https://cdn.rumc.dev/engine/", url + "/engine/")
    replace(ops / "release.py", "https://play.rumc.dev/info", url + "/info")
    # A test-only trust root. Hostname, certificate validity and chain verification still apply.
    program = work / "RuCm.ManifestTool" / "Program.cs"
    replace(program, "new HttpClientHandler { AllowAutoRedirect = false }", """new HttpClientHandler
            {
                AllowAutoRedirect = false,
                ServerCertificateCustomValidationCallback = (_, certificate, _, errors) =>
                {
                    if (certificate == null || (errors & ~System.Net.Security.SslPolicyErrors.RemoteCertificateChainErrors) != 0)
                        return false;
                    using var chain = new System.Security.Cryptography.X509Certificates.X509Chain();
                    // The short-lived offline test CA does not issue a CRL.
                    chain.ChainPolicy.RevocationMode = System.Security.Cryptography.X509Certificates.X509RevocationMode.NoCheck;
                    chain.ChainPolicy.TrustMode = System.Security.Cryptography.X509Certificates.X509ChainTrustMode.CustomRootTrust;
                    chain.ChainPolicy.CustomTrustStore.Add(System.Security.Cryptography.X509Certificates.X509CertificateLoader
                        .LoadCertificateFromFile(Environment.GetEnvironmentVariable("SSL_CERT_FILE")!));
                    chain.ChainPolicy.ApplicationPolicy.Add(new Oid("1.3.6.1.5.5.7.3.1"));
                    return chain.Build(certificate);
                }
            }""")
    built = run("dotnet", "build", work / "RuCm.ManifestTool", "-c", "Release", "-p:NuGetAudit=false")
    assert "RuCm.ManifestTool.dll" in built.stdout.decode(errors="replace")
    return ops, work / "RuCm.ManifestTool" / "bin" / "Release" / "net10.0" / "RuCm.ManifestTool.dll"


def suite(source, work):
    www = work / "www"
    root = www / "engine"
    history = work / "history"
    root.mkdir(parents=True)
    for channel_dir in ("stable", "experimental", "packages"):
        (root / channel_dir).mkdir()
    history.mkdir()
    (www / "info").write_text('{"build":{"engine_version":"297.0.1"}}')
    ca, cert, key = tls_certificate(work)
    with ThreadingHTTPServer(("127.0.0.1", 0), partial(LabServer, directory=www)) as server:
        host = f"https://localhost:{server.server_port}"
        context = ssl.SSLContext(ssl.PROTOCOL_TLS_SERVER)
        context.load_cert_chain(cert, key)
        server.socket = context.wrap_socket(server.socket, server_side=True)
        thread = Thread(target=server.serve_forever, daemon=True)
        thread.start()
        try:
            ops, tool = prepare_lab(source, work, host)
            exercise(work, root, history, ops, tool, ca, host)
        finally:
            server.shutdown()
            thread.join()


def exercise(work, root, history, ops, tool, ca, host):
    env = dict(os.environ, SSL_CERT_FILE=str(ca), RUCM_MANIFEST_TOOL=str(tool),
               RUCM_ALERT_URL=host + "/alerts", NO_PROXY="localhost,127.0.0.1")
    for name in ("CREDENTIALS_DIRECTORY", "GH_TOKEN"):
        env.pop(name, None)
    for role in ("ARCHIVE", "MANIFEST"):
        private, public = work / (role + "-private.pem"), work / (role + "-public.pem")
        run("openssl", "genpkey", "-algorithm", "Ed25519", "-out", private)
        run("openssl", "pkey", "-in", private, "-pubout", "-out", public)
        env["RUCM_" + role + "_PRIVATE"], env["RUCM_" + role + "_PUBLIC"] = map(str, (private, public))
    apub, mpub = env["RUCM_ARCHIVE_PUBLIC"], env["RUCM_MANIFEST_PUBLIC"]
    cli = ("dotnet", tool)
    approvals = work / "stable-approvals"
    approvals.mkdir()
    receive = (sys.executable, "-B", ops / "publisher.py", "--tool", tool, "--root", root, "--history", history,
               "--archive-public", apub, "--manifest-public", mpub, "--stable-approvals", approvals)
    release = (sys.executable, "-B", ops / "release.py")

    def fixture(channel, seq, build, days=14):
        bundle = work / f"{channel}-{seq}-{build}-{days}"
        bundle.mkdir()
        archive = bundle / ARCHIVE
        with ZipFile(archive, "w") as zipped:
            zipped.writestr("fixture.txt", build)
        signature = bundle / "archive.sig"
        run("openssl", "pkeyutl", "-sign", "-rawin", "-inkey", env["RUCM_ARCHIVE_PRIVATE"],
            "-in", archive, "-out", signature)
        run(*cli, "create", channel, str(seq), build, "297.0.1", str(days), archive,
            signature, apub, env["RUCM_MANIFEST_PRIVATE"], mpub, bundle / "manifest.json")
        return bundle

    def stream(bundle, channel, manifest=None, archive=None):
        payload = (bundle / "manifest.json").read_bytes() if manifest is None else manifest
        archive = (bundle / ARCHIVE).read_bytes() if archive is None else archive
        return struct.pack("!BII", ("stable", "experimental").index(channel), len(payload), len(archive)) + payload + archive

    def approve(bundle):
        (approvals / (hashlib.sha256((bundle / "manifest.json").read_bytes()).hexdigest() + ".approved")).touch()

    def submit(bundle, channel, ok=True, **overrides):
        return run(*receive, input=stream(bundle, channel, **overrides), env=env, ok=ok)

    def inspect(channel):
        return json.loads(run(*cli, "inspect", channel, root / channel / "manifest.json", mpub).stdout)

    def assert_current(channel, seq, build):
        metadata = inspect(channel)
        assert (metadata["sequence"], metadata["buildId"]) == (seq, build)

    a, b, c = ("297.0.1-rucm." + str(n) for n in (1, 2, 3))
    stable1 = fixture("stable", 1, a)
    run(*cli, "publish", "stable", stable1 / "manifest.json", stable1 / ARCHIVE, apub, mpub, root)
    exp1 = fixture("experimental", 1, b)
    submit(exp1, "experimental")
    assert_current("experimental", 1, b)
    preflight = (sys.executable, "-B", ops / "preflight.py", "--root", root,
                 "--stable-sequence", "1", "--experimental-sequence")
    run(*preflight, "1", env=env)
    run(*preflight, "2", env=env, ok=False)
    promoted = work / "promoted"
    run(*release, "promote", "--output", promoted, "--dry-run", env=env)
    assert not promoted.exists()
    run(*release, "promote", "--output", promoted, env=env)
    run(*release, "publish", "stable", "--bundle", promoted, env=env, ok=False)
    assert_current("stable", 1, a)
    submit(promoted, "stable", ok=False)
    assert_current("stable", 1, a)
    approve(promoted)
    submit(promoted, "stable")
    assert_current("stable", 2, b)
    rolled = work / "rolled"
    run(*release, "rollback", "--manifest", history / "stable" / "1.json", "--output", rolled, env=env)
    approve(rolled)
    submit(rolled, "stable")
    assert_current("stable", 3, a)
    renewed = work / "renewed"
    run(*release, "renew", "stable", "--days", "18", "--output", renewed, env=env)
    approve(renewed)
    submit(renewed, "stable")
    assert_current("stable", 4, a)
    assert (renewed / ARCHIVE).read_bytes() == (stable1 / ARCHIVE).read_bytes()
    assert len(list((root / "packages").glob("*.zip"))) == 2
    submit(rolled, "stable", ok=False)

    next_one = fixture("stable", 5, b)
    next_two = fixture("stable", 5, c)
    approve(next_one)
    approve(next_two)
    submit(next_one, "stable", ok=False, archive=b"damaged")
    submit(next_one, "stable", ok=False, manifest=b'{"payload":"AAAA","signature":"AAAA"}')
    disconnected = stream(next_one, "stable")[:-3]
    run(*receive, input=disconnected, ok=False, env=env)
    assert_current("stable", 4, a)
    link = root / "packages" / (hashlib.sha256((next_two / ARCHIVE).read_bytes()).hexdigest() + ".zip")
    if not link.exists():
        try:
            link.symlink_to(stable1 / ARCHIVE)
        except OSError:
            if os.name != "nt":
                raise
        else:
            rejected = submit(next_two, "stable", ok=False)
            assert b"Unexpected filesystem object" in rejected.stderr
            link.unlink()
            assert_current("stable", 4, a)
    LabServer.down = True
    submit(next_one, "stable", ok=False)
    assert_current("stable", 4, a)
    LabServer.down = False
    payloads = [stream(bundle, "stable") for bundle in (next_one, next_two)]
    with ThreadPoolExecutor(max_workers=2) as pool:
        results = list(pool.map(lambda data: subprocess.run(receive, input=data, env=env, capture_output=True, timeout=30), payloads))
    assert sorted(result.returncode == 0 for result in results) == [False, True]
    assert inspect("stable")["sequence"] == 5
    assert (history / "stable" / "4.json").exists()

    if os.environ.get("RUCM_TEST_SSH"):
        from ssh_lab import transfer

        resumed = fixture("stable", 6, a)
        approve(resumed)
        packet = stream(resumed, "stable")
        interrupted = transfer(receive, env, packet[:-4], disconnect=True)
        assert interrupted.returncode != 0 and b"Truncated" in interrupted.stderr
        assert inspect("stable")["sequence"] == 5
        assert transfer(receive, env, packet).returncode == 0
        assert_current("stable", 6, a)
        print("SSH: authenticated encrypted transfer, disconnected stream rejected, retry published: PASS", flush=True)

    report = (sys.executable, "-B", ops / "notify.py", "--state", work / "state.sqlite3")
    run(*report, env=env)
    assert not LabServer.events
    LabServer.down = True
    run(*report, env=env, ok=False)
    run(*report, env=env, ok=False)
    LabServer.down = False
    run(*report, env=env)
    LabServer.corrupt = True
    run(*report, env=env, ok=False)
    LabServer.corrupt = False
    run(*report, env=env)
    expiry_exp = fixture("experimental", 2, b, days=2)
    submit(expiry_exp, "experimental")
    run(*report, env=env)
    run(*report, env=env)
    events = list(LabServer.events.values())
    assert len(LabServer.event_attempts) == len(events)
    for status in ("availability", "integrity", "recovered", "expiry-48"):
        assert any(event["event"] == status for event in events)
    assert sum(event["event"] == "availability" for event in events) == 2
    assert sum(event["event"] == "expiry-48" for event in events) == 1
    # Sign an already-expired fixture with the test key, simulating a clock advanced past expiry.
    expired = fixture("experimental", 3, b)
    wire = expired / "manifest.json"
    signed = json.loads((expiry_exp / "manifest.json").read_bytes())
    payload = json.loads(base64.b64decode(signed["payload"]))
    now = datetime.now(timezone.utc)
    payload["sequence"] = 3
    (expired / ARCHIVE).write_bytes((expiry_exp / ARCHIVE).read_bytes())
    payload["publishedAt"] = (now - timedelta(days=2)).isoformat()
    payload["expiresAt"] = (now - timedelta(days=1)).isoformat()
    payload_file, sig_file = expired / "payload.json", expired / "expired.sig"
    payload_file.write_text(json.dumps(payload, separators=(",", ":")), encoding="utf-8")
    run("openssl", "pkeyutl", "-sign", "-rawin", "-inkey", env["RUCM_MANIFEST_PRIVATE"],
        "-in", payload_file, "-out", sig_file)
    wire.write_text(json.dumps({"payload": base64.b64encode(payload_file.read_bytes()).decode(),
                                "signature": base64.b64encode(sig_file.read_bytes()).decode()}))
    submit(expired, "experimental", ok=False)
    assert_current("experimental", 2, b)
    (root / "experimental" / "manifest.json").write_bytes(wire.read_bytes())
    run(*report, env=env, ok=False)
    assert any(event["event"] == "expired" for event in LabServer.events.values())
    discord_check = ("import sys; from pathlib import Path; from notify import deliver, send_discord; "
                     "db, endpoint = Path(sys.argv[1]), sys.argv[2]; "
                     "events = [('stable','integrity','@everyone ' + 'x' * 3000)]; "
                     "deliver(db, endpoint, events, sender=send_discord); "
                     "deliver(db, endpoint, events, sender=send_discord)")
    run(sys.executable, "-B", "-c", discord_check, work / "discord.sqlite3", host + "/discord",
        env=dict(env, PYTHONPATH=str(ops)))
    assert len(LabServer.discord_messages) == 1
    print("Discord-compatible HTTPS: delivery acknowledgement, mention suppression, deduplication: PASS")
    print("HTTPS: Experimental bootstrap, promotion, rollback, renewal, stale/tampered rejection,"
          " concurrent publish, truncated upload recovery, 503 fail-closed, webhook dedup/recovery: PASS")


if __name__ == "__main__":
    with TemporaryDirectory(prefix="rucm-acceptance-") as temporary:
        suite(Path(sys.argv[1]), Path(temporary))
