import { useState } from 'react';
import { api } from '../../api';
import { ago } from '../../format';
import { useApi } from '../../hooks';
import { Badge, type Tone } from '../../ui/Badge';
import { Button } from '../../ui/Button';
import { Field, Select } from '../../ui/Field';
import { Panel, TableScroll } from '../../ui/Panel';
import { EmptyState, ErrorState, Loading } from '../../ui/States';
import { toast } from '../../ui/Toaster';

type Row = { id: string; hostname: string; location: string | null; minutes: number | null; reportedScanSeconds: number | null; lastHeartbeatAt: string | null };

function applied(d: Row): [string, Tone] {
  if (!d.lastHeartbeatAt) return ['Waiting for first report', 'neutral'];
  if (!d.reportedScanSeconds) return ['Agent needs an update', 'warning'];
  if (!d.minutes) return ['Uses its own setting', 'neutral'];
  return d.minutes * 60 === d.reportedScanSeconds ? ['Applied', 'success'] : ['Waiting to apply', 'info'];
}

export function ScanSettings() {
  const { data, reload, error } = useApi<Row[]>('scan-settings', 30);
  const [group, setGroup] = useState('');
  const [minutes, setMinutes] = useState(15);
  const [busy, setBusy] = useState(false);
  const labs = [...new Set(data?.map((row) => row.location).filter((g): g is string => !!g))].sort();
  const selected = group || labs[0] || '';
  const rows = data?.filter((row) => row.location === selected);

  const save = async () => {
    setBusy(true);
    try {
      await api.post('scan-settings', { location: selected, minutes });
      toast.success(minutes ? `${selected} will scan software every ${minutes} minutes` : `${selected} uses each computer's own setting`);
      reload();
    } catch (e) {
      toast.error(e instanceof Error ? e.message : String(e));
    } finally {
      setBusy(false);
    }
  };

  return (
    <Panel title="Software scan interval" description="How often computers in a lab check their installed software. Computers pick up a change at their next report.">
      <ErrorState message={error} onRetry={reload} className="m-4" />
      {!data ? (
        !error && <Loading />
      ) : labs.length === 0 ? (
        <EmptyState title="No computers are in a lab yet">Set a computer's lab on its page, or enrol computers with a lab's code.</EmptyState>
      ) : (
        <>
          <div className="flex flex-wrap items-end gap-3 border-b border-line p-4">
            <Field label="Lab" className="w-56">
              {(p) => (
                <Select {...p} value={selected} onChange={(e) => setGroup(e.target.value)}>
                  {labs.map((g) => (
                    <option key={g}>{g}</option>
                  ))}
                </Select>
              )}
            </Field>
            <Field label="Scan every" className="w-56">
              {(p) => (
                <Select {...p} value={minutes} onChange={(e) => setMinutes(Number(e.target.value))}>
                  <option value={0}>Computer's own setting</option>
                  {[15, 30, 60, 360].map((m) => (
                    <option key={m} value={m}>
                      {m < 60 ? `${m} minutes` : `${m / 60} hour${m === 60 ? '' : 's'}`}
                    </option>
                  ))}
                </Select>
              )}
            </Field>
            <Button variant="primary" disabled={busy} onClick={save}>
              Save for {selected}
            </Button>
          </div>
          <TableScroll label={`Computers in ${selected}`}>
            <table className="data-table">
              <thead>
                <tr>
                  <th scope="col">Computer</th>
                  <th scope="col">Lab setting</th>
                  <th scope="col">Computer reports</th>
                  <th scope="col">Status</th>
                  <th scope="col">Last report</th>
                </tr>
              </thead>
              <tbody>
                {rows?.map((d) => {
                  const [label, tone] = applied(d);
                  return (
                    <tr key={d.id}>
                      <td className="font-medium">{d.hostname}</td>
                      <td>{d.minutes ? `${d.minutes} min` : 'Own setting'}</td>
                      <td>{d.reportedScanSeconds ? `${d.reportedScanSeconds / 60} min` : '—'}</td>
                      <td>
                        <Badge tone={tone}>{label}</Badge>
                      </td>
                      <td>{ago(d.lastHeartbeatAt)}</td>
                    </tr>
                  );
                })}
              </tbody>
            </table>
          </TableScroll>
        </>
      )}
    </Panel>
  );
}
