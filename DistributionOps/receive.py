"""Forced SSH command for the RuCM deployment account."""
import argparse
import hashlib
import os
from pathlib import Path
import struct
import subprocess
import sys
from tempfile import TemporaryDirectory

from release import CHANNELS, MAX_ARCHIVE, MAX_MANIFEST


def receive(source, destination, length):
    while length:
        data = source.read(min(64 * 1024, length))
        if not data:
            raise ValueError("Truncated publication request")
        destination.write(data)
        length -= len(data)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    for name in ("tool", "root", "history", "archive-public", "manifest-public", "stable-approvals"):
        parser.add_argument("--" + name, type=Path, required=True)
    args = parser.parse_args()
    if os.environ.get("SSH_ORIGINAL_COMMAND"):
        raise ValueError("The deployment account accepts only a publication stream")
    os.umask(0o022)
    root, history = args.root.resolve(strict=True), args.history.resolve(strict=True)
    if history == root or history.is_relative_to(root):
        raise ValueError("Release history must be outside the web root")
    with TemporaryDirectory(prefix="rucm-incoming-") as folder:
        directory = Path(folder)
        inbox = sys.stdin.buffer
        channel, manifest_size, archive_size = struct.unpack("!BII", inbox.read(9))
        if channel >= len(CHANNELS) or not 0 < manifest_size <= MAX_MANIFEST or not 0 < archive_size <= MAX_ARCHIVE:
            raise ValueError("Invalid publication header")
        manifest, archive = directory / "manifest.json", directory / "engine.zip"
        with manifest.open("wb") as output:
            receive(inbox, output, manifest_size)
        with archive.open("wb") as output:
            receive(inbox, output, archive_size)
        if inbox.read(1):
            raise ValueError("Unexpected publication request data")
        if CHANNELS[channel] == "stable":
            approval = args.stable_approvals / (hashlib.sha256(manifest.read_bytes()).hexdigest() + ".approved")
            if approval.is_symlink() or not approval.is_file():
                raise ValueError("Stable requires a separately authorized manifest SHA-256")
        subprocess.run(("dotnet", args.tool, "publish-cdn", CHANNELS[channel], manifest, archive,
                        args.archive_public, args.manifest_public, root, history), check=True, timeout=175)


if __name__ == "__main__":
    try:
        main()
    except (OSError, ValueError, struct.error, subprocess.SubprocessError) as error:
        sys.exit(f"Publication rejected: {error}")
