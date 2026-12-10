#!/usr/bin/env bash
set -euo pipefail
umask 077
if [[ $(id -u) -ne 0 ]]; then
  echo 'Run this script as root on the server.' >&2
  exit 1
fi
install -d -m 0755 /etc/labmonitor
install -d -m 0755 /etc/labmonitor/tls
if [[ -e /etc/labmonitor/server.env || -e /etc/labmonitor/database-password || -e /etc/labmonitor/bootstrap-password || -e /etc/labmonitor/tls/server.key ]]; then
  echo 'Existing LabMonitor secrets found; refusing to overwrite them.' >&2
  exit 1
fi
db_password=$(openssl rand -hex 32)
admin_password=$(openssl rand -hex 32)
printf '%s\n' "$db_password" > /etc/labmonitor/database-password
printf '%s\n' "$admin_password" > /etc/labmonitor/bootstrap-password
{
  printf '%s\n' 'ASPNETCORE_ENVIRONMENT=Production' 'ASPNETCORE_URLS=http://127.0.0.1:5080' 'LabMonitor__KeysDirectory=/var/lib/labmonitor/keys'
  printf 'ConnectionStrings__LabMonitor="Host=127.0.0.1;Port=5432;Database=labmonitor;Username=labmonitor;Password=%s"\n' "$db_password"
  printf 'LabMonitor__BootstrapAdminPassword=%s\n' "$admin_password"
} > /etc/labmonitor/server.env
openssl req -x509 -newkey rsa:3072 -noenc -days 365 -sha256 \
  -keyout /etc/labmonitor/tls/server.key -out /etc/labmonitor/tls/server.crt \
  -subj '/CN=LabMonitor' -addext 'subjectAltName=IP:196.43.140.132' >/dev/null 2>&1
chmod 0600 /etc/labmonitor/tls/server.key
chmod 0644 /etc/labmonitor/tls/server.crt
echo 'LabMonitor secrets generated in /etc/labmonitor.'
