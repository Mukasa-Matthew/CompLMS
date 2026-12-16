import { act, fireEvent, render, screen, within } from '@testing-library/react';
import { afterEach, describe, expect, it, vi } from 'vitest';
import { api } from '../api';
import type { ArtifactDetails, ArtifactSummary } from '../features/catalog';
import { PackageDetails } from './PackageDetails';
import { SoftwareCatalog } from './SoftwareCatalog';
import { toast } from '../ui/Toaster';

const summary: ArtifactSummary = {
  id: 'a1', fileName: 'Git-2.56.1.2-64-bit.exe', containerType: 'PE candidate', size: 75_244_585, sha256: 'ABC', state: 'Quarantined',
  uploadedAt: '2026-12-11T10:00:00Z', uploadedBy: 'admin', analysisState: 'NeedsReview', architecture: 'x64', architectureSource: 'PE COFF machine',
  signatureStatus: 'VerificationUnavailable', malwareStatus: 'ScannerUnavailable', metadataStatus: 'ExtractedUnverified', installerTechnology: 'Inno Setup', hasIcon: false,
  extracted: {
    ProductName: { value: 'Git', source: 'PE version resource (sandboxed 7-Zip)' },
    ProductVersion: { value: '2.56.1.2', source: 'PE version resource (sandboxed 7-Zip)' },
    Publisher: { value: 'The Git Development Community', source: 'PE version resource (sandboxed 7-Zip)' },
  },
};

afterEach(() => vi.restoreAllMocks());

describe('installer catalog', () => {
  it('lists real quarantine records with extracted metadata and honest security states', async () => {
    vi.spyOn(api, 'get').mockResolvedValue({ total: 1, items: [summary] });
    render(<SoftwareCatalog />);
    const row = (await screen.findByText('Git')).closest('tr')!;
    expect(within(row).getByText('2.56.1.2')).toBeInTheDocument();
    expect(within(row).getByText('The Git Development Community')).toBeInTheDocument();
    expect(within(row).getByText('Inno Setup')).toBeInTheDocument();
    expect(within(row).getByText('Quarantined')).toBeInTheDocument();
    expect(within(row).getByText('Malware scan unavailable')).toBeInTheDocument();
    expect(within(row).getByText('Signature not checked')).toBeInTheDocument();
    expect(within(row).getByRole('link')).toHaveAttribute('href', '#/software/catalog/a1');
  });

  it('shows real upload progress and clears the chosen file once the server accepts it', async () => {
    vi.spyOn(api, 'get').mockResolvedValue({ total: 0, items: [] });
    const sent: FakeUpload[] = [];
    class FakeUpload {
      upload: { onprogress?: (event: ProgressEvent) => void } = {};
      onload?: () => void;
      onerror?: () => void;
      status = 0;
      headers: Record<string, string> = {};
      open = vi.fn();
      setRequestHeader(name: string, value: string) { this.headers[name] = value; }
      send() { sent.push(this); }
    }
    vi.stubGlobal('XMLHttpRequest', FakeUpload);
    try {
      render(<SoftwareCatalog />);
      const input = screen.getByLabelText('Installer file') as HTMLInputElement;
      fireEvent.change(input, { target: { files: [new File(['MZ'], 'setup.exe')] } });
      fireEvent.click(screen.getByRole('button', { name: 'Upload installer' }));
      expect(sent).toHaveLength(1);
      const request = sent[0]!;
      expect(request.headers['X-Installer-Name']).toBe('setup.exe');

      act(() => request.upload.onprogress?.({ lengthComputable: true, loaded: 40, total: 100 } as ProgressEvent));
      expect(screen.getByRole('progressbar', { name: 'Upload progress' })).toHaveAttribute('value', '40');
      expect(screen.getByText('Uploading 40%')).toBeInTheDocument();

      act(() => { request.status = 201; request.onload?.(); });
      const fresh = screen.getByLabelText('Installer file') as HTMLInputElement;
      expect(fresh).not.toBe(input);
      expect(fresh.files?.length ?? 0).toBe(0);
      expect(screen.getByRole('button', { name: 'Upload installer' })).toBeDisabled();
    } finally {
      vi.unstubAllGlobals();
    }
  });

  it('points to the existing record when the same installer is uploaded again', async () => {
    vi.spyOn(api, 'get').mockResolvedValue({ total: 0, items: [] });
    const error = vi.spyOn(toast, 'error').mockImplementation(() => 1);
    const sent: { status: number; responseText: string; onload?: () => void }[] = [];
    vi.stubGlobal('XMLHttpRequest', class {
      upload = {};
      status = 0;
      responseText = '';
      onload?: () => void;
      open() {}
      setRequestHeader() {}
      send() { sent.push(this); }
    });
    try {
      render(<SoftwareCatalog />);
      fireEvent.change(screen.getByLabelText('Installer file'), { target: { files: [new File(['MZ'], 'setup.exe')] } });
      fireEvent.click(screen.getByRole('button', { name: 'Upload installer' }));
      const request = sent[0]!;
      act(() => {
        request.status = 409;
        request.responseText = JSON.stringify({ error: 'This installer is already in the catalog.', existingId: 'a1' });
        request.onload?.();
      });
      expect(error).toHaveBeenCalledOnce();
      const [message, options] = error.mock.calls[0]! as [string, { action: { label: string; onClick: () => void } }];
      expect(message).toBe('This installer is already in the catalog.');
      expect(options.action.label).toBe('Open it');
      options.action.onClick();
      expect(window.location.hash).toBe('#/software/catalog/a1');
      expect((screen.getByLabelText('Installer file') as HTMLInputElement).files?.length ?? 0).toBe(0);
    } finally {
      vi.unstubAllGlobals();
      window.location.hash = '';
    }
  });

  it('explains the state of the local scanner and signature checks', async () => {
    vi.spyOn(api, 'get').mockImplementation(async (path: string) => path === 'catalog/security'
      ? { scanner: { status: 'NotConfigured', detail: 'No local ClamAV daemon is configured.', engine: null, databaseVersion: null, databaseDate: null }, codeSigning: { status: 'Ready', detail: 'Authenticode (EXE) is verified.', customRoots: 0, onlineRevocation: false } }
      : { total: 1, items: [summary] });
    render(<SoftwareCatalog />);
    expect(await screen.findByText('No local ClamAV daemon is configured.')).toBeInTheDocument();
    expect(screen.getByText('Not configured')).toBeInTheDocument();
  });

  it('falls back to the file name when nothing was extracted', async () => {
    vi.spyOn(api, 'get').mockResolvedValue({ total: 1, items: [{ ...summary, extracted: null, installerTechnology: null, metadataStatus: 'NotFound' }] });
    render(<SoftwareCatalog />);
    expect(await screen.findByText('Git-2.56.1.2-64-bit.exe')).toBeInTheDocument();
    expect(screen.getByText('Not identified')).toBeInTheDocument();
  });
});

describe('package details', () => {
  const details: ArtifactDetails = {
    ...summary, analyzedAt: '2026-12-11T10:01:00Z', installerTechnologyEvidence: 'Inno Setup loader offset table in RCDATA resource 11111', iconSource: null,
    suggestions: [{ kind: 'SilentInstall', value: '/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /SP-', basis: 'Documented Inno Setup command-line parameters.' }],
    verified: { sha256: 'Recomputed from stored file and matches upload', installation: 'Not tested: no installation has been performed' },
    signature: null, signatureCheckedAt: null, malware: null, malwareScannedAt: null,
  };

  it('separates extracted values, suggestions and verified facts', async () => {
    vi.spyOn(api, 'get').mockResolvedValue(details);
    render(<PackageDetails id="a1" />);
    expect(await screen.findByRole('heading', { name: /Git/ })).toBeInTheDocument();
    const extracted = screen.getByRole('region', { name: 'Extracted metadata table' });
    expect(within(extracted).getAllByText('PE version resource (sandboxed 7-Zip)')).toHaveLength(3);
    const suggestions = screen.getByRole('region', { name: 'Suggestions table' });
    expect(within(suggestions).getByText('/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /SP-')).toBeInTheDocument();
    expect(within(suggestions).getByText('Suggested')).toBeInTheDocument();
    expect(screen.getByText('Not tested: no installation has been performed')).toBeInTheDocument();
    expect(screen.getByText(/cannot be approved or deployed/)).toBeInTheDocument();
  });

  it('shows signature and malware evidence and offers a recheck', async () => {
    vi.spyOn(api, 'get').mockResolvedValue({
      ...details, signatureStatus: 'Untrusted', malwareStatus: 'Clean', signatureCheckedAt: '2026-12-11T10:01:00Z', malwareScannedAt: '2026-12-11T10:01:00Z',
      signature: { status: 'Untrusted', detail: 'The certificate chain is not trusted (UntrustedRoot).', publisher: 'Johannes Schindelin', subject: 'CN=Johannes Schindelin', issuer: 'CN=Microsoft ID Verified CS AOC CA 04', thumbprint: 'ABC123', certificateNotBefore: '2026-11-29T00:00:00Z', certificateNotAfter: '2026-12-02T00:00:00Z', timestampedAt: '2026-11-30T00:00:00Z', timestampAuthority: 'Microsoft Public RSA Time Stamping Authority', digestAlgorithm: 'SHA-256' },
      malware: { status: 'Clean', detail: 'No malware signature matched.', signature: null, engine: '1.4.2', databaseVersion: '27471', databaseDate: '2026-12-11T08:00:00Z' },
    });
    const post = vi.spyOn(api, 'post').mockResolvedValue(undefined);
    render(<PackageDetails id="a1" />);
    expect(await screen.findByText('Johannes Schindelin')).toBeInTheDocument();
    expect(screen.getAllByText('Signed, publisher not trusted here').length).toBeGreaterThan(0);
    expect(screen.getAllByText('No threats found').length).toBeGreaterThan(0);
    expect(screen.getByText('ClamAV 1.4.2')).toBeInTheDocument();
    await act(async () => { fireEvent.click(screen.getByRole('button', { name: 'Check again' })); });
    expect(post).toHaveBeenCalledWith('catalog/artifacts/a1/recheck');
  });

  it('marks a rejected installer as permanently quarantined without a recheck', async () => {
    vi.spyOn(api, 'get').mockResolvedValue({
      ...details, state: 'Rejected', malwareStatus: 'Infected',
      malware: { status: 'Infected', detail: 'Malware signature matched: Eicar-Test-Signature.', signature: 'Eicar-Test-Signature', engine: '1.4.2', databaseVersion: '27471', databaseDate: null },
    });
    render(<PackageDetails id="a1" />);
    expect(await screen.findByText('Rejected: malware detected')).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Check again' })).not.toBeInTheDocument();
  });

  it('does not guess switches for an unidentified installer', async () => {
    vi.spyOn(api, 'get').mockResolvedValue({ ...details, installerTechnology: null, suggestions: null });
    render(<PackageDetails id="a1" />);
    expect(await screen.findByText(/does not guess silent installation parameters/)).toBeInTheDocument();
  });
});
