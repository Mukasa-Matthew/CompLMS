# Security model

Existing protections include per-device bearer credentials, hashed server-side storage, DPAPI protection on Windows, blocked-device checks, approved re-enrollment, ordinary TLS certificate validation, authenticated dashboard cookies, an anti-CSRF request header and existing audit records. Separate management role grants are deny-by-default and checked on every request. A local-only command provisions the first management administrator; authenticated management administrators may grant or revoke known roles. These controls do not by themselves authorize privileged remote execution.

On an initialized, explicitly authorized installation, a trusted server operator can run `dotnet LabMonitor.Server.dll --bootstrap-management-admin <existing-username>` with the server's normal configuration. The command does not migrate the database or start the web listener; it grants only when no management administrator exists and records an audit event. Protect shell and database access: this is a privileged recovery operation. It does not enable task execution. Management administrators can subsequently grant and revoke known roles through the management API. Role changes are serialized, recorded and cannot remove the last management administrator.

The privileged agent is a high-value target. A compromised server session, task signing key or local administrator can cause major harm if task execution is enabled without independent defenses. Task verification is wired to the management processor alongside device binding, a persistent journal, allowlisted handlers and server lease acknowledgement. Management remains explicitly blocked because the independent recovery protocol and agent receipt enforcement are not complete.

Before enabling management: enforce server-side least-privilege permissions; restrict tasks to specific handlers and validated parameters; authenticate devices and authorize the specific operator, action and target; sign the exact versioned, device-bound payload using a managed asymmetric key; protect and rotate signing keys independently of ordinary session credentials; enforce expiry and clock policy; persist task IDs and execution state locally before execution; use atomic leases and reconciliation to prevent replay and duplicate execution; record immutable, sanitized audit events; and apply explicit approval and confirmation to high-impact actions. Reject unknown versions, task types and parameters. No unrestricted shell.

The signer writes a fixed-order JSON envelope with UTC timestamps and signs its exact bytes. The verifier checks the transmitted raw bytes, not a reserialized JSON object; this avoids serializer-dependent signature reconstruction. Its strict parser rejects duplicate and unknown properties. The isolated public-key set accepts explicitly provisioned P-256 keys identified by the SHA-256 fingerprint of DER SubjectPublicKeyInfo and supports overlapping keys for rotation. Server key storage, rotation and revocation are now implemented:
- An operator creates a Pending key locally with `--create-management-signing-key`. The PKCS#8 file has mode 0600 in a private 0700 directory outside the web root, symlinks are refused, and the fingerprint is checked when the key is loaded.
- A management administrator activates the key in the dashboard, which retires the previous one.
- Revoking a key moves any task leased under it to review.

Trust bootstrap on agents remains manual: the public key is copied into each agent's protected `Management:TrustedSigningKeys` configuration. The existing signed trust-bundle path supports key rotation and revocation, but its integration with the new recovery anchor and receipts is not complete. The create-only journal is fail-closed for existing records but power-loss durability of directory metadata, Windows ACL inheritance and backup/restore behavior need real Windows validation. Restoring an old journal backup could permit replay; management must remain disabled until a safe recovery procedure exists.

After restoring a server database or agent journal, an authorized management administrator must begin recovery before any future reactivation. The current recovery-start endpoint rotates a stored management generation, cancels queued tasks and marks leased/running tasks for review, all with an audit event. Generation binding, reactivation and agent reconciliation are now implemented. Activation starts a new generation; tasks from older generations can never be leased; agents report interrupted journal entries as `Interrupted` and never re-run them. Device credential rotation on recovery is not automated. A generation stored only in the restored database cannot detect simultaneous rollback of all trusted persistent state; operators must treat every restoration as requiring recovery, even when the restored state appears normal. Future creation and leasing operations must serialize with recovery and check its state before execution is enabled.

Package management additionally requires quarantine, bounded uploads, hashes, explicit approval, malware scanning integration and controlled artifact access. Credentials and license secrets must not enter task logs or audit details. Define operational recovery for key compromise, database restore and agent clock skew before release. Several items remain open:
- Local journal durability on Windows.
- Automated trust distribution to agents.
- An external recovery anchor against whole-state rollback.

Dispatch requires all of the following:
- the server setting `LabMonitor:ManagementDispatchEnabled`;
- an active key whose private key is usable;
- an active generation;
- on each agent, `Management:Enabled`, trusted keys and an allowlist (all off by default).

Installer analysis never executes the file. It runs 7-Zip inside Bubblewrap with no network, a read-only file system, CPU, memory and file-size limits, a timeout and bounded output, and fails closed when the sandbox is unavailable.
