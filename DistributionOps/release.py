"""The RuCM release operator. Ed25519 and manifest semantics belong to ManifestTool."""
import argparse
from datetime import datetime, timezone
import hashlib
import json
import os
from pathlib import Path
import re
import shutil
import struct
import subprocess
import sys
import time
from tempfile import TemporaryDirectory
from urllib.error import HTTPError
from urllib.parse import urlsplit
from zipfile import ZipFile
from urllib.request import HTTPRedirectHandler, Request, build_opener

REPO = "flex5hybrid/RobustToolbox"
CDN = "https://cdn.rumc.dev/engine/"
SERVER_INFO = "https://play.rumc.dev/info"
CHANNELS = ("stable", "experimental")
ARCHIVE = "Robust.Client_win-x64.zip"
GITHUB = f"https://api.github.com/repos/{REPO}/actions/"
ACCEPTANCE_REF = "refs/heads/codex/rucm-phase-v-acceptance"
CANDIDATE_REF = "refs/heads/codex/rucm-297.0.1-rucm.3"
CANDIDATE_COMMIT = "0aa9afc9c2738afb63a7adffa95b3048286d1dff"
COMPAT = "297.0.1"
STOCK = "0f34dec2069aa8a6c10530dce8061ba16646f345"
MAX_MANIFEST = 32 * 1024
MAX_ARCHIVE = 256 * 1024 * 1024


class NoRedirect(HTTPRedirectHandler):
    def redirect_request(self, *args, **kwargs):
        return None


def get(url, maximum, headers=None):
    request = Request(url, headers={"Cache-Control": "no-cache, no-store", "User-Agent": "RuCM-Phase-V", **(headers or {})})
    with build_opener(NoRedirect()).open(request, timeout=50) as response:
        data = response.read(maximum + 1)
    if len(data) > maximum:
        raise ValueError(f"Response exceeds size limit: {url}")
    return data


def command(*args, **kwargs):
    return subprocess.run(args, check=True, timeout=240, **kwargs)


def tool(*args, capture=False):
    return command("dotnet", os.environ["RUCM_MANIFEST_TOOL"], *args,
                   capture_output=capture, text=True).stdout


def public_keys():
    return os.environ["RUCM_ARCHIVE_PUBLIC"], os.environ["RUCM_MANIFEST_PUBLIC"]


def inspect(channel, path):
    return json.loads(tool("inspect", channel, path, public_keys()[1], capture=True))


def verify(channel, manifest, archive, history=False):
    tool("verify-history" if history else "verify", channel, manifest, archive, *public_keys())


def digest(path):
    with path.open("rb") as stream:
        return hashlib.file_digest(stream, "sha256").hexdigest()


def expiry(metadata):
    return datetime.fromisoformat(metadata["expiresAt"])


def current(channel, directory, allow_missing=False):
    manifest = directory / f"{channel}.json"
    try:
        manifest.write_bytes(get(f"{CDN}{channel}/manifest.json", MAX_MANIFEST))
    except HTTPError as error:
        if allow_missing and channel == "experimental" and error.code == 404:
            return None, None
        raise
    return manifest, inspect(channel, manifest)


def source_archive(channel, manifest, metadata, directory):
    archive = directory / f"{channel}.zip"
    archive.write_bytes(get(metadata["archiveUrl"], metadata["archiveSize"]))
    verify(channel, manifest, archive, history=True)
    return archive


def check_artifact(folder, run_id, commit):
    contents = {ARCHIVE, "build.json", "SHA256SUMS"}
    if {p.name for p in folder.iterdir()} != contents or any(
        p.is_symlink() or not p.is_file() for p in folder.iterdir()
    ):
        raise ValueError("Unexpected unsigned artifact layout")
    if (folder / "build.json").stat().st_size > 4096 or (folder / "SHA256SUMS").stat().st_size > 256:
        raise ValueError("Oversized build metadata")
    metadata = json.loads((folder / "build.json").read_bytes())
    build = metadata["build"]
    if not re.fullmatch(r"297\.0\.1-rucm\.[1-9][0-9]*", build):
        raise ValueError("Invalid RuCM build ID")
    ref = metadata["ref"]
    if ref not in ("refs/heads/rucm/enhanced-engine", ACCEPTANCE_REF, CANDIDATE_REF, f"refs/tags/rucm-{build}"):
        raise ValueError("Unexpected build ref")
    if ref == CANDIDATE_REF and (commit != CANDIDATE_COMMIT or build != "297.0.1-rucm.3"):
        raise ValueError("This candidate ref is trusted for the reviewed rucm.3 commit only")
    attempt = metadata.get("run_attempt", 1)
    if type(attempt) is not int or attempt < 1:
        raise ValueError("Invalid run attempt")
    run = github_json(f"runs/{run_id}/attempts/{attempt}")
    if (run["conclusion"] != "success" or run["run_attempt"] != attempt or run["head_sha"] != commit or
            run["head_repository"]["full_name"] != REPO or
            run["path"].partition("@")[0] != ".github/workflows/rucm-engine.yml" or
            run["event"] not in ("push", "workflow_dispatch") or
            ref.rsplit("/", 1)[-1] != run["head_branch"] and ref != "refs/heads/" + run["head_branch"]):
        raise ValueError("GitHub run does not match the approved source")
    archive = folder / ARCHIVE
    size = archive.stat().st_size
    if not 0 < size <= MAX_ARCHIVE:
        raise ValueError("Invalid artifact size")
    sha = digest(archive)
    expected = dict(schema=1, repository=REPO, commit=commit, run_id=run_id, archive=ARCHIVE,
                    compatibility=COMPAT, compatibility_commit=STOCK, platform="win-x64",
                    sha256=sha, size=size, sdk="10.0.404", python="3.13.17")
    if any(metadata.get(key) != value for key, value in expected.items()):
        raise ValueError("Artifact metadata does not match the run or archive")
    if (folder / "SHA256SUMS").read_text(encoding="ascii") != f"{sha}  {ARCHIVE}\n":
        raise ValueError("SHA256SUMS does not match the archive")
    return metadata


def github_headers():
    headers = {"Accept": "application/vnd.github+json", "X-GitHub-Api-Version": "2022-11-28"}
    if token := os.environ.get("GH_TOKEN"):
        headers["Authorization"] = f"Bearer {token}"
    return headers


def github_json(path):
    return json.loads(get(GITHUB + path, 1024 * 1024, github_headers()))


def verified_download(run_id, commit, folder):
    artifacts = github_json(f"runs/{run_id}/artifacts?name=rucm-win-x64")
    matches = [item for item in artifacts["artifacts"] if item["name"] == "rucm-win-x64" and not item["expired"]]
    if len(matches) != 1:
        raise ValueError("Expected one active artifact for the requested run")
    item = matches[0]
    if not re.fullmatch(r"sha256:[0-9a-f]{64}", item.get("digest") or ""):
        raise ValueError("GitHub did not provide a valid artifact digest")
    # Authenticate only to api.github.com. The signed temporary download URL gets no token.
    location = None
    try:
        get(GITHUB + f"artifacts/{int(item['id'])}/zip", MAX_ARCHIVE + 65536, github_headers())
    except HTTPError as error:
        if error.code != 302:
            raise
        location = error.headers["Location"]
        error.close()
    if not location or urlsplit(location).scheme != "https" or urlsplit(location).username:
        raise ValueError("GitHub did not provide an HTTPS download URL")
    wrapper = folder.parent / "github-artifact.zip"
    data = get(location, MAX_ARCHIVE + 65536)
    if f"sha256:{hashlib.sha256(data).hexdigest()}" != item["digest"]:
        raise ValueError("Downloaded artifact ZIP differs from GitHub's immutable digest")
    print(f"GitHub artifact {item['id']} {item['digest']}")
    wrapper.write_bytes(data)
    limits = {ARCHIVE: MAX_ARCHIVE, "build.json": 4096, "SHA256SUMS": 256}
    folder.mkdir()
    with ZipFile(wrapper) as zip_file:
        entries = zip_file.infolist()
        if (len(entries) != len(limits) or {entry.filename for entry in entries} != limits.keys()
                or any(not 0 < entry.file_size <= limits[entry.filename] for entry in entries)):
            raise ValueError("Unexpected GitHub artifact ZIP layout")
        for entry in entries:
            with zip_file.open(entry) as source, (folder / entry.filename).open("xb") as output:
                shutil.copyfileobj(source, output)
    return check_artifact(folder, run_id, commit)


def fetch(args, directory):
    folder = directory / "download"
    metadata = verified_download(args.run, args.commit, folder)
    print(json.dumps(metadata, indent=2))
    if not args.dry_run:
        shutil.copytree(folder, args.output)



def prepare(args, directory):
    channel = "experimental" if args.action == "experimental" else (
        args.channel if args.action == "renew" else "stable")
    active, active_metadata = current(channel, directory, allow_missing=args.action == "experimental")
    if active_metadata:
        source_archive(channel, active, active_metadata, directory)
    sequence = (active_metadata["sequence"] if active_metadata else 0) + 1
    signature = directory / "archive.sig"
    if args.action == "experimental":
        verified = directory / "verified"
        details = verified_download(args.run, args.commit, verified)
        if details["ref"] == ACCEPTANCE_REF:
            raise ValueError("Acceptance CI artifacts cannot be production signed")
        if any(digest(args.artifact / name) != digest(verified / name)
               for name in (ARCHIVE, "build.json", "SHA256SUMS")):
            raise ValueError("Local artifact differs from verified GitHub bytes")
        archive = directory / "candidate.zip"
        shutil.copyfile(verified / ARCHIVE, archive)
        if digest(archive) != details["sha256"]:
            raise ValueError("Archive changed after verification")
        build, compatibility = details["build"], details["compatibility"]
    else:
        source_channel = "experimental" if args.action == "promote" else channel
        if args.action == "rollback":
            source_manifest = args.manifest
            details = inspect(source_channel, source_manifest)
            if details["sequence"] >= active_metadata["sequence"]:
                raise ValueError("Rollback requires a prior Stable publication")
        elif args.action == "promote":
            source_manifest, details = current(source_channel, directory)
            if expiry(details) <= datetime.now(timezone.utc):
                raise ValueError("Experimental manifest has expired")
        else:
            source_manifest, details = active, active_metadata
        archive = source_archive(source_channel, source_manifest, details, directory)
        signature.write_bytes(bytes.fromhex(details["archiveSignature"]))
        build, compatibility = details["buildId"], details["compatibilityVersion"]

    if compatibility != COMPAT or compatibility != server_version():
        raise ValueError("Build compatibility does not match the trusted game server")
    print(f"{args.action}: {channel} #{sequence}, {build}, SHA-256 {digest(archive)}")
    if args.dry_run:
        return
    if args.action == "experimental":
        command("openssl", "pkeyutl", "-sign", "-rawin", "-inkey", os.environ["RUCM_ARCHIVE_PRIVATE"],
                "-in", archive, "-out", signature)
    manifest = directory / "candidate.json"
    tool("create", channel, str(sequence), build, compatibility, str(args.days), archive,
         signature, public_keys()[0], os.environ["RUCM_MANIFEST_PRIVATE"], public_keys()[1], manifest)
    verify(channel, manifest, archive)
    args.output.mkdir()
    shutil.copyfile(archive, args.output / ARCHIVE)
    shutil.copyfile(manifest, args.output / "manifest.json")
    print(f"Approval SHA-256: {digest(manifest)}")


def server_version():
    version = json.loads(get(SERVER_INFO, 1024 * 1024))["build"]["engine_version"]
    if not isinstance(version, str) or not re.fullmatch(r"[0-9]+\.[0-9]+\.[0-9]+(?:\.[0-9]+)?", version):
        raise ValueError("Invalid engine version in the trusted server response")
    return version


def publish(args, directory):
    manifest = directory / "candidate.json"
    archive = directory / "candidate.zip"
    with (args.bundle / "manifest.json").open("rb") as source:
        manifest.write_bytes(source.read(MAX_MANIFEST + 1))
    with (args.bundle / ARCHIVE).open("rb") as source, archive.open("wb") as dest:
        size = os.fstat(source.fileno()).st_size
        if not 0 < size <= MAX_ARCHIVE:
            raise ValueError("Invalid candidate archive size")
        shutil.copyfileobj(source, dest)
    verify(args.channel, manifest, archive)
    candidate = inspect(args.channel, manifest)
    remote_manifest, remote = current(args.channel, directory, allow_missing=True)
    if candidate["compatibilityVersion"] != server_version():
        raise ValueError("The game server compatibility changed")
    approval = digest(manifest)
    if remote_manifest and manifest.read_bytes() == remote_manifest.read_bytes():
        source_archive(args.channel, remote_manifest, remote, directory)
        print("Approved publication is already available over HTTPS")
        return
    if candidate["sequence"] != (remote["sequence"] if remote else 0) + 1:
        raise ValueError("Publication changed since preparation. Prepare and approve again")
    print(f"{args.channel} #{candidate['sequence']} {candidate['buildId']} approval SHA-256 {approval}")
    if args.dry_run:
        return
    if args.approve != approval:
        raise ValueError("Pass --approve with the exact reviewed manifest SHA-256")
    host = os.environ["RUCM_DEPLOY_HOST"]
    if not re.fullmatch(r"rucm-deploy@[A-Za-z0-9][A-Za-z0-9.-]*", host):
        raise ValueError("Use the dedicated rucm-deploy SSH account")
    payload = manifest.read_bytes()
    with (directory / "upload").open("w+b") as upload, archive.open("rb") as source:
        upload.write(struct.pack("!BII", CHANNELS.index(args.channel), len(payload), archive.stat().st_size))
        upload.write(payload)
        shutil.copyfileobj(source, upload)
        upload.seek(0)
        command("ssh", "-T", "-o", "BatchMode=yes", "-o", "StrictHostKeyChecking=yes",
                "-o", "ConnectTimeout=15", host, stdin=upload)
    for attempt in range(5):
        if get(f"{CDN}{args.channel}/manifest.json", MAX_MANIFEST) == payload:
            source_archive(args.channel, manifest, candidate, directory)
            print("Published manifest and archive verified over HTTPS")
            return
        if attempt < 4:
            time.sleep(2)
    raise ValueError("Origin accepted publishing, but HTTPS has not caught up. Run monitor before retrying")


def monitor(directory, report=None):
    failed = False

    def emit(component, kind, message):
        nonlocal failed
        failed |= kind in {"availability", "integrity", "expired"}
        print(f"{kind.upper()} {component}: {message}", file=sys.stderr if kind != "ok" else sys.stdout)
        if report:
            report(component, kind, message)

    try:
        advertised = server_version()
        emit("game-server", "ok", f"compatibility {advertised}")
    except (OSError, ValueError, KeyError, TypeError) as error:
        emit("game-server", "availability", str(error))
        advertised = None
    for channel in CHANNELS:
        try:
            manifest, details = current(channel, directory)
            source_archive(channel, manifest, details, directory)
            if advertised is not None and details["compatibilityVersion"] != advertised:
                raise ValueError("Compatibility differs from game server /info")
            hours = (expiry(details) - datetime.now(timezone.utc)).total_seconds() / 3600
            label = f"{channel} #{details['sequence']} {details['buildId']}"
            if hours <= 0:
                emit(channel, "expired", f"{label}: manifest expired")
                failed = True
                continue
            threshold = next((limit for limit in (24, 48, 72) if hours <= limit), None)
            kind = f"expiry-{threshold}" if threshold else "ok"
            emit(channel, kind, f"{label}: {hours:.1f}h remaining")
        except (OSError, ValueError, KeyError, TypeError, subprocess.SubprocessError) as error:
            diagnostic = error.stderr.strip() if isinstance(error, subprocess.CalledProcessError) and error.stderr else str(error)
            emit(channel, "availability" if isinstance(error, OSError) else "integrity", diagnostic)
    return int(failed)



def main():
    parser = argparse.ArgumentParser(description=__doc__)
    sub = parser.add_subparsers(dest="action", required=True)

    def task(name):
        action = sub.add_parser(name)
        action.add_argument("--dry-run", action="store_true")
        return action

    download = task("fetch")
    experimental = task("experimental")
    for action in (download, experimental):
        action.add_argument("--run", type=int, required=True)
        action.add_argument("--commit", required=True)
    download.add_argument("--output", type=Path, required=True)
    experimental.add_argument("--artifact", type=Path, required=True)
    promote = task("promote")
    rollback = task("rollback")
    rollback.add_argument("--manifest", type=Path, required=True)
    renew = task("renew")
    renew.add_argument("channel", choices=CHANNELS)
    for action in (experimental, promote, rollback, renew):
        action.add_argument("--output", type=Path, required=True)
        action.add_argument("--days", type=int, choices=range(1, 31), default=14)
    deploy = task("publish")
    deploy.add_argument("channel", choices=CHANNELS)
    deploy.add_argument("--bundle", type=Path, required=True)
    deploy.add_argument("--approve")
    sub.add_parser("monitor")
    args = parser.parse_args()
    if hasattr(args, "commit") and (args.run <= 0 or not re.fullmatch(r"[0-9a-f]{40}", args.commit)):
        parser.error("Supply the GitHub run ID and the full approved source commit")
    with TemporaryDirectory(prefix="rucm-release-") as temporary:
        directory = Path(temporary)
        if args.action == "monitor":
            return monitor(directory)
        if args.action == "fetch":
            fetch(args, directory)
        elif args.action == "publish":
            publish(args, directory)
        else:
            prepare(args, directory)
    return 0


if __name__ == "__main__":
    try:
        sys.exit(main())
    except (OSError, ValueError, KeyError, TypeError, subprocess.SubprocessError) as error:
        if isinstance(error, subprocess.CalledProcessError) and error.stderr:
            print(error.stderr.strip(), file=sys.stderr)
        sys.exit(f"RuCM: {error}")
