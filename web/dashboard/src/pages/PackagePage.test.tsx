import { act, fireEvent, render, screen, within } from '@testing-library/react';
import { afterEach, describe, expect, it, vi } from 'vitest';
import { api } from '../api';
import { emptyProfile, joinArguments, parseCodes, splitArguments, type PackageDetail, type PackageVersion } from '../features/packages';
import { PackagePage } from './PackagePage';

afterEach(() => vi.restoreAllMocks());

const version: PackageVersion = {
  id: 'v1', version: '2.56.1.2', state: 'Draft', createdAt: '2026-12-11T10:00:00Z', createdBy: 'admin',
  artifact: { id: 'a1', fileName: 'Git-2.56.1.2-64-bit.exe', sha256: 'AB'.repeat(32), size: 72_000_000, state: 'Quarantined', analysisState: 'NeedsReview', signatureStatus: 'Untrusted', malwareStatus: 'Clean', architecture: 'x64', installerTechnology: 'Inno Setup' },
  profile: emptyProfile, executionHash: 'H1',
  securityReviewedAt: null, securityReviewedBy: null, reviewedSignatureStatus: null, reviewedMalwareStatus: null, signatureExceptionReason: null,
  testedAt: null, testedBy: null, testEvidence: null, testDeviceId: null, lastTestResult: null,
  approvedAt: null, approvedBy: null, approvedSha256: null, revokedAt: null, revokedBy: null, revokedReason: null, deploymentBlocker: null,
};
const pkg = (v: Partial<PackageVersion>): PackageDetail => ({
  id: 'p1', name: 'Git for Windows', publisher: 'The Git Development Community', description: null, createdAt: '2026-12-11T10:00:00Z', createdBy: 'admin', archivedAt: null,
  versions: [{ ...version, ...v }],
  history: [{ at: '2026-12-11T10:00:00Z', actor: 'admin', action: 'package.version.created', target: 'v1', detail: 'Git for Windows 2.56.1.2' }],
});

describe('argument helpers', () => {
  it('splits arguments without a shell and keeps quoted values together', () => {
    expect(splitArguments('/VERYSILENT  /DIR="C:\\Program Files\\Git" /NORESTART')).toEqual(['/VERYSILENT', '/DIR=C:\\Program Files\\Git', '/NORESTART']);
    expect(splitArguments('')).toEqual([]);
    expect(joinArguments(['/A', 'B C'])).toBe('/A "B C"');
    expect(parseCodes('0, 3010')).toEqual([0, 3010]);
    expect(parseCodes('0, x')).toBeNull();
  });
});

describe('package page', () => {
  it('asks for a written justification when the signature is not valid', async () => {
    vi.spyOn(api, 'get').mockResolvedValue(pkg({}));
    const post = vi.spyOn(api, 'post').mockResolvedValue(undefined);
    render(<PackagePage id="p1" />);
    const step = await screen.findByRole('region', { name: 'Next step' });
    const reason = within(step).getByLabelText(/trustworthy despite its signature result/);
    fireEvent.change(reason, { target: { value: 'Downloaded from git-scm.com; SHA-256 matched the release notes.' } });
    await act(async () => { fireEvent.click(within(step).getByRole('button', { name: 'Record security review' })); });
    expect(post).toHaveBeenCalledWith('catalog/versions/v1/security-review', { signatureException: 'Downloaded from git-scm.com; SHA-256 matched the release notes.' });
    expect(screen.getByText('Version added')).toBeInTheDocument();
  });

  it('shows the server refusal when a gate is not met', async () => {
    vi.spyOn(api, 'get').mockResolvedValue(pkg({ artifact: { ...version.artifact!, signatureStatus: 'Valid', malwareStatus: 'ScannerUnavailable' } }));
    vi.spyOn(api, 'post').mockRejectedValue(new Error('The malware scan result is ScannerUnavailable; a clean scan with current definitions is required.'));
    render(<PackagePage id="p1" />);
    const step = await screen.findByRole('region', { name: 'Next step' });
    expect(within(step).queryByLabelText(/trustworthy/)).not.toBeInTheDocument();
    await act(async () => { fireEvent.click(within(step).getByRole('button', { name: 'Record security review' })); });
    expect(await within(step).findByText(/clean scan with current definitions/)).toBeInTheDocument();
  });

  it('records test evidence only once it is descriptive', async () => {
    vi.spyOn(api, 'get').mockResolvedValue(pkg({ state: 'ReadyForTesting' }));
    const post = vi.spyOn(api, 'post').mockResolvedValue(undefined);
    render(<PackagePage id="p1" />);
    const step = await screen.findByRole('region', { name: 'Next step' });
    const passed = within(step).getByRole('button', { name: 'Record test passed' });
    expect(passed).toBeDisabled();
    fireEvent.change(within(step).getByLabelText('What was tested and observed'), { target: { value: 'Installed on LAB-TEST-01; git --version printed 2.56.1.2.' } });
    await act(async () => { fireEvent.click(passed); });
    expect(post).toHaveBeenCalledWith('catalog/versions/v1/test-result', { passed: true, evidence: 'Installed on LAB-TEST-01; git --version printed 2.56.1.2.' });
  });

  it('saves installation settings as an argument list and warns that approval is withdrawn', async () => {
    vi.spyOn(api, 'get').mockResolvedValue(pkg({ state: 'Approved', approvedAt: '2026-12-11T11:00:00Z', approvedBy: 'admin' }));
    const put = vi.spyOn(api, 'put').mockResolvedValue(undefined);
    render(<PackagePage id="p1" />);
    expect(await screen.findByText('Approved for deployment')).toBeInTheDocument();
    expect(screen.getByText(/withdraws the current approval/)).toBeInTheDocument();
    fireEvent.change(screen.getByLabelText('Silent install arguments'), { target: { value: '/VERYSILENT /NORESTART' } });
    fireEvent.change(screen.getByLabelText(/Installed application name to verify/), { target: { value: 'Git' } });
    fireEvent.change(screen.getByLabelText('Expected version'), { target: { value: '2.56.1.2' } });
    await act(async () => { fireEvent.click(screen.getByRole('button', { name: 'Save settings' })); });
    expect(put).toHaveBeenCalledWith('catalog/versions/v1/profile', expect.objectContaining({
      installArguments: ['/VERYSILENT', '/NORESTART'], detectionDisplayName: 'Git', detectionVersion: '2.56.1.2', requiresLicense: false, uninstallArguments: null,
    }));
  });

  it('explains why an approved version is not deployable', async () => {
    vi.spyOn(api, 'get').mockResolvedValue(pkg({ state: 'Approved', approvedAt: '2026-12-11T11:00:00Z', approvedBy: 'admin', deploymentBlocker: 'The installer has not finished analysis.' }));
    render(<PackagePage id="p1" />);
    expect(await screen.findByText('Not deployable')).toBeInTheDocument();
    expect(screen.getByText('The installer has not finished analysis.')).toBeInTheDocument();
  });

  it('does not offer changes on a revoked version', async () => {
    vi.spyOn(api, 'get').mockResolvedValue(pkg({ state: 'Revoked', revokedAt: '2026-12-11T12:00:00Z', revokedBy: 'admin', revokedReason: 'Superseded by 2.57' }));
    render(<PackagePage id="p1" />);
    expect(await screen.findByText('Approval revoked')).toBeInTheDocument();
    expect(screen.queryByRole('region', { name: 'Next step' })).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Save settings' })).not.toBeInTheDocument();
  });
});
