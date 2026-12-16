import { AppWindow, Laptop, Monitor, Server } from 'lucide-react';
import { useState } from 'react';
import { resolveDeviceIllustration, resolveOperatingSystem, resolveSoftwareIcon } from '../features/iconRegistry';

export function SoftwareIcon({ name, publisher, size = 26 }: { name: string; publisher?: string | null; size?: number }) {
  const src = resolveSoftwareIcon(name, publisher);
  const [failedSrc, setFailedSrc] = useState<string | null>(null);
  if (!src || src === failedSrc) return <span className={size > 32 ? 'inline-grid size-11 shrink-0 place-items-center rounded bg-primary-soft text-primary' : 'inline-grid size-7 shrink-0 place-items-center rounded bg-primary-soft text-primary'} aria-hidden="true"><AppWindow className={size > 32 ? 'size-7' : 'size-4'} /></span>;
  return <img src={src} alt="" aria-hidden="true" width={size} height={size} className="shrink-0 object-contain" onError={() => setFailedSrc(src)} />;
}

export function OperatingSystemIcon({ name, version }: { name?: string | null; version?: string | null }) {
  const kind = resolveOperatingSystem(name, version);
  return <span aria-hidden="true" className="inline-flex h-6 min-w-6 shrink-0 items-center justify-center rounded bg-primary-soft px-1 text-[0.6rem] font-semibold text-primary">{kind === 'windows-11' ? '11' : kind === 'windows-10' ? '10' : kind === 'windows-server' ? 'S' : <Monitor size={14} />}</span>;
}

export function DeviceIllustration({ model }: { model?: string | null }) {
  const kind = resolveDeviceIllustration(model);
  const Icon = kind === 'laptop' ? Laptop : kind === 'server' ? Server : Monitor;
  return <span aria-hidden="true" className="grid size-14 shrink-0 place-items-center rounded-lg border border-line bg-primary-soft text-primary sm:size-16"><Icon className="size-8" strokeWidth={1.5} /></span>;
}
