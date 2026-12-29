"""Signs what the host measures about a test process. The private key never leaves the memory of the host."""

import base64
import json
import time

from cryptography.hazmat.primitives import hashes
from cryptography.hazmat.primitives.asymmetric import padding

RUN_LABEL = 'taskrite.acceptance.run'
# The process that reads the grant accepts at most 30 minutes.
LIFETIME_SECONDS = 29 * 60


def process_identity(docker, container):
    """Reads who process 1 of the container is, without starting anything in it but a shell."""
    command = 'cat /etc/hostname; readlink /proc/1/ns/net; readlink /proc/1/ns/pid; cat /proc/1/stat'
    hostname, network, processes, stat = docker('exec', container, 'sh', '-c', command).stdout.strip().splitlines()
    details = json.loads(docker('inspect', container).stdout)[0]
    if details['Id'] != container or not details['Config']['Labels'].get(RUN_LABEL):
        raise RuntimeError('BLOCKED_SAFETY:CONTAINER_NOT_OWNED')
    mode = details['HostConfig']['NetworkMode']
    return {
        'ContainerId': container,
        'Hostname': hostname,
        'Netns': network,
        'PidNamespace': processes,
        'Pid': 1,
        # Field 22 of /proc/1/stat; the name in parentheses may contain spaces.
        'StartTicks': stat[stat.rfind(')') + 2 :].split()[19],
        'NamespaceOwnerId': mode.split(':', 1)[1] if mode.startswith('container:') else container,
    }


def grant(docker, container, key, root, run, role, nonce, artifact_hash, change=None):
    content = {
        'Version': 'TestIsolationContract/V1:docker-loopback/v1',
        'RunId': run,
        'Role': role,
        'ArtifactSha256': artifact_hash,
        'Catalog': f'TaskRite_Docker_{run}_Test',
        'Nonce': nonce,
        'SqlHostname': 'sql-' + run[:12],
        'ExpiresUnix': int(time.time()) + LIFETIME_SECONDS,
        **process_identity(docker, container),
    }
    if change:
        change(content)
    data = json.dumps(content, separators=(',', ':')).encode()
    signature = key.sign(data, padding.PKCS1v15(), hashes.SHA256())

    folder = root / 'artifacts/security-ci' / run / container[:12]
    folder.mkdir(parents=True, exist_ok=True)
    (folder / 'admission.json').write_bytes(data)
    (folder / 'admission.json.sig').write_bytes(signature)

    # "docker cp" refuses a read-only container, so a shell in it writes the files. The signature comes last,
    # because the test process waits for it.
    write(docker, container, 'admission.json', 'cat', data.decode())
    write(docker, container, 'admission.json.sig', 'base64 -d', base64.b64encode(signature).decode())


def write(docker, container, name, reader, text):
    command = f'umask 077; {reader} > /tmp/{name}.new && mv /tmp/{name}.new /tmp/{name}'
    docker('exec', '-i', container, 'sh', '-c', command, stdin=text)
