import type { Tone } from '../ui/Badge';

/** A value read from the installer file itself, with where it was read from. Self-reported, unverified. */
export type ExtractedValue = { value: string; source: string };
export type Suggestion = { kind: 'SilentInstall' | 'SilentUninstall' | 'Detection' | string; value: string; basis: string };

export type ArtifactSummary = {
  id: string;
  fileName: string;
  containerType: string;
  size: number;
  sha256: string;
  state: string;
  uploadedAt: string;
  uploadedBy: string;
  analysisState: string;
  architecture: string | null;
  architectureSource: string | null;
  signatureStatus: string;
  malwareStatus: string;
  metadataStatus: string;
  installerTechnology: string | null;
  hasIcon: boolean;
  extracted: Record<string, ExtractedValue> | null;
};

export type SignatureReport = {
  status: string; detail: string; publisher: string | null; subject: string | null; issuer: string | null; thumbprint: string | null;
  certificateNotBefore: string | null; certificateNotAfter: string | null; timestampedAt: string | null; timestampAuthority: string | null; digestAlgorithm: string | null;
};
export type MalwareReport = { status: string; detail: string; signature: string | null; engine: string | null; databaseVersion: string | null; databaseDate: string | null };
export type SecurityHealth = {
  scanner: { status: 'NotConfigured' | 'Unavailable' | 'Outdated' | 'Ready' | string; detail: string; engine: string | null; databaseVersion: string | null; databaseDate: string | null };
  codeSigning: { status: string; detail: string; customRoots: number; onlineRevocation: boolean };
};

export type ArtifactDetails = ArtifactSummary & {
  signature: SignatureReport | null;
  signatureCheckedAt: string | null;
  malware: MalwareReport | null;
  malwareScannedAt: string | null;
  analyzedAt: string | null;
  installerTechnologyEvidence: string | null;
  iconSource: string | null;
  suggestions: Suggestion[] | null;
  verified: { sha256: string; installation: string };
};

export type ArtifactPage = { total: number; items: ArtifactSummary[] };

export const field = (a: Pick<ArtifactSummary, 'extracted'>, name: string): string | undefined => a.extracted?.[name]?.value;
export const displayName = (a: ArtifactSummary) => field(a, 'ProductName') ?? a.fileName;
export const iconUrl = (id: string) => `/api/ui/catalog/artifacts/${encodeURIComponent(id)}/icon`;

export const analysisLabel: Record<string, [string, Tone]> = {
  Queued: ['Waiting for analysis', 'neutral'],
  Analyzing: ['Analyzing', 'info'],
  NeedsReview: ['Analyzed; needs review', 'warning'],
  AnalysisFailed: ['Analysis failed', 'danger'],
};

export const metadataLabel: Record<string, string> = {
  Pending: 'Not analyzed yet',
  ExtractedUnverified: 'Extracted from the file (unverified)',
  NotFound: 'No embedded metadata found',
  SandboxUnavailable: 'Metadata reader unavailable on this server',
  Failed: 'Metadata could not be read',
};

const malwareLabels: Record<string, [string, Tone]> = {
  Clean: ['No threats found', 'success'],
  Infected: ['Threat detected', 'danger'],
  ScannerUnavailable: ['Malware scan unavailable', 'neutral'],
  Pending: ['Not scanned yet', 'neutral'],
  ScannerOutdated: ['Scanner definitions out of date', 'warning'],
  TooLarge: ['Too large for the scanner', 'warning'],
  ScanFailed: ['Scan failed', 'warning'],
};
export const malwareLabel = (status: string): [string, Tone] => malwareLabels[status] ?? [status, 'warning'];

const signatureLabels: Record<string, [string, Tone]> = {
  Valid: ['Valid signature', 'success'],
  Unsigned: ['Not signed', 'warning'],
  Invalid: ['Invalid signature', 'danger'],
  Untrusted: ['Signed, publisher not trusted here', 'warning'],
  Expired: ['Signature certificate expired', 'warning'],
  Revoked: ['Signing certificate revoked', 'danger'],
  WeakDigest: ['Weak signature (SHA-1)', 'warning'],
  Unsupported: ['Signature not verifiable here', 'neutral'],
  VerificationUnavailable: ['Signature not checked', 'neutral'],
};
export const signatureLabel = (status: string): [string, Tone] => signatureLabels[status] ?? [status, 'warning'];

export const scannerLabel: Record<string, [string, Tone]> = {
  Ready: ['Ready', 'success'],
  Outdated: ['Definitions out of date', 'warning'],
  Unavailable: ['Not responding', 'danger'],
  NotConfigured: ['Not configured', 'neutral'],
};

export const suggestionLabel: Record<string, string> = {
  SilentInstall: 'Silent install parameters',
  SilentUninstall: 'Silent uninstall',
  Detection: 'Installation check',
};

export const fieldLabel: Record<string, string> = {
  ProductName: 'Application name',
  ProductVersion: 'Product version',
  FileVersion: 'File version',
  ProductVersionFixed: 'Numeric product version',
  Publisher: 'Publisher',
  Description: 'Description',
  OriginalFileName: 'Original file name',
  Copyright: 'Copyright',
  ProductCode: 'Product code',
  UpgradeCode: 'Upgrade code',
  PackageCode: 'Package code',
  PackageName: 'Package identity name',
  PackagePublisher: 'Package identity publisher',
};
