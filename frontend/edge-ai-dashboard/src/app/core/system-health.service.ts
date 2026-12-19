import { Injectable, computed, inject, signal } from '@angular/core';
import { ApiClient } from './api-client';
import { DashboardDto } from './api.models';
import { AuthService } from './auth.service';

export type HealthLevel = 'good' | 'warning' | 'critical';

export interface HealthCheck {
  name: string;
  level: HealthLevel;
  text: string;
  link: string;
}

const REFRESH_MS = 30_000;
const RANK: Record<HealthLevel, number> = { good: 0, warning: 1, critical: 2 };
const SUMMARY: Record<HealthLevel, string> = { good: 'All systems healthy', warning: 'Needs attention', critical: 'Action required' };
const many = (count: number, one: string, more: string): string => `${count} ${count === 1 ? one : more}`;

/** The checks behind the health indicator, from the figures of the overview. */
export function healthChecks(d: DashboardDto | null, reachable: boolean, database: boolean | null = null): HealthCheck[] {
  // Without the database the figures below would be the last ones received, not the present state.
  if (reachable && database === false) return [{ name: 'Database', level: 'critical', text: 'Not reachable. Nothing can be read or saved.', link: '/' }];
  const list: HealthCheck[] = [{ name: 'Platform', level: reachable ? 'good' : 'critical', text: reachable ? 'Connected' : 'Not reachable. Trying again.', link: '/' }];
  if (!d || !reachable) return list;
  const { offlineDevices: offline, totalDevices: total, modelErrorRate } = d.kpis;
  const sick = d.devicesByHealth['Unhealthy'] ?? 0;
  list.push({
    name: 'Edge Devices',
    level: sick > 0 ? 'critical' : offline > 0 ? 'warning' : 'good',
    text: total === 0 ? 'No devices registered yet' : sick > 0 ? many(sick, 'device is unhealthy', 'devices are unhealthy') : offline > 0 ? many(offline, 'device is offline', 'devices are offline') : 'All devices online',
    link: '/devices',
  });
  list.push({ name: 'AI Models', level: modelErrorRate > 0.1 ? 'critical' : modelErrorRate > 0.05 ? 'warning' : 'good', text: `${(modelErrorRate * 100).toFixed(1)}% inference error rate`, link: '/telemetry' });
  list.push({ name: 'Model Inputs', level: d.activeDriftAlerts > 0 ? 'warning' : 'good', text: d.activeDriftAlerts > 0 ? many(d.activeDriftAlerts, 'drift alert is open', 'drift alerts are open') : 'Within expected ranges', link: '/drift' });
  return list;
}

/** One answer to "is everything all right?", shown in the top bar of every page. */
@Injectable({ providedIn: 'root' })
export class SystemHealth {
  private readonly api = inject(ApiClient);
  private readonly auth = inject(AuthService);
  private readonly dashboard = signal<DashboardDto | null>(null);
  private readonly reachable = signal(true);
  private timer?: ReturnType<typeof setInterval>;
  private readonly database = signal<boolean | null>(null);
  readonly checks = computed(() => healthChecks(this.dashboard(), this.reachable(), this.database()));
  readonly level = computed<HealthLevel>(() => this.checks().reduce<HealthLevel>((worst, c) => (RANK[c.level] > RANK[worst] ? c.level : worst), 'good'));
  readonly summary = computed(() => SUMMARY[this.level()]);

  /** Figures another page has just received. */
  use(dashboard: DashboardDto): void {
    this.dashboard.set(dashboard);
    this.reachable.set(true);
  }

  /** What the platform measured about its database; null when it does not say. */
  reportDatabase(connected: boolean | null): void {
    this.database.set(connected);
  }

  start(): void {
    if (!this.timer && this.auth.can('telemetry.read')) {
      this.load();
      this.timer = setInterval(() => !document.hidden && this.load(), REFRESH_MS);
    }
  }

  stop(): void {
    clearInterval(this.timer);
    this.timer = undefined;
  }

  private load(): void {
    this.api.get<DashboardDto>('telemetry/dashboard', { range: '1h' }).subscribe({ next: (d) => this.use(d), error: () => this.reachable.set(false) });
  }
}
