#!/usr/bin/env bash
# Builds the Windows TEST package (folder + ZIP) from a fresh Release publish.
#
# Usage: deploy/windows-test/build-package.sh [output-directory]   (default: ~/Desktop)
#
# The package includes the dev receiver's public test certificate when it exists
# (tools/LabMonitor.DevReceiver/certs/labmonitor-dev.crt). Never the private key.
set -euo pipefail

# Physical paths: if the checkout is reached through a symlink, MSBuild would otherwise see the
# same project under two paths and build it twice in parallel. Build servers are disabled for the
# same reason: a reused MSBuild node may still hold project state from the symlinked path.
here="$(cd "$(dirname "$0")" && pwd -P)"
root="$(cd "$here/../.." && pwd -P)"
out="${1:-$HOME/Desktop}"
name="LabMonitor-Windows-Test"
pkg="$out/$name"
cert="$root/tools/LabMonitor.DevReceiver/certs/labmonitor-dev.crt"

dotnet publish "$root/src/LabMonitor.Agent/LabMonitor.Agent.csproj" -c Release -r win-x64 \
  --self-contained true -p:PublishSingleFile=true -p:EnableCompressionInSingleFile=true \
  -o "$root/publish/win-x64" --disable-build-servers --nologo -v quiet

rm -rf "$pkg" "$pkg.zip"
mkdir -p "$pkg/files"
cp "$here"/*.cmd "$here/README-FIRST.txt" "$pkg/"
cp "$root/publish/win-x64/LabMonitor.Agent.exe" "$root/publish/win-x64/appsettings.json" \
   "$here/LabMonitorTest.ps1" "$root/deploy/install-service.ps1" "$root/deploy/uninstall-service.ps1" \
   "$pkg/files/"
if [[ -f "$cert" ]]; then
  cp "$cert" "$pkg/files/"
else
  echo "warning: no test certificate at $cert; step 2 needs a server certificate the PC already trusts" >&2
fi

(cd "$out" && zip -r -q -X "$name.zip" "$name")
echo "Package: $pkg"
echo "ZIP:     $pkg.zip"
