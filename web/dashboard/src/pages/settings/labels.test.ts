import { describe, expect, it } from 'vitest';
import type { EnrollmentCode } from '../../api';
import { auditLabel, codeStatus, expiresIn } from './labels';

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

describe('expiresIn', () => {
  const at = new Date('2026-12-16T12:00:00Z');
  const plus = (days: number) => new Date(at.getTime() + days * 86_400_000).toISOString();
  it('is empty without an expiry or once passed', () => {
    expect(expiresIn(null, at)).toBeNull();
    expect(expiresIn(plus(-1), at)).toBeNull();
  });
  it('counts days and flags the last week', () => {
    expect(expiresIn(plus(1), at)).toEqual({ text: 'tomorrow', soon: true });
    expect(expiresIn(plus(7), at)).toEqual({ text: 'in 7 days', soon: true });
    expect(expiresIn(plus(30), at)).toEqual({ text: 'in 30 days', soon: false });
  });
  it('uses months and years for longer periods', () => {
    expect(expiresIn(plus(120), at)?.text).toBe('in 4 months');
    expect(expiresIn(plus(359), at)?.text).toBe('in 1 year');
  });
});
