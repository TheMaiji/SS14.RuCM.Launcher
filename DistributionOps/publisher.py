"""Read a bounded publication request on the activated socket."""
import argparse
import hashlib
import os
from pathlib import Path
import stat
import struct
import subprocess
import sys
from tempfile import TemporaryDirectory

from release import CHANNELS, MAX_ARCHIVE, MAX_MANIFEST


def require_plain(path, *, directory=False, optional=False):
    path = path.absolute()
    for part in (*reversed(path.parents), path):
        try:
            info = part.lstat()
        except FileNotFoundError:
            if optional and part == path:
                return
            raise
        is_directory = part != path or directory
        reparse = getattr(info, "st_file_attributes", 0) & getattr(stat, "FILE_ATTRIBUTE_REPARSE_POINT", 0)
        expected = stat.S_ISDIR(info.st_mode) if is_directory else stat.S_ISREG(info.st_mode) and info.st_nlink == 1
        if reparse or not expected:
            raise ValueError(f"Unexpected filesystem object: {part}")


def copy_exact(source, destination, length, digest=None):
    while length:
        data = source.read(min(64 * 1024, length))
        if not data:
            raise ValueError("Truncated publication request")
        destination.write(data)
        if digest is not None:
            digest.update(data)
        length -= len(data)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    for name in ("tool", "root", "history", "archive-public", "manifest-public", "stable-approvals"):
        parser.add_argument("--" + name, type=Path, required=True)
    args = parser.parse_args()
    os.umask(0o022)
    root, history = args.root.absolute(), args.history.absolute()
    for directory in (root, history, args.stable_approvals):
        require_plain(directory, directory=True)
    if history.is_relative_to(root) or args.stable_approvals.absolute().is_relative_to(root):
        raise ValueError("History and approvals must be outside the web root")
    for path in (args.tool, args.archive_public, args.manifest_public):
        require_plain(path)
    with TemporaryDirectory(prefix="rucm-publisher-") as folder:
        directory = Path(folder)
        inbox = sys.stdin.buffer
        channel_id, manifest_size, archive_size = struct.unpack("!BII", inbox.read(9))
        if channel_id >= len(CHANNELS) or not 0 < manifest_size <= MAX_MANIFEST or not 0 < archive_size <= MAX_ARCHIVE:
            raise ValueError("Invalid publication header")
        channel = CHANNELS[channel_id]
        manifest, archive = directory / "manifest.json", directory / "engine.zip"
        with manifest.open("xb") as output:
            copy_exact(inbox, output, manifest_size)
        digest = hashlib.sha256()
        with archive.open("xb") as output:
            copy_exact(inbox, output, archive_size, digest)
        if inbox.read(1):
            raise ValueError("Unexpected publication request data")
        for path in (root / channel, root / "packages", history / channel):
            require_plain(path, directory=True, optional=path == history / channel)
        for path in (root / ".publish.lock", root / channel / "manifest.json",
                     root / "packages" / (digest.hexdigest() + ".zip")):
            require_plain(path, optional=path != root / ".publish.lock")
        subprocess.run(("dotnet", args.tool, "publish-cdn", channel, manifest, archive,
                        args.archive_public, args.manifest_public, root, history, args.stable_approvals),
                       check=True, timeout=175, stdout=sys.stderr)
    sys.stdout.buffer.write(b"\x00")
    sys.stdout.buffer.flush()


if __name__ == "__main__":
    try:
        main()
    except (OSError, ValueError, struct.error, subprocess.SubprocessError) as error:
        sys.exit(f"Publication rejected: {error}")
