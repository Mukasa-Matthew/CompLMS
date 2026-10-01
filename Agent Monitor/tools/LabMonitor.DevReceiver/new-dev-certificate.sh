#!/usr/bin/env bash
# Creates a self-signed TLS certificate so Windows lab PCs can reach a Linux-hosted dev
# receiver over HTTPS with NORMAL certificate validation (the agent never skips TLS checks).
#
# Usage: ./new-dev-certificate.sh <hostname-or-ip> [more names/IPs...]
#   e.g. ./new-dev-certificate.sh 192.168.1.50 devbox.local
#
# Output (in ./certs): labmonitor-dev.crt (public, copy to the lab PC) and
# labmonitor-dev.key (private, stays here). Development use only.
set -euo pipefail

if [[ $# -lt 1 ]]; then
  echo "Usage: $0 <hostname-or-ip> [more names/IPs...]" >&2
  exit 2
fi

ip_re='^[0-9]+\.[0-9]+\.[0-9]+\.[0-9]+$'
san="DNS:localhost,IP:127.0.0.1"
for name in "$@"; do
  if [[ $name =~ $ip_re ]]; then san+=",IP:$name"; else san+=",DNS:$name"; fi
done

out="$(cd "$(dirname "$0")" && pwd)/certs"
mkdir -p "$out"
umask 077
openssl req -x509 -newkey rsa:3072 -sha256 -days 90 -nodes \
  -keyout "$out/labmonitor-dev.key" -out "$out/labmonitor-dev.crt" \
  -subj "/CN=LabMonitor Dev Receiver" \
  -addext "subjectAltName=$san" \
  -addext "extendedKeyUsage=serverAuth" \
  -addext "basicConstraints=critical,CA:FALSE"
chmod 644 "$out/labmonitor-dev.crt"

cat <<EOF

Certificate created for: $san
Start the receiver on the LAN:
  dotnet run --project tools/LabMonitor.DevReceiver -- --urls https://0.0.0.0:5443 \\
    "--Kestrel:Certificates:Default:Path=$out/labmonitor-dev.crt" \\
    "--Kestrel:Certificates:Default:KeyPath=$out/labmonitor-dev.key"

On each Windows test PC (elevated PowerShell), trust ONLY this dev certificate:
  Import-Certificate -FilePath .\\labmonitor-dev.crt -CertStoreLocation Cert:\\LocalMachine\\Root
Remove it after testing:
  Get-ChildItem Cert:\\LocalMachine\\Root | Where-Object Subject -eq 'CN=LabMonitor Dev Receiver' | Remove-Item
EOF
