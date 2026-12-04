"""Read-only origin and CDN checks before enabling the production publisher."""
import argparse
from pathlib import Path
from tempfile import TemporaryDirectory
from urllib.parse import urlsplit

from publisher import require_plain
from release import CHANNELS, current, server_version, source_archive, verify


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--root", type=Path, required=True)
    for channel in CHANNELS:
        parser.add_argument(f"--{channel}-sequence", type=int, required=True)
    args = parser.parse_args()
    require_plain(args.root, directory=True)
    compatibility = server_version()
    with TemporaryDirectory(prefix="rucm-preflight-") as directory:
        temp = Path(directory)
        for channel in CHANNELS:
            remote, details = current(channel, temp)
            if details["sequence"] != getattr(args, f"{channel}_sequence"):
                raise ValueError(f"{channel} sequence differs from the approved inventory")
            if details["compatibilityVersion"] != compatibility:
                raise ValueError(f"{channel} compatibility differs from the trusted server")
            origin = args.root / channel / "manifest.json"
            require_plain(origin)
            if origin.read_bytes() != remote.read_bytes():
                raise ValueError(f"{channel} HTTPS and origin do not match")
            source_archive(channel, remote, details, temp)
            relative = urlsplit(details["archiveUrl"]).path.removeprefix("/engine/")
            local_archive = args.root / relative
            require_plain(local_archive)
            verify(channel, origin, local_archive)
            print(f"{channel} #{details['sequence']} {details['buildId']} (origin and HTTPS verified)")


if __name__ == "__main__":
    main()
