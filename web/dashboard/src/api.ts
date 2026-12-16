export type DeviceStatus = 'online' | 'degraded' | 'offline' | 'blocked';

export interface DeviceRow {
  id: string;
  hostname: string;
  status: DeviceStatus;
  location: string | null;
  manufacturer: string | null;
  model: string | null;
  serialNumber: string | null;
  osName: string | null;
  osVersion: string | null;
  cpuName: string | null;
  memoryTotalBytes: number | null;
  ipAddress: string | null;
  diskHealth: string | null;
  cpuPercent: number | null;
  memoryPercent: number | null;
  maxDiskUsagePercent: number | null;
  lastSeenAt: string | null;
  lastHeartbeatAt: string | null;
  agentVersion: string;
  statusReasons: string[];
  pendingQueueItems: number;
  clockSkewSeconds: number | null;
  /** Set while the computer waits for an administrator to approve a new key. */
  reEnrollmentRequestedAt: string | null;
  /** Address the latest request came from. */
  reEnrollmentRequestedFromIp: string | null;
  /** Set after an administrator approved, until the computer reconnects or the approval lapses. */
  reEnrollmentApprovedUntil: string | null;
}

export interface ChangeRow {
  id: number;
  deviceId: string;
  hostname: string;
  location: string | null;
  detectedAt: string;
  category: string;
  changeType: string;
  subject: string;
  previousValue: string | null;
  currentValue: string | null;
  summary: string;
}

export interface Overview {
  total: number;
  online: number;
  degraded: number;
  offline: number;
  blocked: number;
  diskWarnings: number;
  lowDiskSpace: number;
  locations: { location: string; total: number; online: number }[];
  attention: DeviceRow[];
  /** Computers waiting for an administrator to approve a new key. */
  reEnrollmentRequests: DeviceRow[];
  recentChanges: ChangeRow[];
}

/** One page of the computer list (GET devices?limit=…). */
export interface DevicePage {
  rows: DeviceRow[];
  total: number;
}

export interface CollectionIssue {
  component: string;
  message: string;
}

/** Hardware section exactly as the agent reports it (see agent/docs/telemetry.md). */
export interface Hardware {
  computer?: {
    hostname?: string;
    domainOrWorkgroup?: string | null;
    partOfDomain?: boolean | null;
    manufacturer?: string | null;
    model?: string | null;
    systemFamily?: string | null;
    serialNumber?: string | null;
    biosManufacturer?: string | null;
    biosVersion?: string | null;
    biosReleaseDate?: string | null;
    architecture?: string;
    systemType?: string | null;
  } | null;
  operatingSystem?: {
    name?: string;
    edition?: string | null;
    version?: string | null;
    displayVersion?: string | null;
    buildNumber?: string | null;
    updateBuildRevision?: number | null;
    installDateUtc?: string | null;
    lastBootUtc?: string | null;
    uptimeSeconds?: number;
  } | null;
  processor?: {
    name?: string | null;
    manufacturer?: string | null;
    socketCount?: number | null;
    physicalCores?: number | null;
    logicalProcessors?: number;
    maxClockSpeedMhz?: number | null;
  } | null;
  memory?: {
    totalBytes?: number | null;
    installedBytes?: number | null;
    modules?: {
      slot?: string | null;
      bankLabel?: string | null;
      capacityBytes?: number | null;
      manufacturer?: string | null;
      partNumber?: string | null;
      speedMhz?: number | null;
      configuredSpeedMhz?: number | null;
      memoryType?: string | null;
    }[];
  } | null;
  storage?: {
    volumes?: { name: string; label?: string | null; fileSystem?: string | null; totalBytes: number; freeBytes: number; usagePercent?: number | null }[];
    physicalDisks?: {
      model?: string | null;
      serialNumber?: string | null;
      sizeBytes?: number | null;
      mediaType?: string | null;
      busType?: string | null;
      healthStatus?: string | null;
      operationalStatus?: string | null;
    }[];
  } | null;
  network?: {
    adapters?: {
      name: string;
      description?: string | null;
      interfaceType?: string;
      status?: string;
      macAddress?: string | null;
      speedMbps?: number | null;
      isVirtual?: boolean;
      isPrimary?: boolean;
      dhcpEnabled?: boolean | null;
      ipv4Addresses?: { address: string; prefixLength: number }[];
      gateways?: string[];
      dnsServers?: string[];
    }[];
  } | null;
}

export interface DeviceDetail {
  device: DeviceRow;
  notes: string | null;
  installationId: string;
  previousInstallationId: string | null;
  enrolledAt: string;
  credentialIssuedAt: string;
  lastIpAddress: string | null;
  uptimeSeconds: number | null;
  logicalProcessors: number | null;
  primaryMacAddress: string | null;
  softwareCount: number | null;
  lastTelemetryAt: string | null;
  hardware: { collectedAt: string; receivedAt: string; data: Hardware; issues: CollectionIssue[] } | null;
  softwareCollectedAt: string | null;
  softwareIssues: CollectionIssue[] | null;
}

export interface Application {
  name: string;
  version?: string | null;
  publisher?: string | null;
  installDate?: string | null;
  scope?: string;
  architecture?: string | null;
  estimatedSizeBytes?: number | null;
}

export interface TelemetryPoint {
  timestamp: string;
  cpu: number | null;
  memory: number | null;
  disk: number | null;
}

export interface SoftwareSummary {
  name: string;
  publisher: string | null;
  version: string | null;
  deviceCount: number;
}

export interface EnrollmentCode {
  id: string;
  label: string;
  hint: string;
  createdAt: string;
  createdBy: string;
  expiresAt: string | null;
  revokedAt: string | null;
  useCount: number;
  maxUses: number | null;
  lastUsedAt: string | null;
  active: boolean;
}

export interface AdminUser {
  id: string;
  username: string;
  createdAt: string;
  lastLoginAt: string | null;
}

export interface AuditEntry {
  id: number;
  at: string;
  actor: string;
  action: string;
  target: string | null;
  detail: string | null;
}

export class ApiError extends Error {
  constructor(public readonly status: number, message: string) {
    super(message);
  }
}

let onUnauthorized: () => void = () => {};

export function setUnauthorizedHandler(handler: () => void) {
  onUnauthorized = handler;
}

async function request<T>(method: string, path: string, body?: unknown): Promise<T> {
  const headers: Record<string, string> = { Accept: 'application/json' };
  if (method !== 'GET') {
    // Required by the server on every state-changing request (cross-site request protection).
    headers['X-LabMonitor-Request'] = '1';
  }
  if (body !== undefined) {
    headers['Content-Type'] = 'application/json';
  }

  const response = await fetch(`/api/ui/${path}`, {
    method,
    headers,
    credentials: 'same-origin',
    body: body === undefined ? undefined : JSON.stringify(body),
  });

  if (response.status === 401 && path !== 'auth/login') {
    onUnauthorized();
  }

  if (!response.ok) {
    let message = `Request failed (${response.status})`;
    try {
      const problem = (await response.json()) as { error?: string };
      if (problem.error) {
        message = problem.error;
      }
    } catch {
      // Not JSON; keep the generic message.
    }
    throw new ApiError(response.status, message);
  }

  return response.status === 204 ? (undefined as T) : ((await response.json()) as T);
}

export const api = {
  get: <T>(path: string) => request<T>('GET', path),
  post: <T>(path: string, body?: unknown) => request<T>('POST', path, body ?? {}),
  patch: <T>(path: string, body: unknown) => request<T>('PATCH', path, body),
  put: <T>(path: string, body: unknown) => request<T>('PUT', path, body),
  del: <T>(path: string) => request<T>('DELETE', path),
};
