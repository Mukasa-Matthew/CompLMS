import { RefreshCw } from 'lucide-react';
import { api } from '../api';
import { ago } from '../format';
import { useApi } from '../hooks';
import { TaskTable } from '../pages/settings/ManagementAccess';
import { Button } from '../ui/Button';
import { ConfirmDialog } from '../ui/Dialog';
import { Panel, PanelBody } from '../ui/Panel';
import { EmptyState } from '../ui/States';
import { toast } from '../ui/Toaster';
import { isOpenTask, type ManagedDevice, type ManagementStatus, type ManagementTask } from './management';

const forbidden = (error: string | undefined) => !!error && /\((401|403)\)/.test(error);

/** Remote management for one computer. Hidden for administrators without a management role. */
export function DeviceManagement({ deviceId, hostname }: { deviceId: string; hostname: string }) {
  const status = useApi<ManagementStatus>('management/status', 15);
  const devices = useApi<ManagedDevice[]>('management/devices', 30);
  const tasks = useApi<ManagementTask[]>(`management/tasks?deviceId=${encodeURIComponent(deviceId)}&limit=10`, 5);
  if (forbidden(status.error) || forbidden(tasks.error)) return null;
  // Never let an unexpected management response break the computer page.
  if (typeof status.data?.executionEnabled !== 'boolean' || !Array.isArray(tasks.data)) return null;

  const managed = Array.isArray(devices.data) ? devices.data.find((d) => d.id === deviceId) : undefined;
  const allowsRefresh = !!managed?.managementCapabilities?.split(',').includes('RefreshInventory');
  const pending = tasks.data.some((t) => t.type === 'RefreshInventory' && isOpenTask(t));
  const reason = !status.data.executionEnabled ? 'Remote management is not active.'
    : !managed ? 'This computer’s agent has not enabled remote management.'
      : !allowsRefresh ? 'This computer’s agent does not allow inventory refresh.'
        : pending ? 'An inventory refresh is already pending.' : null;

  return (
    <Panel title="Remote management" description={managed ? `Agent last checked for tasks ${ago(managed.managementPolledAt)}.` : undefined}>
      <PanelBody className="flex flex-wrap items-center justify-between gap-3">
        <p className="text-sm text-muted">{reason ?? 'Ask the agent to collect hardware and software inventory now. It changes nothing on the computer.'}</p>
        <ConfirmDialog
          trigger={<Button variant="primary" disabled={!!reason}><RefreshCw aria-hidden="true" />Refresh inventory</Button>}
          title={`Refresh inventory on ${hostname}?`}
          description="The agent collects hardware and software inventory and sends it. The task is signed, can run only once, and is recorded in the audit log."
          confirmLabel="Send task"
          onConfirm={async () => { await api.post('management/tasks', { deviceId, type: 'RefreshInventory' }); tasks.reload(); toast.success('Inventory refresh sent'); }}
        />
      </PanelBody>
      {tasks.data.length === 0 ? <EmptyState title="No management tasks for this computer" /> : <TaskTable tasks={tasks.data} reload={tasks.reload} showComputer={false} />}
    </Panel>
  );
}
