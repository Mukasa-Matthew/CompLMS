#!/usr/bin/env python3
"""Package the current Windows publish for the physical-PC deployment."""
import json
from pathlib import Path
import shutil
import sys
import zipfile

root = Path(__file__).resolve().parent.parent
state = root / '.local/labmonitor'
config = json.loads((state / 'deployment.json').read_text())
destination = Path(sys.argv[1])
destination.mkdir(parents=True, exist_ok=False)
files = destination / 'files'
files.mkdir()
agent = root / 'Agent Monitor'
helper = agent / 'deploy/windows-test'
for path in helper.glob('*.cmd'):
    shutil.copy2(path, destination / path.name)
installer = destination / '2-Install-Service.cmd'
installer.write_text('@echo off\r\n' +
    f'powershell.exe -NoProfile -ExecutionPolicy Bypass -File "%~dp0files\\LabMonitorTest.ps1" -Action Install -ServerUrl "https://{config["address"]}:5443/"\r\n')
for name in ('LabMonitor.Agent.exe', 'appsettings.json'):
    shutil.copy2(agent / 'publish/win-x64' / name, files / name)
for name in ('install-service.ps1', 'uninstall-service.ps1'):
    shutil.copy2(agent / 'deploy' / name, files / name)
text = (helper / 'LabMonitorTest.ps1').read_text()
text = text.replace("$DevCertSubject = 'CN=LabMonitor Test CA'", "$DevCertSubject = 'CN=LabMonitor Physical PC Test'")
text = text.replace('Test-Server $ServerUrl', "Test-Server ($ServerUrl.TrimEnd('/') + '/healthz')")
(files / 'LabMonitorTest.ps1').write_text(text)
shutil.copy2(state / 'server.crt', files / 'labmonitor-dev.crt')
(destination / 'README-FIRST.txt').write_text(f'''LabMonitor physical-PC hotspot test

Connect this Windows PC to the same phone hotspot as Matthew's physical PC.
API: https://{config['address']}:5443/
Keep the host PC awake and connected. Its hotspot IP must stay the same.

1. Run 1-Collector-Test to test inventory collection.
2. Create an enrollment code in the PHYSICAL PC dashboard (Settings).
3. Run 2-Install-Service and enter that code. Administrator permission is required.
4. Wait two minutes, run 3-Check-Service, and verify successful contact and no queued items.
5. Confirm this computer is online in the physical-PC dashboard.

Codes from the VM dashboard do not work with this separate database.
4-Uninstall-Service removes the service AND its local data; use only to uninstall.
This pilot package installs a test certificate. It contains no private key or admin password.
''')
archive = destination.with_suffix('.zip')
with zipfile.ZipFile(archive, 'x', compression=zipfile.ZIP_DEFLATED) as bundle:
    for path in destination.rglob('*'):
        if path.is_file():
            bundle.write(path, path.relative_to(destination.parent))
with zipfile.ZipFile(archive) as bundle:
    assert bundle.testzip() is None
print(archive)
