"""Disposable loopback SSH transport for the acceptance suite."""
from concurrent.futures import ThreadPoolExecutor
import socket
import subprocess
from threading import Event

import paramiko


def transfer(command, env, payload, *, disconnect=False):
    host_key = paramiko.RSAKey.generate(2048)
    client_key = paramiko.RSAKey.generate(2048)
    shell = Event()
    received = Event()

    class Server(paramiko.ServerInterface):
        def check_auth_publickey(self, username, key):
            return (paramiko.AUTH_SUCCESSFUL if username == "rucm-deploy" and key == client_key
                    else paramiko.AUTH_FAILED)

        def check_channel_request(self, kind, _channel):
            return (paramiko.OPEN_SUCCEEDED if kind == "session" else
                    paramiko.OPEN_FAILED_ADMINISTRATIVELY_PROHIBITED)

        def check_channel_shell_request(self, _channel):
            shell.set()
            return True

    with socket.socket() as listener, ThreadPoolExecutor(max_workers=1) as pool:
        listener.bind(("127.0.0.1", 0))
        listener.listen()
        listener.settimeout(15)
        port = listener.getsockname()[1]

        def receive():
            sock, _ = listener.accept()
            with paramiko.Transport(sock) as server:
                server.add_server_key(host_key)
                server.start_server(server=Server())
                channel = server.accept(15)
                assert channel and shell.wait(15), "SSH receiver channel did not open"
                channel.settimeout(15)
                data = bytearray()
                while chunk := channel.recv(64 * 1024):
                    data.extend(chunk)
                    assert len(data) <= len(payload)
                    received.set()
                assert bytes(data) == payload, "SSH receiver saw a different stream"
                result = subprocess.run(command, input=data, env=env, capture_output=True, timeout=30)
                if not disconnect:
                    channel.send_exit_status(result.returncode)
                return result

        outcome = pool.submit(receive)
        with paramiko.SSHClient() as client:
            client.get_host_keys().add(f"[127.0.0.1]:{port}", host_key.get_name(), host_key)
            client.connect("127.0.0.1", port, "rucm-deploy", pkey=client_key, timeout=15,
                           look_for_keys=False, allow_agent=False)
            with client.get_transport().open_session(timeout=15) as channel:
                channel.invoke_shell()
                channel.sendall(payload)
                assert received.wait(15), "SSH receiver got no bytes"
                if disconnect:
                    client.close()
                else:
                    channel.shutdown_write()
                    assert channel.recv_exit_status() == 0, outcome.result(timeout=30).stderr
        return outcome.result(timeout=30)
