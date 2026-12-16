# Installer security checks

Every uploaded installer stays in quarantine. LabMonitor checks it on the server without running it and without sending it anywhere:

| Check | How | Runs where |
|---|---|---|
| File integrity | SHA-256 recomputed from the stored file and compared with the upload hash | LabMonitor server |
| Digital signature (EXE) | Authenticode verified in managed .NET code: image hash, CMS signature, timestamp, certificate chain for code signing | LabMonitor server |
| Digital signature (MSI, MSIX) | Reported as `Unsupported` on this server; must be verified on Windows | Windows test computer |
| Malware | Streamed to a **local** ClamAV daemon (`clamd`) through a Unix socket or a loopback TCP port | LabMonitor server |

Any check that can't run produces an explicit non-passing state; nothing defaults to passing. Only `Valid` (signature) and `Clean` (malware, with fresh definitions) can satisfy an approval gate.

## Result states

**Signature:**
- `Valid`: the chain is trusted for code signing.
- `Untrusted`: the signature is cryptographically valid, but the root is not trusted on this server.
- `Unsigned`.
- `Invalid`: the file was changed, or the signature is broken.
- `Expired`.
- `Revoked`: only reported when online revocation checking is on.
- `WeakDigest`: SHA-1 only.
- `Unsupported`: MSI and MSIX.
- `VerificationUnavailable`.

**Malware:**
- `Clean`.
- `Infected`: the artifact becomes **Rejected**. This is permanent, and the file stays quarantined.
- `ScannerUnavailable`.
- `ScannerOutdated`: the definitions are older than `ClamAvMaxSignatureAge`, which defaults to 3 days. The file is not scanned.
- `TooLarge`.
- `ScanFailed`.
- `Pending`.

The results, with their evidence, are stored with the artifact:
- signature: publisher, issuer, validity, timestamp, authority, digest and thumbprint;
- malware: engine, definitions version and date, and any matched signature.

Operators can re-run all checks with **Check again**, for example after updating the definitions. A rejected artifact cannot be rechecked.

## Configuration (`LabMonitor` section)

| Setting | Default | Meaning |
|---|---|---|
| `ClamAvSocket` | unset | Absolute path to clamd's Unix socket (preferred) |
| `ClamAvTcp` | unset | `127.0.0.1:3310` or `[::1]:3310`. Non-loopback addresses are refused. |
| `ClamAvMaxSignatureAge` | `3.00:00:00` | Older definitions put the scanner in the `Outdated` state |
| `ClamAvScanTimeout` | `00:05:00` | Maximum time for one scan |
| `CodeSigningRootsDirectory` | unset | Directory of operator-verified self-signed root CA files (`.pem`/`.crt`/`.cer`). When set, **only** these roots are trusted. If it is set but unusable, verification reports `VerificationUnavailable`; it never falls back silently. |
| `CodeSigningOnlineRevocation` | `false` | Check CRL/OCSP online. This sends certificate serials to the CAs. |

`GET /api/ui/catalog/security` reports the scanner state and the code-signing state. The dashboard shows them on the installer catalog page.

### Trust roots

Ubuntu's CA bundle does not include Microsoft's code-signing roots. Git for Windows, for example, is signed through *Microsoft ID Verified CS AOC CA 04*, so on this server it is reported as `Untrusted (UntrustedRoot)` even though its signature and timestamp verify.

To trust such publishers:
1. Export the root certificate (for example *Microsoft Identity Verification Root Certificate Authority 2020*) from a trusted Windows computer.
2. Compare its thumbprint against Microsoft's published value.
3. Place it in `CodeSigningRootsDirectory`.

## Installing the required system packages

**These are system-wide changes, and none of them have been made.** They need the administrator's approval on each machine: the development workstation and, separately, the production VPS.

Ubuntu 26.04 offers these package versions: `clamav-daemon` 1.5.4 and `osslsigncode` 2.13.

```bash
# 1. ClamAV daemon + definition updater
sudo apt-get install clamav-daemon clamav-freshclam

# 2. Allow LabMonitor installers (Git for Windows is about 72 MB; the default stream limit is 25 MB)
sudo sed -i 's/^StreamMaxLength .*/StreamMaxLength 300M/' /etc/clamav/clamd.conf
grep -q '^StreamMaxLength' /etc/clamav/clamd.conf || echo 'StreamMaxLength 300M' | sudo tee -a /etc/clamav/clamd.conf

# 2b. Let LabMonitor read the definition date (Ubuntu disables this by default; without it the
#     scanner stays "unavailable" and nothing can be approved)
sudo sed -i 's/^EnableVersionCommand .*/EnableVersionCommand true/' /etc/clamav/clamd.conf

# 3. Let the LabMonitor service account use the socket (/run/clamav/clamd.ctl)
sudo usermod -aG clamav <labmonitor-service-user>

# 4. First definition download, then start the daemon
sudo systemctl stop clamav-freshclam && sudo freshclam && sudo systemctl start clamav-freshclam
sudo systemctl enable --now clamav-daemon
sudo systemctl restart clamav-daemon   # picks up the settings above if it was already running

# 5. Configure LabMonitor
#    LabMonitor__ClamAvSocket=/run/clamav/clamd.ctl
```

**Resources.** `clamd` keeps its definitions in memory, about 1–1.5 GB RAM. Check `free -h` on the VPS before enabling it there.

**Verify it works:**
- The catalog page shows **Malware scanner: Ready**.
- Uploading the EICAR test string as `eicar.exe` produces `Rejected` / `Infected`.

The EICAR file is harmless by design. Use it only on a development server.

### osslsigncode (optional)

LabMonitor verifies EXE signatures without external tools. `osslsigncode` (`sudo apt-get install osslsigncode`) could add MSI verification (`osslsigncode verify -in package.msi`) on the server. It is **not integrated yet**: MSI and MSIX stay `Unsupported` here, and their signatures must be checked on the Windows test computer (see `windows-test-guide.md`).

## Limitations

- **Revocation.** It is not checked by default, so a revoked certificate shows as `Valid` or `Untrusted`, not as `Revoked`.
- **Authenticode coverage.** Only the primary signature is verified. Nested (dual) signatures are reported in the detail text but not validated separately.
- **ClamAV limits.** It detects known malware only. A `Clean` result is necessary but not sufficient for approval: approval also needs a valid signature and a tested installation.
