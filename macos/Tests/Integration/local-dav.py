"""Run the write tests only against a disposable authenticated loopback server."""
import os
from pathlib import Path
import secrets
import socketserver
import ssl
import subprocess
import sys
import tempfile
import threading
from wsgiref.simple_server import make_server, WSGIServer

import radicale


class LocalServer(WSGIServer):
    # No reverse DNS lookup for a local-only test server.
    def server_bind(self):
        socketserver.TCPServer.server_bind(self)
        self.server_name, self.server_port = self.server_address
        self.setup_environ()


with tempfile.TemporaryDirectory(prefix="tickumo-dav-") as work:
    root = Path(work)
    password = secrets.token_hex(24)
    (root / "users").write_text(f"tickumo:{password}\n")
    config = root / "server.conf"
    config.write_text(f"""[auth]
type = htpasswd
htpasswd_filename = {root / 'users'}
htpasswd_encryption = plain
[storage]
filesystem_folder = {root / 'collections'}
[logging]
level = error
""")
    os.environ["RADICALE_CONFIG"] = str(config)
    # This single-use certificate is trusted only by the second test session. No Keychain edits.
    (root / "tls.cnf").write_text("""[req]
distinguished_name=subject
prompt=no
x509_extensions=ext
[subject]
CN=127.0.0.1
[ext]
subjectAltName=IP:127.0.0.1
basicConstraints=critical,CA:FALSE
keyUsage=critical,digitalSignature,keyEncipherment
extendedKeyUsage=serverAuth
""")
    subprocess.run(["openssl", "req", "-x509", "-newkey", "rsa:2048", "-nodes", "-sha256",
                    "-days", "1", "-config", "tls.cnf", "-keyout", "key.pem", "-out", "cert.pem"],
                   cwd=root, stderr=subprocess.PIPE, check=True)
    subprocess.run(["openssl", "x509", "-in", "cert.pem", "-outform", "DER", "-out", "cert.der"],
                   cwd=root, check=True)
    for secure in (False, True):
        with make_server("127.0.0.1", 0, radicale.application, server_class=LocalServer) as server:
            env = dict(os.environ, TICKUMO_TEMP_DAV=password)
            env.pop("TICKUMO_TEMP_CERT", None)
            if secure:
                tls = ssl.SSLContext(ssl.PROTOCOL_TLS_SERVER)
                tls.load_cert_chain(root / "cert.pem", root / "key.pem")
                server.socket = tls.wrap_socket(server.socket, server_side=True)
                env["TICKUMO_TEMP_CERT"] = str(root / "cert.der")
            thread = threading.Thread(target=server.serve_forever, daemon=True)
            thread.start()
            try:
                subprocess.run([sys.argv[1], "dav", str(server.server_port)], check=True, timeout=90, env=env)
            finally:
                server.shutdown()
                thread.join()
