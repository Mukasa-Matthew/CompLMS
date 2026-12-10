# LabMonitor deployment

Matthew reviews and merges the PR and approves server setup before transferring a bundle. The installer assumes a first installation, host PostgreSQL on its default local socket and port 5432, active UFW, and free ports 5080 and 6700.

## Prepare locally

From the repository root on Linux, run these commands in one shell.

```bash
export PATH="$HOME/.dotnet:$PATH"
bundle=$(mktemp -d)
cp -a deploy/production/. "$bundle/"
(cd web/dashboard && npm ci && npm run build)
(cd web/server && dotnet publish src/LabMonitor.Server -c Release -r linux-x64 --self-contained true -o "$bundle/publish")
scp -o IdentitiesOnly=yes -i ~/.ssh/id_ed25519 -r "$bundle" systems@196.43.140.132:
```

## Install and verify on the server

Record the existing port-80 site's HTTP status before setup. Enter the transferred directory and review `install.sh` and `generate-secrets.sh`. Run `sudo bash install.sh` yourself. The installer saves the firewall configuration, provisions the database, installs the service and HTTPS site, checks both health endpoints, opens TCP 6700 and runs a backup. If it exits early, inspect the last successful step before retrying.

Check `systemctl is-active labmonitor caddy labmonitor-backup.timer`, `sudo journalctl -u labmonitor -u caddy --since '10 minutes ago'`, `ss -lntp`, and `sudo -u postgres psql -d labmonitor -c 'TABLE "__EFMigrationsHistory"'`. Verify the existing port-80 site still returns HTTP 200. On the pilot workstation, trust only the public server.crt after comparing its SHA-256 fingerprint with the server copy. Open https://196.43.140.132:6700/healthz and the dashboard. Sign in as admin using the bootstrap password from the root-only file in a private terminal and change it in Settings. Keep secrets out of pasted output. Renew and redistribute the public certificate before its one-year expiry.

## Backup, update and rollback on the server

The backup timer runs at 02:30 server time and keeps daily LabMonitor dumps for 30 days. Check the newest dump with `sudo pg_restore --list /var/backups/labmonitor/<filename>.dump`. Keep a protected off-host copy.

For an update, stage a fresh local publish using the build steps above. Stop labmonitor and run the backup service. Copy /etc/labmonitor, /var/lib/labmonitor and /opt/labmonitor to a dated root-only backup directory. Replace the application directory with the new publish owned by root and readable by labmonitor. Start labmonitor and repeat verification. To roll back an update, stop labmonitor, restore the previous application and matching configuration, and restore the pre-update database dump if migrations are incompatible.

To withdraw the first installation, run `sudo systemctl disable --now labmonitor-backup.timer labmonitor.service caddy.service` and remove the installed LabMonitor Caddy site and credential drop-in. Remove the exact LabMonitor rule with `sudo ufw delete allow 6700/tcp` only if the pre-install firewall record shows it was added by this installation. Retain secrets and dumps in root-only storage. If permanent removal is approved, take and verify a last dump before using `sudo -u postgres dropdb labmonitor` then `sudo -u postgres dropuser labmonitor`. Verify the existing site's HTTP 200 again.
