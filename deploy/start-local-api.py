#!/usr/bin/env python3
"""Create and start a dedicated physical-PC LabMonitor test deployment."""
import json
import os
from pathlib import Path
import secrets
import subprocess
import sys

root = Path(__file__).resolve().parent.parent
state = root / '.local' / 'labmonitor'
address = sys.argv[1]
os.umask(0o077)
state.mkdir(parents=True, exist_ok=True)
config_file = state / 'deployment.json'
if config_file.exists():
    config = json.loads(config_file.read_text())
    if config['address'] != address:
        raise SystemExit('Existing deployment uses a different IP. Regenerate certificates and packages deliberately.')
else:
    config = dict(address=address, database_password=secrets.token_hex(24),
                  admin_password=secrets.token_urlsafe(20), tls_password=secrets.token_hex(24))
    config_file.write_text(json.dumps(config, indent=2))

def run(*args, **kwargs):
    return subprocess.run(args, check=True, **kwargs)

cert = state / 'server.crt'
if not cert.exists():
    run('openssl', 'req', '-x509', '-newkey', 'rsa:3072', '-nodes', '-days', '365',
        '-keyout', str(state / 'server.key'), '-out', str(cert),
        '-subj', '/CN=LabMonitor Physical PC Test',
        '-addext', f'subjectAltName=IP:{address},IP:127.0.0.1,DNS:localhost',
        '-addext', 'basicConstraints=critical,CA:TRUE')
    tls_env = dict(os.environ, LM_PFX_PASSWORD=config['tls_password'])
    run('openssl', 'pkcs12', '-export', '-in', str(cert),
        '-inkey', str(state / 'server.key'), '-out', str(state / 'server.pfx'),
        '-passout', 'env:LM_PFX_PASSWORD', env=tls_env)

db_env = state / 'database.env'
db_env.write_text('POSTGRES_DB=labmonitor\nPOSTGRES_USER=labmonitor\nPOSTGRES_PASSWORD=' + config['database_password'] + '\n')
existing = subprocess.run(['docker', 'container', 'inspect', 'labmonitor-physical-db'],
                          stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
if existing.returncode:
    run('docker', 'run', '-d', '--name', 'labmonitor-physical-db', '--restart', 'unless-stopped',
        '--env-file', str(db_env), '-p', '127.0.0.1:35432:5432',
        '-v', 'labmonitor-physical-data:/var/lib/postgresql/data', 'postgres:17-alpine')
else:
    run('docker', 'start', 'labmonitor-physical-db')

env = {
    'ASPNETCORE_ENVIRONMENT': 'Production',
    'ASPNETCORE_URLS': f'https://127.0.0.1:5443;https://{address}:5443',
    'ASPNETCORE_Kestrel__Certificates__Default__Path': str(state / 'server.pfx'),
    'ASPNETCORE_Kestrel__Certificates__Default__Password': config['tls_password'],
    'ConnectionStrings__LabMonitor': 'Host=127.0.0.1;Port=35432;Database=labmonitor;Username=labmonitor;Password=' + config['database_password'],
    'LabMonitor__BootstrapAdminPassword': config['admin_password'],
    'LabMonitor__KeysDirectory': str(state / 'data-protection'),
}
env_file = state / 'server.env'
env_file.write_text(''.join(f'{key}="{value}"\n' for key, value in env.items()))
unit_dir = Path.home() / '.config/systemd/user'
unit_dir.mkdir(parents=True, exist_ok=True)
unit = unit_dir / 'labmonitor-physical.service'
publish = root / 'web/server/publish/physical-pc'
unit.write_text(f'''[Unit]
Description=LabMonitor API on physical PC
After=network.target

[Service]
WorkingDirectory={publish}
EnvironmentFile={env_file}
ExecStart="{publish / 'LabMonitor.Server'}"
Restart=on-failure
RestartSec=10
UMask=0077

[Install]
WantedBy=default.target
''')
run('systemctl', '--user', 'daemon-reload')
run('systemctl', '--user', 'enable', '--now', 'labmonitor-physical.service')
credentials = state / 'LOGIN.txt'
credentials.write_text(f'LabMonitor physical PC\nURL: https://{address}:5443/\nUsername: admin\nPassword: {config["admin_password"]}\n')
print(f'Login details: {credentials}')
print(f'Health endpoint: https://{address}:5443/healthz')
