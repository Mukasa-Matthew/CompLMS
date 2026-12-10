#!/usr/bin/env bash
set -euo pipefail
umask 077
backup_dir=/var/backups/labmonitor
install -d -m 0700 "$backup_dir"
backup_file="$backup_dir/labmonitor-$(date -u +%Y%m%dT%H%M%SZ).dump"
partial=$(mktemp "$backup_dir/.in-progress.XXXXXXXX")
trap 'rm -f -- "$partial"' EXIT
runuser -u postgres -- pg_dump --format=custom --dbname=labmonitor > "$partial"
pg_restore --list "$partial" >/dev/null
mv -- "$partial" "$backup_file"
find "$backup_dir" -maxdepth 1 -type f -name 'labmonitor-*.dump' -mtime +30 -delete
