#!/usr/bin/env bash
# Return LabMonitor to the state saved by update.sh.
# Usage: sudo bash rollback.sh /var/backups/labmonitor-update.<timestamp> [--restore-database]
# Without --restore-database the database is kept. Compatibility of an older application with
# a newer schema must be verified for the specific release; restoring the database loses newer data.
set -euo pipefail
umask 077

fail() { echo "ERROR: $*" >&2; exit 1; }

[[ $(id -u) == 0 ]] || fail 'Run as root: sudo bash rollback.sh <backup-dir> [--restore-database]'
backup=${1:-}
restore_database=false
case ${2:-} in
  '') ;;
  --restore-database) restore_database=true ;;
  *) fail "Unknown option: $2" ;;
esac
[[ -n $backup && -d $backup/opt/labmonitor && -d $backup/etc/labmonitor ]] \
  || fail 'Give the backup directory printed by update.sh, e.g. /var/backups/labmonitor-update.20261211T120000Z'

dump=''
if $restore_database; then
  dump=$(cat "$backup/database-dump.txt")
  [[ -s $dump ]] || fail "Database dump not found: $dump"
  pg_restore --list "$dump" > /dev/null || fail "Database dump is not readable: $dump"
fi

phase='before-stop'
on_exit() {
  local status=$?
  [[ $status -eq 0 ]] && return
  case $phase in
    stopped) echo "Rollback FAILED before any file was changed. LabMonitor is stopped. Start it with: sudo systemctl start labmonitor" >&2 ;;
    files) echo "Rollback FAILED while restoring files from $backup. LabMonitor is stopped. Re-run this command." >&2 ;;
    database) echo "Rollback FAILED restoring the database. It ran in one transaction, so the database is unchanged; application and configuration are already restored. LabMonitor is stopped. Check the error above, then start it with: sudo systemctl start labmonitor" >&2 ;;
    started) echo "Rollback restored everything but the health check failed. Check: sudo journalctl -u labmonitor --since '10 minutes ago'" >&2 ;;
    *) ;;
  esac
}
trap on_exit EXIT

systemctl stop labmonitor.service
phase='stopped'

phase='files'
rm -rf /opt/labmonitor
cp -a "$backup/opt/labmonitor" /opt/labmonitor
rm -rf /etc/labmonitor
cp -a "$backup/etc/labmonitor" /etc/labmonitor

if $restore_database; then
  phase='database'
  echo "Restoring database from $dump"
  # The dump is readable only by root, so it is passed to pg_restore on standard input.
  runuser -u postgres -- pg_restore --clean --if-exists --single-transaction --exit-on-error --dbname=labmonitor < "$dump"
fi

systemctl start labmonitor.service
phase='started'
curl --retry 450 --retry-max-time 900 --retry-connrefused --retry-delay 2 --fail --silent --show-error http://127.0.0.1:5080/healthz
echo
curl --fail --silent --show-error --cacert /etc/labmonitor/tls/server.crt \
  --connect-to 196.43.140.132:6700:127.0.0.1:6700 https://196.43.140.132:6700/healthz
echo
echo "Rollback complete from $backup. Health checks passed."
