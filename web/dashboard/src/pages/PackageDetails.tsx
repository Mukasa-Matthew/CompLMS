import { ArrowLeft, RefreshCw } from 'lucide-react';
import { useState } from 'react';
import { api } from '../api';
import { Button } from '../ui/Button';
import { toast } from '../ui/Toaster';
import { analysisLabel, displayName, field, fieldLabel, malwareLabel, metadataLabel, signatureLabel, suggestionLabel, type ArtifactDetails } from '../features/catalog';
import { bytes, dateTime } from '../format';
import { useApi } from '../hooks';
import { link } from '../router';
import { Badge } from '../ui/Badge';
import { Facts } from '../ui/Facts';
import { PageHeader } from '../ui/PageHeader';
import { Panel, PanelBody, TableScroll } from '../ui/Panel';
import { Alert, EmptyState, ErrorState, Loading } from '../ui/States';
import { AddVersion } from './PackagePage';
import { PackageIcon } from './SoftwareCatalog';

const fieldOrder = Object.keys(fieldLabel);

export function PackageDetails({ id }: { id: string }) {
  const { data, error, reload } = useApi<ArtifactDetails>(`catalog/artifacts/${encodeURIComponent(id)}`, 5);
  const back = <a href={link('software', 'catalog')} className="mb-3 inline-flex items-center gap-1 text-sm text-primary hover:underline"><ArrowLeft aria-hidden="true" className="size-4" />Installer catalog</a>;
  if (error && !data) return <><PageHeader before={back} title="Installer" /><ErrorState message={error} onRetry={reload} /></>;
  if (!data) return <Loading rows={6} />;

  const [analysis, analysisTone] = analysisLabel[data.analysisState] ?? [data.analysisState, 'neutral'];
  const [malware, malwareTone] = malwareLabel(data.malwareStatus);
  const [signature, signatureTone] = signatureLabel(data.signatureStatus);
  const fields = Object.entries(data.extracted ?? {}).sort(([a], [b]) => (fieldOrder.indexOf(a) + 1 || 99) - (fieldOrder.indexOf(b) + 1 || 99));
  const version = field(data, 'ProductVersion');
  const rejected = data.state === 'Rejected';
  const sig = data.signature;
  const scan = data.malware;

  return (
    <>
      <PageHeader
        before={back}
        title={<span className="flex items-center gap-3"><PackageIcon artifact={data} size="size-10" />{displayName(data)}{version && <span className="font-normal text-muted">{version}</span>}</span>}
        description={`${data.fileName} · ${bytes(data.size)} · uploaded by ${data.uploadedBy} on ${dateTime(data.uploadedAt)}`}
        actions={!rejected && data.analysisState === 'NeedsReview' && <AddVersion artifactId={data.id} />}
      />
      <div className="grid gap-5">
        {rejected ? (
          <Alert tone="danger" title="Rejected: malware detected">
            The malware scanner matched {scan?.signature ?? 'a malware signature'}. The file stays in quarantine permanently and can never be approved or deployed.
          </Alert>
        ) : (
          <Alert tone="warning" title="In quarantine">
            This installer cannot be approved or deployed. Approval needs a clean malware scan, a valid digital signature and a tested installation on an isolated Windows computer.
          </Alert>
        )}

        <section className="grid gap-5 lg:grid-cols-2">
          <Panel title="Status">
            <PanelBody>
              <Facts items={[
                ['Catalog status', <Badge key="s" tone={rejected ? 'danger' : 'warning'}>{data.state}</Badge>],
                ['Analysis', <span key="a" className="flex flex-wrap items-center gap-2"><Badge tone={analysisTone}>{analysis}</Badge>{data.analyzedAt && <span className="text-xs text-muted">{dateTime(data.analyzedAt)}</span>}</span>],
                ['Metadata', metadataLabel[data.metadataStatus] ?? data.metadataStatus],
                ['Malware scan', <Badge key="m" tone={malwareTone}>{malware}</Badge>],
                ['Digital signature', <Badge key="g" tone={signatureTone}>{signature}</Badge>],
              ]} />
            </PanelBody>
          </Panel>
          <Panel title="Verified by LabMonitor" description="Facts LabMonitor established itself, not values the file reports.">
            <PanelBody>
              <Facts items={[
                ['File integrity', data.verified.sha256],
                ['Installation', data.verified.installation],
                ['Architecture', data.architecture ? `${data.architecture} (from ${data.architectureSource})` : 'Unknown'],
                ['Installer type', data.installerTechnology ? `${data.installerTechnology}` : 'Not identified'],
                ['Evidence', data.installerTechnologyEvidence],
                ['SHA-256', <code key="h" className="text-xs break-all">{data.sha256}</code>],
              ]} />
            </PanelBody>
          </Panel>
        </section>

        <section className="grid gap-5 lg:grid-cols-2">
          <Panel title="Digital signature" description="Checked on this server without running the installer." actions={!rejected && <RecheckButton id={data.id} busy={data.analysisState === 'Queued' || data.analysisState === 'Analyzing'} onDone={reload} />}>
            <PanelBody>
              <Facts items={[
                ['Result', <Badge key="g" tone={signatureTone}>{signature}</Badge>],
                ['Detail', sig?.detail ?? 'Not checked yet.'],
                ['Publisher', sig?.publisher],
                ['Issued by', sig?.issuer],
                ['Certificate valid', sig?.certificateNotBefore && sig.certificateNotAfter ? `${dateTime(sig.certificateNotBefore)} to ${dateTime(sig.certificateNotAfter)}` : null],
                ['Timestamp', sig?.timestampedAt ? `${dateTime(sig.timestampedAt)}${sig.timestampAuthority ? ` by ${sig.timestampAuthority}` : ''}` : null],
                ['Digest', sig?.digestAlgorithm],
                ['Certificate thumbprint', sig?.thumbprint && <code key="t" className="text-xs break-all">{sig.thumbprint}</code>],
                ['Checked', data.signatureCheckedAt && dateTime(data.signatureCheckedAt)],
              ]} />
            </PanelBody>
          </Panel>
          <Panel title="Malware scan" description="Scanned by the local ClamAV daemon. Installers are never sent to an external service.">
            <PanelBody>
              <Facts items={[
                ['Result', <Badge key="m" tone={malwareTone}>{malware}</Badge>],
                ['Detail', scan?.detail ?? 'Not scanned yet.'],
                ['Matched signature', scan?.signature],
                ['Scanner', scan?.engine && `ClamAV ${scan.engine}`],
                ['Definitions', scan?.databaseVersion && `Version ${scan.databaseVersion}${scan.databaseDate ? ` from ${dateTime(scan.databaseDate)}` : ''}`],
                ['Scanned', data.malwareScannedAt && dateTime(data.malwareScannedAt)],
              ]} />
            </PanelBody>
          </Panel>
        </section>

        <Panel title="Extracted from the installer" description="Values the file reports about itself. They are read without running the installer and are not verified.">
          {fields.length === 0 ? (
            <EmptyState title="No metadata extracted">{metadataLabel[data.metadataStatus] ?? data.metadataStatus}</EmptyState>
          ) : (
            <TableScroll label="Extracted metadata">
              <table className="data-table">
                <thead><tr><th>Field</th><th>Value</th><th>Source</th></tr></thead>
                <tbody>
                  {fields.map(([name, value]) => (
                    <tr key={name}><td>{fieldLabel[name] ?? name}</td><td className="break-all">{value.value}</td><td className="text-muted">{value.source}</td></tr>
                  ))}
                  {data.iconSource && <tr><td>Icon</td><td><PackageIcon artifact={data} /></td><td className="text-muted">{data.iconSource}</td></tr>}
                </tbody>
              </table>
            </TableScroll>
          )}
        </Panel>

        <Panel title="Suggestions" description="Recommended settings based on the installer type. An administrator must review and test them; they are never applied automatically.">
          {!data.suggestions?.length ? (
            <EmptyState title="No suggestions">
              {data.installerTechnology ? 'No reliable suggestion is available for this installer.' : 'The installer type was not identified, so LabMonitor does not guess silent installation parameters.'}
            </EmptyState>
          ) : (
            <TableScroll label="Suggestions">
              <table className="data-table">
                <thead><tr><th>Suggestion</th><th>Value</th><th>Basis</th></tr></thead>
                <tbody>
                  {data.suggestions.map((s) => (
                    <tr key={s.kind + s.value}><td>{suggestionLabel[s.kind] ?? s.kind}<Badge tone="info" className="ml-2">Suggested</Badge></td><td><code className="text-xs break-all">{s.value}</code></td><td className="text-muted">{s.basis}</td></tr>
                  ))}
                </tbody>
              </table>
            </TableScroll>
          )}
        </Panel>
      </div>
    </>
  );
}

function RecheckButton({ id, busy, onDone }: { id: string; busy: boolean; onDone: () => void }) {
  const [sending, setSending] = useState(false);
  const recheck = async () => {
    setSending(true);
    try {
      await api.post(`catalog/artifacts/${encodeURIComponent(id)}/recheck`);
      toast.success('Checks queued; results appear here when they finish');
      onDone();
    } catch (e) { toast.error(e instanceof Error ? e.message : String(e)); }
    finally { setSending(false); }
  };
  return <Button size="sm" disabled={busy || sending} onClick={recheck}><RefreshCw aria-hidden="true" />{busy ? 'Checking…' : 'Check again'}</Button>;
}
