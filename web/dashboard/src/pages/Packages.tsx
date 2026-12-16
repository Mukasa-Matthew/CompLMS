import { ArrowLeft, Plus } from 'lucide-react';
import { useState } from 'react';
import { api } from '../api';
import { versionStateLabel, type PackageSummary } from '../features/packages';
import { useApi } from '../hooks';
import { link, navigate } from '../router';
import { Badge } from '../ui/Badge';
import { Button } from '../ui/Button';
import { Dialog } from '../ui/Dialog';
import { Field, Input, Textarea } from '../ui/Field';
import { PageHeader } from '../ui/PageHeader';
import { Panel, TableScroll } from '../ui/Panel';
import { Alert, EmptyState, ErrorState, Loading } from '../ui/States';
import { toast } from '../ui/Toaster';

export function Packages() {
  const [archived, setArchived] = useState(false);
  const packages = useApi<PackageSummary[]>(`catalog/packages${archived ? '?archived=true' : ''}`, 30);
  return (
    <>
      <PageHeader
        before={<a href={link('software')} className="mb-3 inline-flex items-center gap-1 text-sm text-primary hover:underline"><ArrowLeft aria-hidden="true" className="size-4" />Installed software</a>}
        title="Packages"
        description="Applications prepared for deployment. Each version passes a security review, a test on an isolated computer and an administrator's approval before it can be deployed."
        actions={<><Button variant="ghost" onClick={() => setArchived((a) => !a)}>{archived ? 'Show active' : 'Show archived'}</Button><NewPackage /></>}
      />
      <Panel title={archived ? 'Archived packages' : 'Packages'}>
        <ErrorState message={packages.error} onRetry={packages.reload} className="m-4" />
        {!packages.data ? !packages.error && <Loading /> : packages.data.length === 0 ? (
          <EmptyState title={archived ? 'No archived packages' : 'No packages yet'}>
            {archived ? 'Archived packages appear here.' : <>Upload an installer in the <a className="text-primary hover:underline" href={link('software', 'catalog')}>installer catalog</a>, then create a package from it.</>}
          </EmptyState>
        ) : (
          <TableScroll label="Packages">
            <table className="data-table">
              <thead><tr><th>Application</th><th>Publisher</th><th>Versions</th></tr></thead>
              <tbody>
                {packages.data.map((p) => (
                  <tr key={p.id}>
                    <td><a className="font-medium text-primary hover:underline" href={link('software', 'packages', p.id)}>{p.name}</a></td>
                    <td className="text-muted">{p.publisher ?? '—'}</td>
                    <td>
                      <div className="flex flex-wrap gap-2">
                        {p.versions.length === 0 ? <span className="text-muted">None</span> : p.versions.map((v) => {
                          const [label, tone] = versionStateLabel[v.state] ?? [v.state, 'neutral'];
                          return <span key={v.id} className="inline-flex items-center gap-1 text-sm">{v.version}<Badge tone={tone}>{label}</Badge></span>;
                        })}
                      </div>
                    </td>
                  </tr>
                ))}
              </tbody>
            </table>
          </TableScroll>
        )}
      </Panel>
    </>
  );
}

function NewPackage() {
  const [open, setOpen] = useState(false);
  const [name, setName] = useState('');
  const [publisher, setPublisher] = useState('');
  const [description, setDescription] = useState('');
  const [error, setError] = useState<string>();
  const [busy, setBusy] = useState(false);
  const submit = async () => {
    setBusy(true);
    setError(undefined);
    try {
      const created = await api.post<{ id: string }>('catalog/packages', { name, publisher: publisher || null, description: description || null });
      toast.success('Package created');
      setOpen(false);
      navigate('software', 'packages', created.id);
    } catch (e) { setError(e instanceof Error ? e.message : String(e)); }
    finally { setBusy(false); }
  };
  return (
    <>
      <Button variant="primary" onClick={() => setOpen(true)}><Plus aria-hidden="true" />New package</Button>
      <Dialog open={open} onOpenChange={setOpen} title="New package" description="Enter the application's name as administrators and students know it.">
        <form className="grid gap-4" onSubmit={(e) => { e.preventDefault(); void submit(); }}>
          <Field label="Application name">{(p) => <Input {...p} required maxLength={120} value={name} onChange={(e) => setName(e.target.value)} />}</Field>
          <Field label="Publisher (optional)">{(p) => <Input {...p} maxLength={120} value={publisher} onChange={(e) => setPublisher(e.target.value)} />}</Field>
          <Field label="Description (optional)">{(p) => <Textarea {...p} maxLength={1000} value={description} onChange={(e) => setDescription(e.target.value)} />}</Field>
          {error && <Alert tone="danger">{error}</Alert>}
          <div className="flex justify-end gap-2"><Button type="button" onClick={() => setOpen(false)}>Cancel</Button><Button type="submit" variant="primary" disabled={busy || !name.trim()}>Create package</Button></div>
        </form>
      </Dialog>
    </>
  );
}
