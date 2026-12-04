"""Forward an SSH publication stream to the isolated local publisher."""
import argparse
import os
import shutil
import socket
import sys


def forward(path, source):
    with socket.socket(socket.AF_UNIX, socket.SOCK_STREAM) as connection:
        connection.settimeout(190)
        connection.connect(path)
        with connection.makefile("wb") as outgoing:
            shutil.copyfileobj(source, outgoing, 64 * 1024)
        connection.shutdown(socket.SHUT_WR)
        return connection.recv(2) == b"\x00"


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--socket", required=True)
    args = parser.parse_args()
    if os.environ.get("SSH_ORIGINAL_COMMAND"):
        raise ValueError("The deployment account accepts only a publication stream")
    if not forward(args.socket, sys.stdin.buffer):
        raise ValueError("Publisher rejected or did not confirm the request; check current HTTPS state")


if __name__ == "__main__":
    try:
        main()
    except (OSError, ValueError) as error:
        sys.exit(f"Publication not confirmed: {error}")
