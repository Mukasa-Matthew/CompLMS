import type { Overview as OverviewData } from '../api';
import { ChangeFeed, ErrorAlert, Loading, Panel, StatusBadge, Usage } from '../components/common';
import { ago, reasonLabel } from '../format';
import { useApi } from '../hooks';
import { link, navigate } from '../router';

export function Overview() {
  const { data, error } = useApi<OverviewData>('overview', 30);

  if (!data) return error ? <ErrorAlert message={error} /> : <Loading />;

  return (
    <>
      <div className="page-header">
        <div>
          <h1>Overview</h1>
          <p>Live status of every computer running the LabMonitor agent. Refreshes every 30 seconds.</p>
        </div>
      </div>
      <ErrorAlert message={error} />

      {data.total === 0 ? (
        <GettingStarted />
      ) : (
        <>
          <div className="stats">
            <Stat label="Computers" value={data.total} href={link('devices')} />
            <Stat label="Online" value={data.online} tone="green" href={`${link('devices')}?status=online`} />
            <Stat label="Need attention" value={data.degraded} tone={data.degraded ? 'amber' : undefined} href={`${link('devices')}?status=degraded`} />
            <Stat label="Offline" value={data.offline} tone="gray" href={`${link('devices')}?status=offline`} />
            <Stat label="Disk health warnings" value={data.diskWarnings} tone={data.diskWarnings ? 'red' : undefined} />
            <Stat label="Drives over 90% full" value={data.lowDiskSpace} tone={data.lowDiskSpace ? 'amber' : undefined} />
          </div>

          <div className="grid grid-2">
            <Panel title="Needs attention" actions={<a href={link('devices')}>All computers</a>}>
              {data.attention.length === 0 ? (
                <div className="empty">
                  <h3>All good</h3>
                  Every computer is online and healthy.
                </div>
              ) : (
                <div className="table-wrap">
                  <table>
                    <tbody>
                      {data.attention.map((d) => (
                        <tr key={d.id} className="clickable" onClick={() => navigate('devices', d.id)}>
                          <td>
                            <div className="strong">{d.hostname}</div>
                            <div className="small muted">{d.location ?? 'No location'}</div>
                          </td>
                          <td>
                            <StatusBadge status={d.status} />
                          </td>
                          <td className="small muted">
                            {d.status === 'offline'
                              ? `Last seen ${ago(d.lastSeenAt)}`
                              : [
                                  ...d.statusReasons.map(reasonLabel),
                                  ...(d.diskHealth === 'Warning' || d.diskHealth === 'Unhealthy' ? [`Disk health: ${d.diskHealth}`] : []),
                                ].join(' · ') || (d.maxDiskUsagePercent !== null && d.maxDiskUsagePercent >= 90 ? 'A drive is almost full' : '')}
                          </td>
                          <td>{d.status !== 'offline' && <Usage value={d.maxDiskUsagePercent} />}</td>
                        </tr>
                      ))}
                    </tbody>
                  </table>
                </div>
              )}
            </Panel>

            <Panel title="Labs and locations">
              <div className="panel-body">
                {data.locations.map((l) => (
                  <div className="location-row" key={l.location || '-'}>
                    <a href={`${link('devices')}?location=${encodeURIComponent(l.location || '-')}`}>
                      {l.location || <span className="muted">No location set</span>}
                    </a>
                    <Usage value={l.total ? (l.online / l.total) * 100 : 0} />
                    <span className="small muted nowrap">
                      {l.online} of {l.total} on
                    </span>
                  </div>
                ))}
                {data.locations.some((l) => !l.location) && (
                  <p className="small muted">Tip: open a computer and set its location (for example “Lab 1”) to group it here.</p>
                )}
              </div>
            </Panel>
          </div>

          <Panel title="Recent changes" actions={<a href={link('changes')}>All changes</a>} className="mt">
            <ChangeFeed changes={data.recentChanges} />
          </Panel>
        </>
      )}
    </>
  );
}

function Stat({ label, value, tone, href }: { label: string; value: number; tone?: string; href?: string }) {
  const content = (
    <>
      <div className="label">{label}</div>
      <div className="value">{value}</div>
    </>
  );
  return href ? (
    <a className={`panel stat ${tone ?? ''}`} href={href}>
      {content}
    </a>
  ) : (
    <div className={`panel stat ${tone ?? ''}`}>{content}</div>
  );
}

function GettingStarted() {
  return (
    <Panel title="Add your first computers">
      <div className="panel-body">
        <p>No computers have reported yet. Setting up a lab takes three steps:</p>
        <ol className="steps">
          <li>
            Go to <a href={link('settings')}>Settings</a> and create an <strong>enrollment code</strong> for your school.
          </li>
          <li>
            On each lab PC, run the LabMonitor installer as Administrator and enter that code once.
          </li>
          <li>The PC appears here within a minute and keeps reporting automatically.</li>
        </ol>
      </div>
    </Panel>
  );
}
