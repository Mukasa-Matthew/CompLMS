import { describe, expect, it } from 'vitest';
import type { EnrollmentCode } from '../../api';
import { auditLabel, codeStatus } from './labels';

const code = (c: Partial<EnrollmentCode>): EnrollmentCode => ({
  id: '1', label: 'Lab', hint: 'abcd', createdAt: '2026-12-01T00:00:00Z', createdBy: 'admin', expiresAt: null, revokedAt: null, useCount: 0, maxUses: null, lastUsedAt: null, active: true, ...c,
});

describe('codeStatus', () => {
  const now = new Date('2026-12-11T00:00:00Z');
  it('is active while usable', () => expect(codeStatus(code({}), now)).toEqual(['Active', 'success']));
  it('says revoked before anything else', () => expect(codeStatus(code({ active: false, revokedAt: '2026-12-02T00:00:00Z', expiresAt: '2026-12-03T00:00:00Z' }), now)).toEqual(['Revoked', 'neutral']));
  it('says used up when the computer limit is reached', () => expect(codeStatus(code({ active: false, useCount: 5, maxUses: 5 }), now)).toEqual(['Used up', 'neutral']));
  it('says expired after its end date', () => expect(codeStatus(code({ active: false, expiresAt: '2026-12-10T00:00:00Z' }), now)).toEqual(['Expired', 'neutral']));
});

describe('auditLabel', () => {
  it('words known actions plainly', () => {
    expect(auditLabel('admin.password-changed')).toBe('Changed password');
    expect(auditLabel('device.re-enrollment-approved')).toBe('Approved a new key');
    expect(auditLabel('management.task.completed')).toBe('Computer reported a task result');
    expect(auditLabel('catalog.artifact.uploaded')).toBe('Uploaded an installer');
  });
  it('shows unknown actions as they are', () => expect(auditLabel('device.something-new')).toBe('device.something-new'));
});
