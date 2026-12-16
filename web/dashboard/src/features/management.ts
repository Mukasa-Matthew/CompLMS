import type { Tone } from '../ui/Badge';

export type ManagementStatus = {
  executionEnabled: boolean;
  dispatchConfigured: boolean;
  status: 'Active' | 'RecoveryRequired' | 'RollbackDetected';
  generation: string | null;
  recoveryRequired: boolean;
  recoveryStartedAt: string | null;
  activatedAt: string | null;
  activeKeyId: string | null;
  activeKeyUsable: boolean;
  blockers: string[];
  enabledTaskTypes: string[];
  awaitingWindowsVerification?: string[];
  privilegedExecutionEnabled: boolean;
  epoch?: number;
  trustSequence?: number;
  rollbackDetectedAt?: string | null;
  anchorStatus?: 'Available' | 'Mismatch' | 'Unavailable' | 'NotConfigured' | 'InvalidResponse';
};

export type SigningKey = {
  keyId: string;
  state: 'Pending' | 'Active' | 'Retired' | 'Revoked';
  createdAt: string;
  createdBy: string;
  activatedAt: string | null;
  retiredAt: string | null;
  revokedAt: string | null;
  publicKey: string;
};

export type ManagementTask = {
  id: string;
  deviceId: string;
  hostname: string | null;
  type: string;
  state: string;
  createdAt: string;
  createdBy: string;
  expiresAt: string;
  updatedAt: string | null;
  leasedAt: string | null;
  startedAt: string | null;
  completedAt: string | null;
  progressPercent: number | null;
  progressMessage: string | null;
  outcome: string | null;
  resultCode: string | null;
  resultDetail: string | null;
  signingKeyId: string | null;
};

export type ManagedDevice = {
  id: string;
  hostname: string;
  location: string | null;
  managementPolledAt: string | null;
  managementProtocol: number | null;
  managementCapabilities: string | null;
  isBlocked: boolean;
};

export const taskTypeLabel: Record<string, string> = {
  RefreshInventory: 'Refresh inventory',
  RestartDevice: 'Restart',
  ShutdownDevice: 'Shut down',
  SleepDevice: 'Sleep',
  LockWorkstation: 'Lock',
  WakeOnLanRelay: 'Wake up (relayed)',
};

/** Operations offered to administrators, mapped to the task type each one creates. */
export const operations = [
  { key: 'RestartDevice', taskType: 'RestartDevice', label: 'Restart', verb: 'restart', usesDelay: true, protectsUsers: true },
  { key: 'ShutdownDevice', taskType: 'ShutdownDevice', label: 'Shut down', verb: 'shut down', usesDelay: true, protectsUsers: true },
  { key: 'SleepDevice', taskType: 'SleepDevice', label: 'Sleep', verb: 'put to sleep', usesDelay: false, protectsUsers: true },
  { key: 'LockWorkstation', taskType: 'LockWorkstation', label: 'Lock', verb: 'lock', usesDelay: false, protectsUsers: false },
  { key: 'WakeOnLan', taskType: 'WakeOnLanRelay', label: 'Wake up', verb: 'wake up', usesDelay: false, protectsUsers: false },
] as const;
export type Operation = (typeof operations)[number];

export type OperationTarget = { deviceId: string; hostname: string; status: 'Queued' | 'Skipped'; taskId: string | null; reason: string | null };
export type OperationResult = { batchId: string; operation: string; targets: OperationTarget[] };

export const taskStateLabel: Record<string, [string, Tone]> = {
  Queued: ['Waiting for computer', 'neutral'],
  Leased: ['Delivered', 'info'],
  Running: ['Running', 'info'],
  Succeeded: ['Succeeded', 'success'],
  Failed: ['Failed', 'danger'],
  Canceled: ['Canceled', 'neutral'],
  Expired: ['Expired', 'neutral'],
  NeedsReview: ['Needs review', 'warning'],
  Skipped: ['Skipped', 'neutral'],
};

export const keyStateTone: Record<SigningKey['state'], Tone> = { Pending: 'neutral', Active: 'success', Retired: 'neutral', Revoked: 'danger' };

export const shortKey = (keyId: string | null) => (keyId ? `${keyId.slice(0, 8)}…${keyId.slice(-4)}` : '—');

export const isOpenTask = (task: ManagementTask) => ['Queued', 'Leased', 'Running'].includes(task.state);
