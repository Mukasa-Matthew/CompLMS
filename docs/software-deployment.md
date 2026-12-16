# Software deployment design

Software deployment is planned, not operational. The catalog streams an uploaded EXE, MSI or MSIX file to a configured private Linux directory outside the web root and calculates its SHA-256. It refuses content that is already stored (409, with a pointer to the existing record) and keeps every file quarantined.

A queued worker then rechecks the hash, reads the PE architecture and inspects the file in a sandbox without running it (see `security-model.md`). The worker records:
- **Extracted values with their sources.** For EXE files: PE version resources. For MSI files: the Property table and Summary Information. For MSIX files: AppxManifest.
- **The installer type, with evidence.** Inno Setup, NSIS, WiX Burn, MSI or MSIX.
- **The application icon.**
- **Suggestions.** Documented silent switches and detection rules, clearly labelled as suggestions. An unidentified technology gets no switches.

The package details page separates verified facts, extracted values and suggestions. Extracted values are self-reported by the file and are not proof of authenticity or safety. Malware scanning, signature verification, approval, download and execution are not implemented. The sandbox needs `bwrap` and `7z` on the server host; without them, analysis reports `SandboxUnavailable`. A management administrator or software manager must be explicitly granted upload permission. `LabMonitor:CatalogDirectory` is unset by default; `CatalogMaxFileBytes` and `CatalogQuotaBytes` control limits. Do not expose a quarantine directory through a web server.

An authorized reviewer will eventually need to inspect and approve a specific immutable version and supported installation and detection rules before deployment. Unknown installer switches must never be guessed.

The agent will eventually perform readiness checks, download only approved artifacts over authenticated HTTPS, verify the expected checksum, execute an explicitly supported installer handler under bounded policy, and independently verify the result before reporting success. Offline targets, retries and reboot requirements need explicit states. Bulk rollout requires a pilot, concurrency limits and failure thresholds. Do not claim arbitrary rollback or automatic downgrade.

No package approval, installer execution or deployment interface is implemented by the current foundation. Test only against dedicated Windows VMs or explicitly designated non-production devices.
