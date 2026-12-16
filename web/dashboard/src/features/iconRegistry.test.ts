import { describe, expect, it } from 'vitest';
import { normalizeSoftwareName, resolveDeviceIllustration, resolveOperatingSystem, resolveSoftwareIcon } from './iconRegistry';

describe('local inventory icon matching', () => {
  it('normalizes versions, casing and architecture suffixes without inventing asset paths', () => {
    expect(normalizeSoftwareName('  ONLYOFFICE 9.4.0 (x86) ')).toBe('onlyoffice 9.4.0 x86');
    expect(resolveSoftwareIcon('Google Chrome 128.0 (64-bit)', 'Google LLC')).toBe('/icons/software/googlechrome.svg');
    expect(resolveSoftwareIcon('ONLYOFFICE 9.4.0 (x86)', 'ONLYOFFICE')).toBe('/icons/software/onlyoffice.svg');
    expect(resolveSoftwareIcon('Lenovo Vantage Service', 'Lenovo')).toBe('/icons/software/lenovo.svg');
    expect(resolveSoftwareIcon('../../unknown')).toBeNull();
  });
  it('avoids unrelated apps and conflicting publishers', () => {
    expect(resolveSoftwareIcon('Google Chrome Remote Desktop', 'Google LLC')).toBeNull();
    expect(resolveSoftwareIcon('Zoom Player', 'Another Company')).toBeNull();
    expect(resolveSoftwareIcon('Google Chrome', 'Unrelated Publisher')).toBeNull();
    expect(resolveSoftwareIcon('WinRAR 7.23 (64-bit)')).toBeNull();
  });
  it('labels only reported operating systems and recognizable device families', () => {
    expect(resolveOperatingSystem('Microsoft Windows 11 Pro', '25H2')).toBe('windows-11');
    expect(resolveOperatingSystem('Windows Server 2022')).toBe('windows-server');
    expect(resolveOperatingSystem('Windows 10 Enterprise')).toBe('windows-10');
    expect(resolveOperatingSystem(null)).toBe('unknown');
    expect(resolveDeviceIllustration('ThinkPad T14')).toBe('laptop');
    expect(resolveDeviceIllustration('PowerEdge R740')).toBe('server');
    expect(resolveDeviceIllustration('unknown model')).toBe('generic');
  });
});
