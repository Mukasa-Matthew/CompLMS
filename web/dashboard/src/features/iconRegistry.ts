/** Only fixed, locally bundled asset paths may be returned for agent-provided names. */
const softwareIcons = [
  { slug: 'googlechrome', name: /^(?:google )?chrome(?:$|\s+(?:\d|x64|x86|64\s*bit|32\s*bit))/, publishers: /google/ },
  { slug: 'firefox', name: /^(?:mozilla )?firefox(?:\s|$)/, publishers: /mozilla/ },
  { slug: 'vlcmediaplayer', name: /^vlc(?: media player)?(?:\s|$)/, publishers: /videolan/ },
  { slug: 'libreoffice', name: /^libreoffice(?:\s|$)/, publishers: /document foundation|libreoffice/ },
  { slug: 'onlyoffice', name: /^onlyoffice(?:\s|$)/, publishers: /onlyoffice|ascensio/ },
  { slug: 'rustdesk', name: /^rustdesk(?:\s|$)/, publishers: /rustdesk/ },
  { slug: 'anydesk', name: /^anydesk(?:\s|$)/, publishers: /anydesk/ },
  { slug: 'teamviewer', name: /^teamviewer(?:\s|$)/, publishers: /teamviewer/ },
  { slug: 'zoom', name: /^zoom(?:$|\s+(?:workplace|meetings?|\d))/, publishers: /zoom/ },
  { slug: 'python', name: /^python(?:\s|$)/, publishers: /python|software foundation/ },
  { slug: 'nodedotjs', name: /^node\.?js(?:\s|$)/, publishers: /node|openjs/ },
  { slug: 'docker', name: /^docker(?: desktop)?(?:\s|$)/, publishers: /docker/ },
  { slug: 'notepadplusplus', name: /^notepad\+\+(?:\s|$)/, publishers: /notepad|don ho/ },
  { slug: 'virtualbox', name: /^(?:oracle )?(?:vm )?virtualbox(?:\s|$)/, publishers: /oracle/ },
  { slug: 'vmware', name: /^vmware(?:\s|$)/, publishers: /vmware|broadcom/ },
  { slug: 'cisco', name: /^(?:cisco )?packet tracer(?:\s|$)/, publishers: /cisco/ },
  { slug: 'lenovo', name: /^lenovo vantage(?: service)?(?:\s|$)/, publishers: /lenovo/ },
] as const;

export function normalizeSoftwareName(name: string): string {
  return name.toLowerCase().normalize('NFKC').replace(/[®™]/g, '').replace(/[()_-]/g, ' ').replaceAll('[', ' ').replaceAll(']', ' ').replace(/\s+/g, ' ').trim();
}

export function resolveSoftwareIcon(name: string, publisher?: string | null): string | null {
  const normalized = normalizeSoftwareName(name);
  const maker = publisher?.toLowerCase().trim();
  const match = softwareIcons.find((icon) => icon.name.test(normalized) && (!maker || icon.publishers.test(maker)));
  return match ? `/icons/software/${match.slug}.svg` : null;
}

export type OperatingSystemKind = 'windows-11' | 'windows-10' | 'windows-server' | 'windows' | 'unknown';
export function resolveOperatingSystem(name?: string | null, version?: string | null): OperatingSystemKind {
  const value = `${name ?? ''} ${version ?? ''}`.toLowerCase();
  if (!/\bwindows\b/.test(value)) return 'unknown';
  if (/\bserver\b/.test(value)) return 'windows-server';
  if (/\bwindows\s+11\b/.test(value)) return 'windows-11';
  if (/\bwindows\s+10\b/.test(value)) return 'windows-10';
  return 'windows';
}

export type DeviceKind = 'laptop' | 'desktop' | 'server' | 'generic';
export function resolveDeviceIllustration(model?: string | null): DeviceKind {
  const value = model?.toLowerCase().trim() ?? '';
  if (/\b(thinkpad|latitude|elitebook|probook|macbook)\b/.test(value)) return 'laptop';
  if (/\b(poweredge|proliant|thinksystem)\b/.test(value)) return 'server';
  if (/\b(thinkcentre|optiplex|elitedesk|prodesk)\b/.test(value)) return 'desktop';
  return 'generic';
}
