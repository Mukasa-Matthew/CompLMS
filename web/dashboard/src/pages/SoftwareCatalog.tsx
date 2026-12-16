import { ArrowLeft, Package, Upload } from 'lucide-react';
import { useState } from 'react';
import { analysisLabel, displayName, field, iconUrl, malwareLabel, scannerLabel, signatureLabel, type ArtifactPage, type ArtifactSummary, type SecurityHealth } from '../features/catalog';
import { bytes, dateTime } from '../format';
import { useApi } from '../hooks';
import { link } from '../router';
import { Badge } from '../ui/Badge';
import { Button } from '../ui/Button';
import { PageHeader } from '../ui/PageHeader';
import { Panel, TableScroll } from '../ui/Panel';
import { EmptyState, ErrorState, Loading } from '../ui/States';
import { toast } from '../ui/Toaster';

export function PackageIcon({ artifact, size = 'size-8' }: { artifact: Pick<ArtifactSummary, 'id' | 'hasIcon'>; size?: string }) {
  const [failed, setFailed] = useState(false);
  return artifact.hasIcon && !failed
    ? <img src={iconUrl(artifact.id)} alt="" className={`${size} shrink-0 rounded-sm object-contain`} onError={() => setFailed(true)} />
    : <span className={`${size} grid shrink-0 place-items-center rounded-sm bg-primary-soft text-primary-strong`}><Package aria-hidden="true" className="size-4" /></span>;
}

function uploadError(request: XMLHttpRequest): { message: string; existingId?: string } {
  try {
    const body = JSON.parse(request.responseText) as { error?: string; detail?: string; existingId?: unknown };
    return {
      message: body.error || body.detail || `Upload failed (${request.status})`,
      existingId: request.status === 409 && typeof body.existingId === 'string' ? body.existingId : undefined,
    };
  } catch {
    return { message: `Upload failed (${request.status})` };
  }
}

export function SoftwareCatalog() {
  const [offset, setOffset] = useState(0);
  const [file, setFile] = useState<File>();
  const [progress, setProgress] = useState<number>();
  const [busy, setBusy] = useState(false);
  // Remounting the uncontrolled file input clears the chosen file after a successful upload.
  const [inputKey, setInputKey] = useState(0);
  const catalog = useApi<ArtifactPage>(`catalog/artifacts?offset=${offset}&limit=25`, 5);

  const upload = () => {
    if (!file) return;
    const request = new XMLHttpRequest();
    request.open('POST', '/api/ui/catalog/artifacts');
    request.setRequestHeader('X-LabMonitor-Request', '1');
    request.setRequestHeader('X-Installer-Name', encodeURIComponent(file.name));
    request.setRequestHeader('Content-Type', 'application/octet-stream');
    request.upload.onprogress = (event) => { if (event.lengthComputable) setProgress(Math.round((event.loaded * 100) / event.total)); };
    request.onload = () => {
      setBusy(false);
      if (request.status >= 200 && request.status < 300) {
        toast.success('Installer saved in quarantine. Analysis starts automatically.');
        setFile(undefined);
        setInputKey((key) => key + 1);
        catalog.reload();
      } else {
        const { message, existingId } = uploadError(request);
        if (existingId) {
          // The same file is already quarantined: nothing new was stored, so offer the existing record.
          setFile(undefined);
          setInputKey((key) => key + 1);
          toast.error(message, { action: { label: 'Open it', onClick: () => { window.location.hash = link('software', 'catalog', existingId); } } });
        } else toast.error(message);
      }
    };
    request.onerror = () => { setBusy(false); toast.error('Upload failed due to a network error'); };
    setBusy(true);
    setProgress(0);
    request.send(file);
  };

  return (
    <>
      <PageHeader
        before={<a href={link('software')} className="mb-3 inline-flex items-center gap-1 text-sm text-primary hover:underline"><ArrowLeft aria-hidden="true" className="size-4" />Installed software</a>}
        title="Installer catalog"
        description="Uploaded installers stay in quarantine. LabMonitor reads their metadata, checks digital signatures and scans for malware without running them. Nothing can be deployed until it passes every check and a tested installation."
      />
      <div className="grid gap-5">
        <SecurityChecks />
        <Panel title="Upload an installer" description="Use the vendor's official EXE, MSI or MSIX file. The server keeps it in private quarantine storage.">
          <div className="flex flex-wrap items-end gap-3 p-4">
            <label className="grid gap-1 text-sm">
              Installer file
              <input key={inputKey} type="file" accept=".exe,.msi,.msix" disabled={busy} onChange={(e) => setFile(e.target.files?.[0])} />
            </label>
            <Button variant="primary" disabled={!file || busy} onClick={upload}><Upload aria-hidden="true" />Upload installer</Button>
            {busy && (
              <div role="status" className="flex min-w-64 items-center gap-3 text-sm">
                <progress max={100} value={progress ?? 0} aria-label="Upload progress" className="h-2 w-40" />
                Uploading {progress ?? 0}%
              </div>
            )}
          </div>
        </Panel>
        <Panel title="Quarantined installers">
          <ErrorState message={catalog.error} onRetry={catalog.reload} className="m-4" />
          {!catalog.data ? !catalog.error && <Loading /> : catalog.data.total === 0 ? (
            <EmptyState title="No installers uploaded">Upload an official installer to analyze it.</EmptyState>
          ) : (
            <>
              <TableScroll label="Quarantined installers">
                <table className="data-table">
                  <thead><tr><th>Application</th><th>Version</th><th>Publisher</th><th>Installer type</th><th>Architecture</th><th>Analysis</th><th>Security checks</th><th>Status</th></tr></thead>
                  <tbody>
                    {catalog.data.items.map((item) => {
                      const [analysis, analysisTone] = analysisLabel[item.analysisState] ?? [item.analysisState, 'neutral'];
                      const [malware, malwareTone] = malwareLabel(item.malwareStatus);
                      const [signature, signatureTone] = signatureLabel(item.signatureStatus);
                      return (
                        <tr key={item.id}>
                          <td>
                            <a href={link('software', 'catalog', item.id)} className="flex items-center gap-2.5 font-medium text-primary hover:underline">
                              <PackageIcon artifact={item} />
                              <span className="min-w-0"><span className="block">{displayName(item)}</span><span className="block text-xs font-normal text-muted">{item.fileName} · {bytes(item.size)}</span></span>
                            </a>
                          </td>
                          <td>{field(item, 'ProductVersion') ?? <span className="text-muted">Unknown</span>}</td>
                          <td>{field(item, 'Publisher') ?? <span className="text-muted">Unknown</span>}</td>
                          <td>{item.installerTechnology ?? <span className="text-muted">Not identified</span>}</td>
                          <td>{item.architecture ?? <span className="text-muted">Unknown</span>}</td>
                          <td><Badge tone={analysisTone}>{analysis}</Badge></td>
                          <td><div className="flex flex-col items-start gap-1"><Badge tone={malwareTone}>{malware}</Badge><Badge tone={signatureTone}>{signature}</Badge></div></td>
                          <td><Badge tone={item.state === 'Rejected' ? 'danger' : 'warning'}>{item.state}</Badge><span className="mt-1 block text-xs text-muted">{dateTime(item.uploadedAt)}</span></td>
                        </tr>
                      );
                    })}
                  </tbody>
                </table>
              </TableScroll>
              <div className="flex items-center justify-between p-4 text-sm">
                <span>{catalog.data.total} {catalog.data.total === 1 ? 'installer' : 'installers'}</span>
                <div className="flex gap-2">
                  <Button size="sm" disabled={offset === 0} onClick={() => setOffset(Math.max(0, offset - 25))}>Previous</Button>
                  <Button size="sm" disabled={offset + 25 >= catalog.data.total} onClick={() => setOffset(offset + 25)}>Next</Button>
                </div>
              </div>
            </>
          )}
        </Panel>
      </div>
    </>
  );
}

/** Readiness of the local checks, so a "scan unavailable" result is explained where it is seen. */
function SecurityChecks() {
  const { data } = useApi<SecurityHealth>('catalog/security', 60);
  if (!data?.scanner || !data.codeSigning) return null;
  const [scanner, scannerTone] = scannerLabel[data.scanner.status] ?? [data.scanner.status, 'warning'];
  return (
    <Panel title="Security checks on this server">
      <dl className="grid gap-4 p-4 text-sm md:grid-cols-2">
        <div><dt className="flex items-center gap-2 font-medium">Malware scanner <Badge tone={scannerTone}>{scanner}</Badge></dt><dd className="mt-1 text-muted">{data.scanner.detail}</dd></div>
        <div><dt className="flex items-center gap-2 font-medium">Signature verification <Badge tone={data.codeSigning.status === 'Ready' ? 'success' : 'danger'}>{data.codeSigning.status === 'Ready' ? 'Ready' : 'Unavailable'}</Badge></dt><dd className="mt-1 text-muted">{data.codeSigning.detail}</dd></div>
      </dl>
    </Panel>
  );
}
