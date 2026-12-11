#!/usr/bin/env bash
# Update an installed LabMonitor server from a reviewed release bundle on the server.
# Run as root from the transferred bundle directory: sudo bash update.sh
# Touches only labmonitor.service, /opt/labmonitor and the labmonitor database.
# Caddy, the firewall and other sites on this host are left alone.
set -euo pipefail
umask 077
cd "$(dirname "$0")"

fail() { echo "ERROR: $*" >&2; exit 1; }

[[ $(id -u) == 0 ]] || fail 'Run as root: sudo bash update.sh'
[[ -x ./publish/LabMonitor.Server ]] || fail 'publish/LabMonitor.Server is missing or not executable.'
[[ -s ./publish/wwwroot/index.html ]] || fail 'publish/wwwroot/index.html is missing.'
[[ -d /opt/labmonitor ]] || fail '/opt/labmonitor does not exist. Use install.sh for a first installation.'

backup="/var/backups/labmonitor-update.$(date -u +%Y%m%dT%H%M%SZ)"
install -d -m 0700 "$backup"
echo "Backup directory: $backup"

# Other sites on this host must answer the same before and after the update.
port80_status() { curl -s -o /dev/null -w '%{http_code}' --max-time 10 http://127.0.0.1/ || true; }
port80_status > "$backup/port80-before.txt"

# On failure, say what state the server is in and what to run next.
phase='before-stop'
on_exit() {
  local status=$?
  [[ $status -eq 0 ]] && return
  case $phase in
    stopped) echo "Update FAILED before any file was changed. LabMonitor is stopped. Start it again with: sudo systemctl start labmonitor" >&2 ;;
    replacing) echo "Update FAILED. LabMonitor may be stopped. Roll back with: sudo bash rollback.sh $backup" >&2 ;;
    *) ;;
  esac
}
trap on_exit EXIT

systemctl stop labmonitor.service
phase='stopped'
/usr/local/sbin/labmonitor-backup
dump=$(find /var/backups/labmonitor -maxdepth 1 -type f -name 'labmonitor-*.dump' -printf '%T@ %p\n' | sort -n | tail -n 1 | cut -d' ' -f2-)
[[ -n $dump ]] || fail 'No database dump was found after the backup.'
echo "$dump" > "$backup/database-dump.txt"
echo "Database dump: $dump"

# Each copy keeps its own sub-directory: all three source directories are named "labmonitor".
install -d -m 0700 "$backup/opt" "$backup/etc" "$backup/var-lib"
cp -a /opt/labmonitor "$backup/opt/"
cp -a /etc/labmonitor "$backup/etc/"
cp -a /var/lib/labmonitor "$backup/var-lib/"

phase='replacing'
rm -rf /opt/labmonitor.new
cp -a ./publish /opt/labmonitor.new
chown -R root:root /opt/labmonitor.new
chmod -R a+rX,go-w /opt/labmonitor.new
rm -rf /opt/labmonitor
mv /opt/labmonitor.new /opt/labmonitor

# Database migrations run when the service starts, before it answers; allow them up to 15 minutes.
systemctl start labmonitor.service
curl --retry 450 --retry-max-time 900 --retry-connrefused --retry-delay 2 --fail --silent --show-error http://127.0.0.1:5080/healthz
echo
curl --fail --silent --show-error --cacert /etc/labmonitor/tls/server.crt \
  --connect-to 196.43.140.132:6700:127.0.0.1:6700 https://196.43.140.132:6700/healthz
echo
phase='done'

echo 'Applied database migrations:'
runuser -u postgres -- psql -XAtq -d labmonitor -c 'SELECT "MigrationId" FROM "__EFMigrationsHistory" ORDER BY 1' \
  || echo '(could not list migrations; check them by hand)'

before=$(cat "$backup/port80-before.txt")
after=$(port80_status)
if [[ $before != "$after" ]]; then
  echo "WARNING: the port-80 site answered HTTP $before before the update and HTTP $after now. Check it." >&2
else
  echo "Port-80 site unchanged (HTTP $after)."
fi

echo 'Update complete. Health checks passed.'
echo "Roll back with: sudo bash rollback.sh $backup"
