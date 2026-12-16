import type { EnrollmentCode } from '../../api';
import type { Tone } from '../../ui/Badge';

/** Why a code can or cannot enrol new computers, in the order that matters most. */
export function codeStatus(code: EnrollmentCode, now = new Date()): [string, Tone] {
  if (code.revokedAt) return ['Revoked', 'neutral'];
  if (code.maxUses !== null && code.useCount >= code.maxUses) return ['Used up', 'neutral'];
  if (code.expiresAt && new Date(code.expiresAt) <= now) return ['Expired', 'neutral'];
  return code.active ? ['Active', 'success'] : ['Inactive', 'neutral'];
}

/** "in 3 days", "in 12 months", "today", or null once passed or when there is no expiry. */
export function expiresIn(expiresAt: string | null, now = new Date()): { text: string; soon: boolean } | null {
  if (!expiresAt) return null;
  const days = Math.ceil((new Date(expiresAt).getTime() - now.getTime()) / 86_400_000);
  if (days <= 0) return null;
  const soon = days <= 7;
  if (days === 1) return { text: 'tomorrow', soon };
  if (days < 45) return { text: `in ${days} days`, soon };
  const months = Math.round(days / 30.4);
  return { text: months >= 12 && months < 18 ? 'in 1 year' : months >= 18 ? `in ${Math.round(months / 12)} years` : `in ${months} months`, soon };
}

const auditLabels: Record<string, string> = {
  'admin.created': 'Added an administrator',
  'admin.deleted': 'Removed an administrator',
  'admin.login': 'Signed in',
  'admin.login-failed': 'Failed sign-in',
  'admin.password-changed': 'Changed password',
  'device.deleted': 'Deleted a computer',
  'device.enrolled': 'Computer enrolled',
  'device.re-enrolled': 'Computer received a new key',
  'device.re-enrollment-approved': 'Approved a new key',
  'device.re-enrollment-requested': 'Computer asked for a new key',
  'device.updated': 'Changed lab or notes',
  'device.blocked': 'Blocked a computer',
  'device.unblocked': 'Unblocked a computer',
  'enrollment-code.created': 'Created an enrollment code',
  'enrollment-code.revoked': 'Revoked an enrollment code',
  'group.scan-setting': 'Changed a lab scan interval',
  'catalog.artifact.uploaded': 'Uploaded an installer',
  'catalog.artifact.analyzed': 'Installer analyzed',
  'management.activated': 'Activated remote management',
  'management.recovery.started': 'Started management recovery',
  'management.key.created': 'Created a task signing key',
  'management.key.activated': 'Activated a task signing key',
  'management.key.retired': 'Retired a task signing key',
  'management.key.revoked': 'Revoked a task signing key',
  'management.role.bootstrap': 'Provisioned the first management administrator',
  'management.role.granted': 'Granted a management role',
  'management.role.revoked': 'Revoked a management role',
  'management.task.created': 'Sent a management task',
  'management.task.leased': 'Computer received a task',
  'management.task.completed': 'Computer reported a task result',
  'management.task.canceled': 'Canceled a management task',
  'management.task.review-closed': 'Closed a task review',
};

export function auditLabel(action: string): string {
  return auditLabels[action] ?? action;
}
