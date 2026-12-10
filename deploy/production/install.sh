#!/usr/bin/env bash
# First installation, from a reviewed release bundle on the server.
set -euo pipefail
umask 077
cd "$(dirname "$0")"
[[ $(id -u) == 0 && -x ./publish/LabMonitor.Server && -s ./publish/wwwroot/index.html ]]
for path in /opt/labmonitor /etc/labmonitor /etc/caddy /etc/systemd/system/labmonitor.service; do
  [[ ! -e "$path" ]] || { echo "Already exists: $path. Inspect before continuing."; exit 1; }
done
for port in 5080 6700; do
  [[ -z $(ss -Hntl "sport = :$port") ]] || { echo "Port $port is in use"; exit 1; }
done
backup=$(mktemp -d /var/backups/labmonitor-install.XXXXXXXX)
cp -a /etc/ufw "$backup/"
ufw status numbered > "$backup/firewall.txt"
db_exists=$(runuser -u postgres -- psql -XAtqc "SELECT 1 FROM pg_database WHERE datname='labmonitor'")
if [[ $db_exists == 1 ]]; then
  runuser -u postgres -- pg_dump -Fc labmonitor > "$backup/existing.dump"
  echo "Existing LabMonitor database backed up in $backup. Use the update procedure."
  exit 1
fi
role_exists=$(runuser -u postgres -- psql -XAtqc "SELECT 1 FROM pg_roles WHERE rolname='labmonitor'")
[[ -z $role_exists ]] || { echo 'Existing LabMonitor role requires inspection'; exit 1; }
# Prevent the distribution's default site starting during package installation.
systemctl mask caddy.service
apt-get install -y caddy
cp -a /etc/caddy/Caddyfile "$backup/Caddyfile.package"
bash ./generate-secrets.sh
runuser -u postgres -- createuser labmonitor
# psql password prompt encrypts the password before sending it to PostgreSQL.
{ cat /etc/labmonitor/database-password; cat /etc/labmonitor/database-password; } |
  setsid --wait runuser -u postgres -- psql -X -v ON_ERROR_STOP=1 -c '\password labmonitor'
runuser -u postgres -- createdb --owner=labmonitor labmonitor
useradd --system --user-group --home-dir /var/lib/labmonitor --shell /usr/sbin/nologin labmonitor
install -d -o labmonitor -g labmonitor -m 0700 /var/lib/labmonitor /var/lib/labmonitor/keys
cp -a ./publish /opt/labmonitor
chown -R root:root /opt/labmonitor
chmod -R a+rX,go-w /opt/labmonitor
install -m 0644 Caddyfile /etc/caddy/Caddyfile
install -Dm 0644 caddy-credentials.conf /etc/systemd/system/caddy.service.d/labmonitor.conf
install -m 0644 labmonitor.service labmonitor-backup.{service,timer} /etc/systemd/system/
install -m 0755 backup.sh /usr/local/sbin/labmonitor-backup
systemctl unmask caddy.service
systemctl daemon-reload
systemctl enable --now labmonitor.service caddy.service labmonitor-backup.timer
curl --retry 15 --retry-connrefused --retry-delay 2 --fail --silent --show-error http://127.0.0.1:5080/healthz
curl --fail --silent --show-error --cacert /etc/labmonitor/tls/server.crt --connect-to 196.43.140.132:6700:127.0.0.1:6700 https://196.43.140.132:6700/healthz
ufw allow 6700/tcp
systemctl start labmonitor-backup.service
echo "Installation checks passed. Pre-install backup: $backup"
