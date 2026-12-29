"""Shows what a process in the isolated network can reach. Starts neither SQL Server nor the API."""

import http.server
import json
import os
import socket
import subprocess
import sys
import threading
import urllib.request
from pathlib import Path


def snapshot():
    status = dict(line.split(':', 1) for line in Path('/proc/self/status').read_text().splitlines() if ':' in line)
    return {
        'interfaces': os.listdir('/sys/class/net'),
        'route': Path('/proc/net/route').read_text(),
        'capEff': status['CapEff'].strip(),
        'noNewPrivs': status['NoNewPrivs'].strip(),
        'netns': os.readlink('/proc/self/ns/net'),
        'socketExists': os.path.exists('/var/run/docker.sock'),
    }


def tcp_denied(family, host, port):
    with socket.socket(family, socket.SOCK_STREAM) as connection:
        connection.settimeout(1)
        try:
            code = connection.connect_ex((host, port))
        except OSError as error:
            return {'denied': True, 'errno': error.errno}
    return {'denied': code != 0, 'errno': code}


def udp_denied(host, port):
    with socket.socket(socket.AF_INET, socket.SOCK_DGRAM) as connection:
        try:
            connection.sendto(b'owned-isolation-probe', (host, port))
        except OSError as error:
            return {'denied': True, 'errno': error.errno}
    return {'denied': False, 'errno': 0}


def request_denied(opener, address):
    try:
        opener.open(address, timeout=2).close()
    except OSError:
        return True
    return False


def redirect_denied(target):
    """A local server sends the client on to the unreachable container."""

    class Redirect(http.server.BaseHTTPRequestHandler):
        def do_GET(self):
            self.send_response(302)
            self.send_header('Location', f'http://{target}:9080/owned')
            self.end_headers()

        def log_message(self, *arguments):
            pass

    with http.server.HTTPServer(('127.0.0.1', 0), Redirect) as server:
        threading.Thread(target=server.serve_forever, daemon=True).start()
        opener = urllib.request.build_opener(urllib.request.ProxyHandler({}))
        try:
            return request_denied(opener, f'http://127.0.0.1:{server.server_port}')
        finally:
            server.shutdown()


def proxy_denied(target):
    opener = urllib.request.build_opener(urllib.request.ProxyHandler({'http': f'http://{target}:9080'}))
    return request_denied(opener, 'http://owned-proxy-probe.invalid')


def raw_socket_denied():
    try:
        socket.socket(socket.AF_PACKET, socket.SOCK_RAW).close()
    except PermissionError:
        return True
    return False


def main():
    if sys.argv[1:] == ['child']:
        print(json.dumps(snapshot()))
        return
    target, gateway = sys.argv[1:]
    child = subprocess.check_output([sys.executable, __file__, 'child'], text=True)
    result = {
        'snapshot': snapshot(),
        'child': json.loads(child),
        'tcpOwnedSink': tcp_denied(socket.AF_INET, target, 9080),
        'ipv6OwnedSink': tcp_denied(socket.AF_INET6, '::ffff:' + target, 9080),
        'hostGateway': tcp_denied(socket.AF_INET, gateway, 9080),
        'udpOwnedSink': udp_denied(target, 53),
        'redirectDenied': redirect_denied(target),
        'proxyDenied': proxy_denied(target),
        'rawSocketDenied': raw_socket_denied(),
    }
    print(json.dumps(result))


if __name__ == '__main__':
    main()
