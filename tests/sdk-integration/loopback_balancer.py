"""A local TCP listener whose next connection can be directed to a surviving Core."""
import select
import socket
import socketserver
import threading


class Connection(socketserver.BaseRequestHandler):
    def handle(self):
        try:
            with socket.create_connection(("127.0.0.1", self.server.destination), timeout=4) as target:
                target.settimeout(None)
                pair = [self.request, target]
                while True:
                    for source in select.select(pair, [], [])[0]:
                        data = source.recv(65536)
                        if not data:
                            return
                        (target if source is self.request else self.request).sendall(data)
        except OSError:
            return


class LoopbackBalancer(socketserver.ThreadingTCPServer):
    daemon_threads = True

    def __init__(self, port):
        super().__init__(("127.0.0.1", 0), Connection)
        self.destination = port

    def __enter__(self):
        self.thread = threading.Thread(target=self.serve_forever, daemon=True)
        self.thread.start()
        return self

    def __exit__(self, *args):
        self.shutdown()
        self.server_close()
        self.thread.join()
