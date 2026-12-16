"""Read-only local dashboard; no external services or third-party web assets."""
from functools import partial
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
import json
from pathlib import Path
from threading import Thread


class Handler(BaseHTTPRequestHandler):
    def __init__(self, *args, engine, **kwargs):
        self.engine = engine
        super().__init__(*args, **kwargs)

    def do_GET(self):
        if self.path == '/api/state':
            body = json.dumps(self.engine.view(), allow_nan=False).encode()
            mime = 'application/json; charset=utf-8'
        elif self.path in ('/', '/index.html'):
            body = Path(__file__).with_name('dashboard.html').read_bytes()
            mime = 'text/html; charset=utf-8'
        else:
            self.send_error(404)
            return
        self.send_response(200)
        self.send_header('Content-Type', mime)
        self.send_header('Content-Length', str(len(body)))
        self.send_header('Cache-Control', 'no-store')
        self.send_header('X-Content-Type-Options', 'nosniff')
        self.end_headers()
        self.wfile.write(body)

    def log_message(self, *args):
        pass


def serve(engine, port):
    server = ThreadingHTTPServer(('127.0.0.1', port), partial(Handler, engine=engine))
    thread = Thread(target=server.serve_forever, name='dashboard', daemon=True)
    thread.start()
    return server
