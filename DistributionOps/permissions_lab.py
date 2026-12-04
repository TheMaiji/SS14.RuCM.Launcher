"""Linux-only privilege and Unix-socket exercise. Run as root on a disposable runner."""
import os
from pathlib import Path
import socket
import subprocess
import sys
from tempfile import TemporaryDirectory

DEPLOY = 61001
PUBLISH = 61002
OTHER = 61003


def drop(identity):
    os.setgroups([])
    os.setgid(identity)
    os.setuid(identity)


def as_user(identity, check):
    child = os.fork()
    if not child:
        drop(identity)
        try:
            check()
        except BaseException as error:
            print(error, file=sys.stderr, flush=True)
            os._exit(1)
        os._exit(0)
    assert os.waitstatus_to_exitcode(os.waitpid(child, 0)[1]) == 0


def denied(action):
    try:
        action()
    except PermissionError:
        return
    raise AssertionError("Operation unexpectedly allowed")


def suite(root):
    root.chmod(0o755)
    web, history, approvals, private = (root / name for name in ("engine", "history", "approvals", "private"))
    for directory in (web, history, approvals, private):
        directory.mkdir()
    web.chmod(0o755)
    approvals.chmod(0o750)
    os.chown(approvals, 0, PUBLISH)
    for directory in (history, private):
        os.chown(directory, PUBLISH, PUBLISH)
        directory.chmod(0o700)
    hidden = private / "inflight"
    hidden.touch()
    for channel in ("stable", "experimental", "packages"):
        directory = web / channel
        directory.mkdir()
        os.chown(directory, PUBLISH, PUBLISH)
    lock = web / ".publish.lock"
    lock.touch(mode=0o600)
    os.chown(lock, PUBLISH, PUBLISH)
    status_socket = root / "input.sock"
    with socket.socket(socket.AF_UNIX, socket.SOCK_STREAM) as listener:
        listener.bind(str(status_socket))
        os.chown(status_socket, 0, DEPLOY)
        status_socket.chmod(0o660)
        listener.listen()
        listener.settimeout(10)

        def deploy_denied():
            for channel in ("stable", "experimental", "packages"):
                path = web / channel / "bad"
                denied(path.touch)
                denied(lambda: path.symlink_to(lock))
            denied(hidden.read_bytes)
            denied(lambda: lock.open("wb"))
            denied(lambda: (approvals / "false.approved").touch())

        def publish_allowed():
            for directory in (web / "stable", web / "experimental", web / "packages", history):
                (directory / "owned").touch()
            denied(lambda: (approvals / "false.approved").touch())
            denied(lambda: (web / "unexpected").touch())

        def other_denied():
            with socket.socket(socket.AF_UNIX, socket.SOCK_STREAM) as client:
                denied(lambda: client.connect(str(status_socket)))

        as_user(DEPLOY, deploy_denied)
        as_user(PUBLISH, publish_allowed)
        as_user(OTHER, other_denied)

        # Copy only the audited SSH bridge to the fixture so cwd permissions do not affect DAC.
        bridge = root / "receive.py"
        bridge.write_bytes(Path(__file__).with_name("receive.py").read_bytes())
        with subprocess.Popen((sys.executable, "-EsB", bridge, "--socket", status_socket),
                              stdin=subprocess.PIPE, preexec_fn=lambda: drop(DEPLOY)) as user:
            user.stdin.write(b"test-stream")
            user.stdin.close()
            server, _ = listener.accept()
            with server:
                server.settimeout(10)
                with server.makefile("rb") as stream:
                    assert stream.read() == b"test-stream"
                server.sendall(b"\x00")
            assert user.wait(timeout=10) == 0
    print("Linux DAC and socket: deploy cannot write, link, see inflight files or approve Stable; publisher rights scoped; bridge passed")


if __name__ == "__main__":
    with TemporaryDirectory(prefix="rucm-linux-acl-") as directory:
        suite(Path(directory))
