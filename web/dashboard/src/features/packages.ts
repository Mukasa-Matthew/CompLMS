import type { Tone } from '../ui/Badge';

export type InstallProfile = {
  installArguments: string[];
  successExitCodes: number[];
  rebootExitCodes: number[];
  timeoutMinutes: number;
  minFreeDiskMb: number;
  detectionDisplayName: string | null;
  detectionVersion: string | null;
  detectionVersionMatch: 'Exact' | 'AtLeast' | string;
  uninstallArguments: string[] | null;
  requiresLicense: boolean;
  licenseNote: string | null;
};

export type VersionArtifact = {
  id: string; fileName: string; sha256: string; size: number; state: string; analysisState: string;
  signatureStatus: string; malwareStatus: string; architecture: string | null; installerTechnology: string | null;
};

export type PackageVersion = {
  id: string; version: string; state: VersionState; createdAt: string; createdBy: string;
  artifact: VersionArtifact | null; profile: InstallProfile; executionHash: string | null;
  securityReviewedAt: string | null; securityReviewedBy: string | null; reviewedSignatureStatus: string | null; reviewedMalwareStatus: string | null; signatureExceptionReason: string | null;
  testedAt: string | null; testedBy: string | null; testEvidence: string | null; testDeviceId: string | null; lastTestResult: string | null;
  approvedAt: string | null; approvedBy: string | null; approvedSha256: string | null;
  revokedAt: string | null; revokedBy: string | null; revokedReason: string | null;
  deploymentBlocker: string | null;
};

export type HistoryEntry = { at: string; actor: string; action: string; target: string | null; detail: string | null };

export type PackageDetail = {
  id: string; name: string; publisher: string | null; description: string | null; createdAt: string; createdBy: string; archivedAt: string | null; licenseSeats?: number | null;
  versions: PackageVersion[]; history: HistoryEntry[];
};

export type PackageSummary = {
  id: string; name: string; publisher: string | null; description: string | null; createdAt: string; createdBy: string; archivedAt: string | null;
  versions: { id: string; version: string; state: VersionState }[];
};

export type VersionState = 'Draft' | 'SecurityReviewed' | 'ReadyForTesting' | 'Tested' | 'Approved' | 'Revoked' | 'Archived';

/** The approval path, in order. Revoked and Archived leave it. */
export const lifecycle: VersionState[] = ['Draft', 'SecurityReviewed', 'ReadyForTesting', 'Tested', 'Approved'];

export const versionStateLabel: Record<string, [string, Tone]> = {
  Draft: ['Draft', 'neutral'],
  SecurityReviewed: ['Security reviewed', 'info'],
  ReadyForTesting: ['Ready for testing', 'info'],
  Tested: ['Tested', 'info'],
  Approved: ['Approved', 'success'],
  Revoked: ['Revoked', 'danger'],
  Archived: ['Archived', 'neutral'],
};

export const historyLabel: Record<string, string> = {
  'package.created': 'Package created',
  'package.updated': 'Package details changed',
  'package.licences_changed': 'Licences owned changed',
  'package.archived': 'Package archived',
  'package.version.created': 'Version added',
  'package.version.profile_updated': 'Installation settings changed',
  'package.version.security_reviewed': 'Security review recorded',
  'package.version.ready_for_testing': 'Marked ready for testing',
  'package.version.test_passed': 'Test passed',
  'package.version.test_failed': 'Test failed',
  'package.version.approved': 'Approved for deployment',
  'package.version.invalidated': 'Approval withdrawn',
  'package.version.revoked': 'Approval revoked',
  'package.version.archived': 'Version archived',
};

export const emptyProfile: InstallProfile = {
  installArguments: [], successExitCodes: [0], rebootExitCodes: [], timeoutMinutes: 30, minFreeDiskMb: 1024,
  detectionDisplayName: null, detectionVersion: null, detectionVersionMatch: 'Exact', uninstallArguments: null, requiresLicense: false, licenseNote: null,
};

/** Splits a command-line style string into arguments, honouring double quotes. No shell is involved. */
export function splitArguments(text: string): string[] {
  const out: string[] = [];
  let current = '';
  let quoted = false;
  let started = false;
  for (const ch of text) {
    if (ch === '"') { quoted = !quoted; started = true; continue; }
    if (!quoted && /\s/.test(ch)) { if (started) out.push(current); current = ''; started = false; continue; }
    current += ch;
    started = true;
  }
  if (started) out.push(current);
  return out;
}

export const joinArguments = (args: string[] | null) => (args ?? []).map((a) => (/\s/.test(a) ? `"${a}"` : a)).join(' ');

export function parseCodes(text: string): number[] | null {
  const parts = text.split(/[\s,]+/).filter(Boolean);
  const codes = parts.map(Number);
  return codes.every((c) => Number.isInteger(c)) ? codes : null;
}
