"""Runs the SQL Server tests in containers of their own. See README.md in this directory.

The run fails closed: a test process starts only after the network, the container and the SQL Server have proved
that they belong to this run. Containers get no network, no published port, no bind mount and no Docker socket, and
only what this run created is removed.
"""

import argparse
import hashlib
import ipaddress
import json
import os
import re
import secrets
import shutil
import subprocess
import sys
import time
import uuid
import xml.etree.ElementTree as ET
from pathlib import Path

from cryptography.hazmat.primitives import serialization
from cryptography.hazmat.primitives.asymmetric import rsa

from docker_admission import grant

HERE = Path(__file__).resolve().parent
ROOT = HERE.parents[1]
EVIDENCE = ROOT / 'artifacts/security-ci/evidence'
RUN = uuid.uuid4().hex
RUN_LABEL = 'taskrite.acceptance.run'
PREFIX = 'taskrite-integration-' + RUN
RUN_DIRECTORY = ROOT / 'artifacts/security-ci' / RUN

PYTHON_IMAGE = 'python:3.12-alpine'
DOTNET_IMAGE = 'mcr.microsoft.com/dotnet/aspnet'
SQL_IMAGE = 'mcr.microsoft.com/mssql/server'
BROKER_IMAGE = 'rabbitmq:3.13.7-alpine'
LOCAL_ENGINES = {'npipe:////./pipe/dockerDesktopLinuxEngine', 'unix:///var/run/docker.sock'}

TEST_NAMESPACE = 'TaskRite.Api.IntegrationTests'
INTEGRATION_OUTPUT = 'Tests/TaskRite.Api.IntegrationTests/bin/Release/net10.0'
MIGRATOR_OUTPUT = 'Tests/TaskRite.DatabaseMigrator.Tests/bin/Release/net10.0'
RUNNER_OUTPUT = 'Tests/SecurityCiRunner/bin/Release/net10.0'
# Passes only outside a container, where the test helpers have to refuse to create a database.
UNISOLATED_TEST = 'TaskRite.DatabaseMigrator.Tests.SafeMigrationTests.MissingNativeSandboxBlocksBeforeTestDatabaseCreation'

# Source and static test data only: never settings, licences, uploads or backups.
SOURCE_DIRECTORIES = {'Controllers', 'Extensions', 'Hubs', 'Middleware', 'src', 'Tests', 'database', 'test-infrastructure'}
SKIPPED_DIRECTORIES = {'.git', '.vs', 'bin', 'obj', 'artifacts', 'uploads', 'docs', 'Backups', 'TestResults'}
SOURCE_SUFFIXES = {'.cs', '.csproj', '.sln', '.sql', '.md', '.sha256', '.json', '.ps1', '.sh'}
SECRET_PREFIXES = ('appsettings', '.env')

REFUSED = 41
WAIT_FOREVER = ['python', '-c', 'import time; time.sleep(3600)']


def require(condition, message):
    if not condition:
        raise RuntimeError(message)


def sha256(path):
    return hashlib.sha256(path.read_bytes()).hexdigest()


class Report:
    """The JSON and JUnit files of a run. Passwords never reach them."""

    def __init__(self, profile, classes):
        self.started = time.monotonic()
        self.secrets = []
        self.data = {
            'runId': RUN,
            'schemaProfile': profile,
            'selection': classes or 'all tests',
            'dockerIsolation': 'BLOCKED',
            'admission': [],
            'suites': {},
        }

    def scrub(self, text):
        for value in self.secrets:
            text = text.replace(value, '[SYNTHETIC_PASSWORD_REDACTED]')
        return text

    def step(self, name):
        self.data['stage'] = name
        self.save()
        print(name, flush=True)

    def log(self, name, text):
        (EVIDENCE / f'{name}-{RUN}.log').write_text(self.scrub(text), encoding='utf-8')

    def save(self):
        self.data['elapsedSeconds'] = round(time.monotonic() - self.started, 3)
        text = self.scrub(json.dumps(self.data, indent=2))
        (EVIDENCE / f'run-{RUN}.json').write_text(text, encoding='utf-8')
        for role, suite in self.data['suites'].items():
            self._junit(role, suite)

    def _junit(self, role, suite):
        cases = suite['cases']
        failed = sum(case['status'] == 'FAIL' for case in cases)
        skipped = sum(case['status'] == 'BLOCKED' for case in cases)
        root = ET.Element('testsuite', name=role, tests=str(len(cases)), failures=str(failed), skipped=str(skipped))
        for case in cases:
            node = ET.SubElement(root, 'testcase', name=case['name'], time=str(case.get('seconds', 0)))
            if case['status'] == 'FAIL':
                failure = ET.SubElement(node, 'failure', message=self.scrub(case.get('message') or 'test failed'))
                failure.text = self.scrub(case.get('exception') or '')
            elif case['status'] == 'BLOCKED':
                ET.SubElement(node, 'skipped', message=self.scrub(case.get('reason') or 'blocked'))
        if suite['exitCode'] != 0 and not failed:
            node = ET.SubElement(root, 'testcase', name='runner-or-startup')
            ET.SubElement(node, 'failure', message='The runner failed, see the JSON file of this run.')
        ET.ElementTree(root).write(EVIDENCE / f'{role}-{RUN}.xml', encoding='utf-8', xml_declaration=True)


class Docker:
    """The local Docker engine, and everything this run has created in it."""

    def __init__(self, report):
        self.report = report
        self.context = os.environ.get('TASKRITE_DOCKER_CONTEXT', 'desktop-linux' if os.name == 'nt' else 'default')
        self.environment = {key: value for key, value in os.environ.items() if not key.upper().startswith('DOCKER_')}
        self.containers = []
        self.volumes = []
        self.networks = []
        self.images = []

    def __call__(self, *args, allow_failure=False, stdin=None):
        self._require_local_engine()
        result = self._run('docker', '--context', self.context, *args, stdin=stdin)
        if result.returncode and not allow_failure:
            raise RuntimeError(f'DOCKER_{args[0]}:{self.report.scrub(result.stderr[:800])}')
        return result

    def _run(self, *command, stdin=None):
        return subprocess.run(
            command, env=self.environment, input=stdin, capture_output=True, text=True, encoding='utf-8', timeout=180
        )

    def _require_local_engine(self):
        result = self._run('docker', 'context', 'inspect', self.context)
        local = result.returncode == 0 and json.loads(result.stdout)[0]['Endpoints']['docker']['Host'] in LOCAL_ENGINES
        require(local, 'BLOCKED_SAFETY:LOCAL_CONTEXT_REQUIRED')

    def inspect(self, kind, name):
        return json.loads(self(kind, 'inspect', name).stdout)[0]

    def base_image(self, name):
        image = self.inspect('image', name)
        require(image.get('RepoDigests'), 'BLOCKED_ENVIRONMENT:IMAGE_WITHOUT_DIGEST:' + name)
        return image

    def run(self, name, image, command=(), *, network, user, limits=(), options=()):
        """Starts a container without privileges, on a read-only file system."""
        memory, cpus, processes = limits or ('1g', '2', '256')
        container = self(
            *('run', '-d', '--name', f'{PREFIX}-{name}', '--label', f'{RUN_LABEL}={RUN}'),
            *('--network', network, '--read-only', '--user', user),
            *('--cap-drop', 'ALL', '--security-opt', 'no-new-privileges:true'),
            *('--memory', memory, '--cpus', cpus, '--pids-limit', processes),
            *options,
            image,
            *command,
        ).stdout.strip()
        self.containers.append(container)
        self._require_isolated(self.owned(container), image, network)
        return container

    @staticmethod
    def _require_isolated(container, image, network):
        host = container['HostConfig']
        mounts = container['Mounts']
        isolated = (
            container['Image'] == image
            and host['NetworkMode'] == network
            and host['ReadonlyRootfs']
            and not host['PortBindings']
            and not host['Privileged']
            and host['CapDrop'] == ['ALL']
            and not any(mount['Type'] == 'bind' or mount.get('Source') == '/var/run/docker.sock' for mount in mounts)
        )
        require(isolated, 'BLOCKED_SAFETY:CONTAINER_NOT_ISOLATED')

    def build(self, name, directory):
        tag = f'{PREFIX}-{name}'
        self('build', '--network', 'none', '--pull=false', '-q', '-t', tag, str(directory))
        image = self.inspect('image', tag)['Id']
        self.images.append(image)
        return image

    def owned(self, container):
        details = json.loads(self('inspect', container).stdout)[0]
        ours = details['Config']['Labels'].get(RUN_LABEL) == RUN and details['Name'].lstrip('/').startswith(PREFIX)
        require(ours, 'CLEANUP_OWNERSHIP_REQUIRED')
        return details

    def wait(self, container, seconds):
        """Returns the exit code and the output of a container that ends by itself."""
        deadline = time.monotonic() + seconds
        while self.owned(container)['State']['Running']:
            require(time.monotonic() < deadline, 'OWNED_PROCESS_DEADLINE')
            time.sleep(1)
        log = self('logs', container)
        return int(self('wait', container).stdout.strip()), log.stdout + log.stderr

    def foreign_containers(self):
        """The containers no test run has created."""
        everything = self('ps', '-aq').stdout.split()
        return set(everything) - set(self('ps', '-aq', '--filter', 'label=' + RUN_LABEL).stdout.split())

    def remove_everything(self):
        """Removes what this run created, after checking once more that it is ours. Returns what is left."""
        left = []

        def remove(kind, name, *command):
            try:
                if kind == 'container':
                    self.owned(name)
                else:
                    details = self.inspect(kind, name)
                    labels = details['Config']['Labels'] if kind == 'image' else details['Labels']
                    require(labels.get(RUN_LABEL) == RUN, 'CLEANUP_OWNERSHIP_REQUIRED')
                self(*command, name)
            except (RuntimeError, KeyError, subprocess.SubprocessError) as error:
                left.append({kind: name, 'error': type(error).__name__})

        for name in reversed(self.containers):
            remove('container', name, 'rm', '-f')
        for name in self.volumes:
            remove('volume', name, 'volume', 'rm')
        for name in self.networks:
            remove('network', name, 'network', 'rm')
        for name in self.images:
            remove('image', name, 'image', 'rm')
        return left


class TestRun:
    def __init__(self, options):
        self.options = options
        self.report = Report('canonical' if options.canonical else 'stabilized', options.integration_class)
        self.docker = Docker(self.report)
        self.key = rsa.generate_private_key(public_exponent=65537, key_size=2048)
        self.nonce = secrets.token_hex(32)
        self.test_password = 'Aa1!' + secrets.token_hex(24)
        self.admin_password = 'Aa1!' + secrets.token_hex(24)
        self.report.secrets += [self.test_password, self.admin_password]
        self.sql_identity = {}

    def execute(self):
        report = self.report
        try:
            report.step('local-engine-and-inputs')
            if not self.options.integration_only:
                self.check_refusal_outside_a_container()
            engine = json.loads(self.docker('info', '--format', '{{json .}}').stdout)
            require(engine['OSType'] == 'linux', 'BLOCKED_ENVIRONMENT:LINUX_ENGINE_REQUIRED')
            before = self.docker.foreign_containers()

            report.step('network-isolation')
            self.create_isolated_network()
            report.step('test-image')
            self.build_test_image()
            report.step('signed-admission-before-sql')
            self.check_admission_before_sql()
            report.step('sql-server')
            self.start_sql_server()
            self.create_test_database()
            report.step('signed-sql-identity')
            self.check_sql_identity()
            report.step('message-broker')
            self.start_broker()
            for role in self.roles():
                report.step('tests-' + role)
                self.run_tests(role)
            require(before <= set(self.docker('ps', '-aq').stdout.split()), 'FOREIGN_CONTAINER_DISAPPEARED')
        except (Exception, KeyboardInterrupt) as error:
            report.data['failure'] = {'type': type(error).__name__, 'detail': report.scrub(str(error))[:1200]}
            print(json.dumps(report.data['failure']), flush=True)
        finally:
            report.step('cleanup')
            report.data['notRemoved'] = self.docker.remove_everything()
        report.step('complete')
        return self.summarize()

    def roles(self):
        if self.options.migrator_only:
            return ['migrator']
        return ['integration'] if self.options.integration_only else ['integration', 'migrator']

    def summarize(self):
        data = self.report.data
        summary = {
            'runId': RUN,
            'isolation': data['dockerIsolation'],
            'suiteCases': {role: len(suite['cases']) for role, suite in data['suites'].items()},
            'failure': data.get('failure'),
            'cleanupOK': not data['notRemoved'],
        }
        print(json.dumps(summary), flush=True)
        passed = all(suite['cases'] and suite['exitCode'] == 0 for suite in data['suites'].values())
        complete = list(data['suites']) == self.roles()
        return 0 if passed and complete and not data.get('failure') and not data['notRemoved'] else 1

    def check_refusal_outside_a_container(self):
        name = f'outside-container-{RUN}'
        project = 'Tests/TaskRite.DatabaseMigrator.Tests/TaskRite.DatabaseMigrator.Tests.csproj'
        result = subprocess.run(
            [
                *('dotnet', 'test', project, '-c', 'Release', '--no-build', '--no-restore', '--verbosity', 'quiet'),
                *('--filter', 'FullyQualifiedName=' + UNISOLATED_TEST),
                *('--logger', f'trx;LogFileName={name}.trx', '--results-directory', str(EVIDENCE)),
            ],
            cwd=ROOT,
            env=self.docker.environment,
            capture_output=True,
            text=True,
            encoding='utf-8',
            timeout=120,
        )
        self.report.log('outside-container', result.stdout + result.stderr)
        namespace = {'t': 'http://microsoft.com/schemas/VisualStudio/TeamTest/2010'}
        cases = ET.parse(EVIDENCE / f'{name}.trx').findall('.//t:UnitTestResult', namespace)
        outcome = [(case.attrib['testName'], case.attrib['outcome']) for case in cases]
        require(result.returncode == 0 and outcome == [(UNISOLATED_TEST, 'Passed')], 'UNISOLATED_DATABASE_NOT_REFUSED')

    def create_isolated_network(self):
        """All later containers share the network namespace of one container that has no network."""
        docker = self.docker
        python = docker.base_image(PYTHON_IMAGE)['Id']
        control = docker('network', 'create', '--internal', '--label', f'{RUN_LABEL}={RUN}', PREFIX + '-control').stdout.strip()
        docker.networks.append(control)
        network = docker.inspect('network', control)
        require(network['Internal'], 'BLOCKED_SAFETY:INTERNAL_NETWORK_REQUIRED')
        address = network['IPAM']['Config'][0]
        target = str(list(ipaddress.ip_network(address['Subnet']).hosts())[1])

        nobody = '65534:65534'
        server = ['python', '-m', 'http.server', '9080', '--bind', '0.0.0.0']
        docker.run('sink', python, server, network=control, user=nobody, options=['--ip', target])
        boundary = docker.run('boundary', python, WAIT_FOREVER, network='none', user=nobody)
        self.network = 'container:' + boundary
        scratch = ['--tmpfs', '/tmp:rw,noexec,nosuid,size=1m,mode=1777']
        self.probe = docker.run('network-probe', python, WAIT_FOREVER, network=self.network, user=nobody, options=scratch)

        probe = (HERE / 'docker-probe.py').read_text(encoding='utf-8')
        docker('exec', '-i', self.probe, 'sh', '-c', 'cat > /tmp/probe.py', stdin=probe)
        observed = json.loads(docker('exec', self.probe, 'python', '/tmp/probe.py', target, address['Gateway']).stdout)
        self.report.data['networkBoundary'] = observed
        process, child = observed['snapshot'], observed['child']
        isolated = (
            process['interfaces'] == ['lo']
            and len(process['route'].splitlines()) == 1
            and process['capEff'] == child['capEff'] == '0000000000000000'
            and process['noNewPrivs'] == '1'
            and process['netns'] == child['netns']
            and not process['socketExists']
            and all(observed[name]['denied'] for name in ('tcpOwnedSink', 'hostGateway', 'udpOwnedSink', 'ipv6OwnedSink'))
            and all(observed[name] for name in ('proxyDenied', 'redirectDenied', 'rawSocketDenied'))
        )
        require(isolated, 'BLOCKED_SAFETY:NETWORK_REACHABLE')
        joined = docker('network', 'connect', control, boundary, allow_failure=True).returncode == 0
        require(not joined, 'BLOCKED_SAFETY:NETWORK_CAN_BE_JOINED')
        self.report.data['dockerIsolation'] = 'PASS'

    def build_test_image(self):
        """Puts the sources, the compiled tests and the public key of this run into an image."""
        context = RUN_DIRECTORY / 'test-image'
        work = context / 'work'
        for path in source_files():
            copy(path, work / path.relative_to(ROOT))
        # The runner comes last: it is compiled against the assemblies of the other two.
        for output in (INTEGRATION_OUTPUT, MIGRATOR_OUTPUT, RUNNER_OUTPUT):
            for path in compiled_files(ROOT / output):
                copy(path, work / INTEGRATION_OUTPUT / path.relative_to(ROOT / output))
        shutil.copytree(HERE / 'fixtures', context / 'fixtures')
        (context / 'authority.pem').write_bytes(
            self.key.public_key().public_bytes(serialization.Encoding.PEM, serialization.PublicFormat.SubjectPublicKeyInfo)
        )
        digest = digest_of(self.docker.base_image(DOTNET_IMAGE + ':10.0'), DOTNET_IMAGE)
        (context / 'Dockerfile').write_text(
            f'FROM {digest}\n'
            f'LABEL {RUN_LABEL}="{RUN}"\n'
            'COPY work/ /work/\n'
            'COPY fixtures/ /fixture-inputs/\n'
            'COPY authority.pem /taskrite-isolation/authority.pem\n'
            f'WORKDIR /work/{INTEGRATION_OUTPUT}\n',
            encoding='utf-8',
        )
        self.runner_hash = sha256(work / INTEGRATION_OUTPUT / 'Runner.dll')
        self.test_image = self.docker.build('tests', context)
        hashes = {path.relative_to(context).as_posix(): sha256(path) for path in context.rglob('*') if path.is_file()}
        self.report.data['testImage'] = {'id': self.test_image, 'baseDigest': digest, 'inputHashes': hashes}

    def start_runner(self, role, name, *, change=None, key=None, environment=None):
        """Starts the test runner. It does nothing before it has read the grant that is signed for this process."""
        values = {
            'TZ': 'Europe/Istanbul',
            'TASKRITE_DOCKER_TEST_PASSWORD': self.test_password,
            'TASKRITE_DOCKER_FIXTURE_PROFILE': self.report.data['schemaProfile'],
            'TASKRITE_TEST_RABBITMQ_PORT': '5672',
            **(environment or {}),
        }
        options = ['--tmpfs', '/tmp:rw,noexec,nosuid,size=128m,mode=1777']
        options += ['--tmpfs', '/fixtures:rw,noexec,nosuid,size=64m,mode=1777']
        for item in values.items():
            options += ['-e', '='.join(item)]
        command = f'cp -R /fixture-inputs/. /fixtures/ && exec dotnet /work/{INTEGRATION_OUTPUT}/Runner.dll {role} {RUN}'
        container = self.docker.run(
            name,
            self.test_image,
            ['sh', '-c', command],
            network=self.network,
            user='65534:65534',
            options=options,
        )

        def adapt(content):
            content.update(self.sql_identity)
            if change:
                content.update(change)

        grant(self.docker, container, key or self.key, ROOT, RUN, role, self.nonce, self.runner_hash, adapt)
        return container

    def check_grant(self, name, expected, **options):
        container = self.start_runner('admission-probe', 'grant-' + name, **options)
        code, output = self.docker.wait(container, 60)
        self.report.data['admission'].append(
            {'case': name, 'exitCode': code, 'expectedExitCode': expected, 'output': self.report.scrub(output)}
        )
        self.report.save()
        require(code == expected, f'ADMISSION:{name}:{code}:{output[-1000:]}')

    def check_admission_before_sql(self):
        other_key = rsa.generate_private_key(public_exponent=65537, key_size=2048)
        self.check_grant('valid', 0)
        self.check_grant('foreign-run', REFUSED, change={'RunId': 'a' * 32})
        self.check_grant('wrong-artifact', REFUSED, change={'ArtifactSha256': '0' * 64})
        self.check_grant('wrong-pid', REFUSED, change={'Pid': 2})
        self.check_grant('expired', REFUSED, change={'ExpiresUnix': 0})
        self.check_grant('wrong-role', REFUSED, change={'Role': 'integration'})
        self.check_grant('invalid-signature', REFUSED, key=other_key)

    def check_sql_identity(self):
        probe = {'TASKRITE_DOCKER_IDENTITY_PROBE': '1'}
        self.check_grant('sql-valid', 0, environment=probe)
        self.check_grant('wrong-nonce', REFUSED, change={'Nonce': '0' * 64}, environment=probe)
        self.check_grant('wrong-sql-host', REFUSED, change={'SqlHostname': 'foreign-test-host'}, environment=probe)

    def start_sql_server(self):
        docker = self.docker
        digest = digest_of(docker.base_image(SQL_IMAGE + ':2025-latest'), SQL_IMAGE)
        context = RUN_DIRECTORY / 'sql-image'
        context.mkdir(parents=True)
        # The file capability of sqlservr would keep it from starting without privileges. Only that is removed.
        server = '/opt/mssql/bin/sqlservr'
        (context / 'Dockerfile').write_text(
            f'FROM {digest}\n'
            f'LABEL {RUN_LABEL}="{RUN}"\n'
            'USER 0:0\n'
            f'RUN before="$(sha256sum {server})"'
            f' && test "$(getcap {server})" = "{server} cap_net_bind_service=ep"'
            f' && setcap -r {server}'
            f' && test -z "$(getcap {server})"'
            f' && test "$before" = "$(sha256sum {server})"\n'
            'USER 10001:0\n',
            encoding='utf-8',
        )
        image = docker.build('sql', context)

        volume = PREFIX + '-sql-data'
        docker('volume', 'create', '--label', f'{RUN_LABEL}={RUN}', volume)
        docker.volumes.append(volume)
        prepare = docker.run(
            'volume-init',
            image,
            ['-c', 'mkdir /owned/pal-system && chown 10001:0 /owned /owned/pal-system'],
            network='none',
            user='0:0',
            options=['--cap-add', 'CHOWN', '--mount', f'type=volume,source={volume},target=/owned', '--entrypoint', '/bin/sh'],
        )
        require(docker.wait(prepare, 60)[0] == 0, 'SQL_VOLUME_FAILED')

        container = docker.run(
            'sql',
            image,
            network=self.network,
            user='10001:0',
            limits=('4g', '2', '256'),
            options=[
                *('--tmpfs', '/tmp:rw,noexec,nosuid,size=64m,mode=1777'),
                *('--mount', f'type=volume,source={volume},target=/var/opt/mssql'),
                *('--mount', f'type=volume,source={volume},target=/.system,volume-subpath=pal-system'),
                *('--workdir', '/var/opt/mssql', '-e', 'HOME=/var/opt/mssql'),
                *('-e', 'ACCEPT_EULA=Y', '-e', 'MSSQL_PID=Developer', '-e', 'MSSQL_MEMORY_LIMIT_MB=2048'),
                *('-e', 'TZ=Europe/Istanbul', '-e', 'MSSQL_SA_PASSWORD=' + self.admin_password),
            ],
        )
        hostname = docker('exec', container, 'cat', '/proc/sys/kernel/hostname').stdout.strip()
        self.sql_identity = {'SqlContainerId': container, 'SqlHostname': hostname}
        self.report.data['sqlServer'] = {'id': container, 'baseDigest': digest, 'hostname': hostname}

    def create_test_database(self):
        environment = {'HARNESS_SQL_ADMIN_PASSWORD': self.admin_password}
        code, output = self.docker.wait(self.start_runner('bootstrap', 'bootstrap', environment=environment), 240)
        self.report.log('bootstrap', output)
        require(code == 0, 'BOOTSTRAP_FAILED')

    def start_broker(self):
        docker = self.docker
        options = []
        for path, size in (('/tmp', '32m'), ('/var/lib/rabbitmq', '128m'), ('/var/log/rabbitmq', '32m')):
            options += ['--tmpfs', f'{path}:rw,noexec,nosuid,size={size},mode=1777']
        for value in (
            'HOME=/var/lib/rabbitmq',
            'RABBITMQ_NODENAME=rabbit@localhost',
            'RABBITMQ_NODE_IP_ADDRESS=127.0.0.1',
            'RABBITMQ_DEFAULT_USER=taskrite-tests',
            'RABBITMQ_DEFAULT_PASS=isolated-test-only',
            'RABBITMQ_SERVER_ADDITIONAL_ERL_ARGS=+S 2:2',
        ):
            options += ['-e', value]
        broker = docker.run(
            'broker',
            docker.base_image(BROKER_IMAGE)['Id'],
            network=self.network,
            user='999:999',
            limits=('768m', '2', '256'),
            options=options,
        )
        connect = 'import socket; socket.create_connection(("127.0.0.1", 5672), 1).close()'
        deadline = time.monotonic() + 90
        while docker('exec', self.probe, 'python', '-c', connect, allow_failure=True).returncode != 0:
            if time.monotonic() > deadline:
                log = docker('logs', broker)
                self.report.log('broker', log.stdout + log.stderr)
                raise RuntimeError('BLOCKED_ENVIRONMENT:BROKER_STARTUP')
            time.sleep(1)

    def run_tests(self, role):
        classes = self.options.integration_class if role == 'integration' else []
        environment = {'TASKRITE_DOCKER_TEST_CLASS': ';'.join(classes)} if classes else {}
        code, output = self.docker.wait(self.start_runner(role, role, environment=environment), 1800)
        self.report.log(role, output)

        def lines(marker):
            text = self.report.scrub(output)
            return [json.loads(line.split(marker, 1)[1]) for line in text.splitlines() if line.startswith(marker)]

        results = lines('TEST_RESULTS:')
        cases = results[-1] if results else []
        self.report.data['suites'][role] = {
            'exitCode': code,
            'cases': cases,
            'httpObservations': lines('HTTP_OBSERVATION:'),
            'startupFailure': None if results else self.report.scrub(output)[-4000:],
        }
        self.report.save()
        missing = [name for name in classes if not any(case['name'].startswith(name + '.') for case in cases)]
        require(not missing, f'CLASS_WITHOUT_RESULT:{missing}')
        print(f'{role} complete: {len(cases)} cases', flush=True)


def source_files():
    for path in ROOT.rglob('*'):
        parts = path.relative_to(ROOT).parts
        if len(parts) > 1 and parts[0] not in SOURCE_DIRECTORIES or SKIPPED_DIRECTORIES & set(parts):
            continue
        if path.suffix.lower() in SOURCE_SUFFIXES and not path.name.startswith(SECRET_PREFIXES) and path.is_file():
            yield path


def compiled_files(directory):
    for path in directory.rglob('*'):
        settings = path.name.endswith(('.deps.json', '.runtimeconfig.json'))
        if (settings or path.suffix.lower() in {'.dll', '.so', '.sha256'}) and path.is_file():
            yield path


def copy(source, target):
    target.parent.mkdir(parents=True, exist_ok=True)
    shutil.copy2(source, target)


def digest_of(image, repository):
    return next(digest for digest in image['RepoDigests'] if digest.startswith(repository + '@sha256:'))


def test_class(name):
    if not re.fullmatch(re.escape(TEST_NAMESPACE) + r'\.\w+', name):
        raise argparse.ArgumentTypeError(f'expected {TEST_NAMESPACE}.<class>')
    return name


def parse_options():
    parser = argparse.ArgumentParser(description=__doc__.splitlines()[0])
    suites = parser.add_mutually_exclusive_group()
    suites.add_argument('--integration-only', action='store_true')
    suites.add_argument('--migrator-only', action='store_true')
    parser.add_argument(
        '--integration-class', action='append', default=[], type=test_class, help='run only this class; repeatable'
    )
    parser.add_argument('--canonical', action='store_true', help='use a database built only by the migrations')
    return parser.parse_args()


if __name__ == '__main__':
    arguments = parse_options()
    EVIDENCE.mkdir(parents=True, exist_ok=True)
    RUN_DIRECTORY.mkdir(parents=True)
    sys.exit(TestRun(arguments).execute())
