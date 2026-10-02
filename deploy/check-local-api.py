#!/usr/bin/env python3
"""Check certificate, database health, administrator login, and authenticated access."""
import http.cookiejar
import json
from pathlib import Path
import ssl
import urllib.request

root = Path(__file__).resolve().parent.parent
state = root / '.local/labmonitor'
config = json.loads((state / 'deployment.json').read_text())
base = f'https://{config["address"]}:5443'
context = ssl.create_default_context(cafile=str(state / 'server.crt'))
cookies = http.cookiejar.CookieJar()
client = urllib.request.build_opener(urllib.request.HTTPSHandler(context=context),
                                    urllib.request.HTTPCookieProcessor(cookies))
for path in ('/healthz', '/'):
    with client.open(base + path, timeout=10) as response:
        print(path, response.status, response.read(40).decode(errors='replace'))
payload = json.dumps(dict(username='admin', password=config['admin_password'])).encode()
request = urllib.request.Request(base + '/api/ui/auth/login', data=payload,
    headers={'Content-Type': 'application/json', 'X-LabMonitor-Request': '1'})
with client.open(request, timeout=10) as response:
    print('Admin login:', response.status)
with client.open(base + '/api/ui/auth/me', timeout=10) as response:
    print('Authenticated session:', response.status, response.read().decode())
with client.open(base + '/api/ui/devices', timeout=10) as response:
    print('Device listing:', response.status)
request = urllib.request.Request(base + '/api/ui/auth/logout', data=b'',
    headers={'X-LabMonitor-Request': '1'})
with client.open(request, timeout=10) as response:
    print('Test session signed out:', response.status)
