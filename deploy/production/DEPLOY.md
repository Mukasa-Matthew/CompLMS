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

**Management recovery gate:** The current release work does not yet have a verified independent monotonic recovery anchor. Device-reported counters do not establish whether a server database has been restored, and the existing recovery endpoint cannot independently establish the latest historical epoch. Keep management dispatch disabled, including after a database or full-server restore, until the recovery-receipt design in `docs/recovery-receipts-design.md` is implemented and validated. Routine monitoring backups and restores do not satisfy this gate. The procedures below do not authorize enabling management.

The backup timer runs at 02:30 server time and keeps daily LabMonitor dumps for 30 days. Check the newest dump with `sudo pg_restore --list /var/backups/labmonitor/<filename>.dump`. Keep a protected off-host copy.

### Update

1. Merge the reviewed PR to `main`, then build and copy a fresh bundle with the "Prepare locally" commands above. The bundle contains `update.sh` and `rollback.sh`.
2. On the server, enter the transferred directory and review `update.sh`. Run `sudo bash update.sh` yourself.
3. The script stops only `labmonitor`, runs the database backup, and copies `/opt/labmonitor`, `/etc/labmonitor` and `/var/lib/labmonitor` into a dated root-only directory `/var/backups/labmonitor-update.<UTC time>`. It then installs the new publish, starts the service (database migrations run at start), checks both health endpoints, lists the applied migrations and compares the port-80 site's HTTP status with the one recorded before the update. Caddy, ufw and the other site are not touched.
4. It allows up to 15 minutes for migrations at start-up and ends by printing the rollback command. If a step fails it stops and says what to run next: start the service again (failure before any file changed) or the rollback command.
5. Verify as after installation: `systemctl is-active labmonitor`, `sudo journalctl -u labmonitor --since '10 minutes ago'`, every enrolled computer back online in the dashboard within two minutes.

### Rollback

`sudo bash rollback.sh /var/backups/labmonitor-update.<UTC time>` restores the previous application and `/etc/labmonitor`, starts the service and checks health. The database is kept by default; compatibility between the previous application and the newer schema must be verified for the specific release. Add `--restore-database` only when a database restore is explicitly authorized: data received after the update will be lost. The database restore runs in one transaction, so a failed restore leaves the database unchanged. Every failure message says whether LabMonitor is stopped and what to run next.

To withdraw the first installation, run `sudo systemctl disable --now labmonitor-backup.timer labmonitor.service caddy.service` and remove the installed LabMonitor Caddy site and credential drop-in. Remove the exact LabMonitor rule with `sudo ufw delete allow 6700/tcp` only if the pre-install firewall record shows it was added by this installation. Retain secrets and dumps in root-only storage. If permanent removal is approved, take and verify a last dump before using `sudo -u postgres dropdb labmonitor` then `sudo -u postgres dropuser labmonitor`. Verify the existing site's HTTP 200 again.
