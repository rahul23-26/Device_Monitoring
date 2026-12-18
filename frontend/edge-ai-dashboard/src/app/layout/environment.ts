import { HttpErrorResponse } from '@angular/common/http';
import { ChangeDetectionStrategy, Component, Injectable, computed, inject, signal } from '@angular/core';
import { RouterLink } from '@angular/router';
import { ApiClient } from '../core/api-client';
import { SystemHealth } from '../core/system-health.service';
import { EnvironmentDto } from '../core/api.models';
import { AsPipe } from '../core/format';
import { TranslatePipe } from '../core/preferences.service';
import { Icon } from '../shared/icons';
import { Dropdown } from './topbar';

export type EnvironmentTone = 'good' | 'warning' | 'critical' | 'neutral';

export interface EnvironmentView {
  label: string;
  tone: EnvironmentTone;
  text: string;
}

const REFRESH_MS = 15_000;
const devices = (count: number): string => `${count} ${count === 1 ? 'device' : 'devices'}`;

/**
 * What the figures on the screens are made of, in one label. Null: the platform does not offer the answer
 * (an older version), so nothing is shown instead of a guess.
 */
export function environmentView(e: EnvironmentDto | null, reachable: boolean): EnvironmentView | null {
  if (!reachable) return { label: 'PLATFORM NOT REACHABLE', tone: 'critical', text: 'The figures on this page may be out of date. Trying again.' };
  if (!e) return null;
  if (!e.database.connected) return { label: 'DATABASE DISCONNECTED', tone: 'critical', text: 'Nothing can be read or saved until the database is back. No stored or made-up figures are shown in its place.' };
  const d = e.devices;
  switch (e.mode) {
    case 'Real':
      return { label: 'REAL ENVIRONMENT', tone: 'good', text: d?.realOnline === 1 ? '1 device connected. It sends measured data.' : `${d?.realOnline ?? 0} devices connected. All of them send measured data.` };
    case 'Simulation':
      return { label: 'SIMULATION MODE', tone: 'warning', text: d?.simulatedOnline === 1 ? '1 device connected. It generates its data or runs with a fault switch on.' : `${d?.simulatedOnline ?? 0} devices connected. All of them generate their data or run with a fault switch on.` };
    case 'Mixed':
      return { label: 'REAL AND SIMULATED DATA', tone: 'warning', text: `${d?.realOnline ?? 0} real, ${d?.simulatedOnline ?? 0} simulated, ${d?.unknownOnline ?? 0} unknown. Figures over all devices mix both.` };
    case 'NoDevices':
      return { label: 'NO DEVICE CONNECTED', tone: 'neutral', text: (d?.total ?? 0) === 0 ? 'No device is registered yet.' : `None of the ${devices(d?.total ?? 0)} is connected now.` };
    default:
      return { label: 'DATA SOURCE UNKNOWN', tone: 'warning', text: 'The connected devices run an agent that does not report where its data comes from.' };
  }
}

/** Asks the platform what is connected: database, broker, and devices with real or generated data. */
@Injectable({ providedIn: 'root' })
export class EnvironmentState {
  private readonly api = inject(ApiClient);
  private readonly health = inject(SystemHealth);
  private timer?: ReturnType<typeof setInterval>;
  readonly data = signal<EnvironmentDto | null>(null);
  readonly reachable = signal(true);
  readonly view = computed(() => environmentView(this.data(), this.reachable()));

  start(): void {
    if (!this.timer) {
      this.load();
      this.timer = setInterval(() => !document.hidden && this.load(), REFRESH_MS);
    }
  }

  stop(): void {
    clearInterval(this.timer);
    this.timer = undefined;
  }

  load(): void {
    this.api.get<EnvironmentDto>('system/environment').subscribe({
      next: (e) => {
        this.data.set(e);
        this.reachable.set(true);
        this.health.reportDatabase(e.database.connected);
      },
      error: (error: unknown) => {
        const status = error instanceof HttpErrorResponse ? error.status : 0;
        if (status === 404) {
          // A platform without this answer: no indicator, and no further questions.
          this.data.set(null);
          this.reachable.set(true);
          this.health.reportDatabase(null);
          this.stop();
        } else if (status === 0 || status >= 500) {
          this.reachable.set(false);
        }
      },
    });
  }
}

/** REAL ENVIRONMENT, SIMULATION MODE or DATABASE DISCONNECTED in the top bar of every page, with the facts behind it. */
@Component({
  selector: 'app-environment',
  imports: [Dropdown, Icon, RouterLink, TranslatePipe, AsPipe],
  template: `
    @if (state.view(); as v) {
      <app-dropdown [label]="v.label" kind="state" [tone]="v.tone" [wide]="true">
        <div class="panel-head"><strong>{{ 'Environment' | tr }}</strong></div>
        <p class="what">{{ v.text | tr }}</p>
        @if (state.data(); as e) {
          <div class="item fact"><app-icon [class]="e.database.connected ? 'good' : 'critical'" name="database" /><span><strong>{{ 'Database' | tr }}</strong>
            <small>@if (e.database.connected) {{{ 'Connected' | tr }} · {{ e.database.server }} · {{ e.database.name }} · {{ e.database.latencyMs }} ms} @else {{{ 'Not reachable' | tr }}}</small></span></div>
          <div class="item fact"><app-icon [class]="!e.broker.enabled ? 'neutral' : e.broker.connected ? 'good' : 'critical'" name="radio" /><span><strong>{{ 'Message Broker (MQTT)' | tr }}</strong>
            <small>@if (!e.broker.enabled) {{{ 'Not used. Devices report over HTTPS.' | tr }}} @else if (e.broker.connected) {{{ 'Connected since' | tr }} {{ e.broker.since | as: 'ago' }}} @else {{{ 'Not connected. Devices report over HTTPS meanwhile.' | tr }}}</small></span></div>
          @if (e.devices; as d) {
            <a class="item" routerLink="/devices"><app-icon [class]="d.online ? 'good' : 'neutral'" name="cpu" /><span><strong>{{ (d.online > 0 ? 'Device Connected' : 'No Device Connected') | tr }}</strong>
              <small>{{ d.online }} {{ 'of' | tr }} {{ d.total }} {{ 'online' | tr }} · {{ d.realOnline }} {{ 'real' | tr }} · {{ d.simulatedOnline }} {{ 'simulated' | tr }}@if (d.unknownOnline) { · {{ d.unknownOnline }} {{ 'unknown' | tr }}}</small></span></a>
            <div class="item fact"><app-icon class="neutral" name="heart-pulse" /><span><strong>{{ 'Last Heartbeat' | tr }}</strong><small>{{ d.lastHeartbeatAt | as: 'ago' }}</small></span></div>
          }
          @if (e.simulationAllowed === true || e.simulationAllowed === false) {<div class="item fact"><app-icon [class]="e.simulationAllowed ? 'warning' : 'good'" name="flask" /><span><strong>{{ 'Simulation' | tr }}</strong>
            <small>{{ (e.simulationAllowed ? 'Allowed. Simulated devices are marked on every page.' : 'Not allowed. Generated data is refused.') | tr }}</small></span></div>}
        }
      </app-dropdown>
    }
  `,
  styles: `
    .what { margin: 4px 10px 8px; color: var(--muted); font-size: 13px; max-width: 46ch; }
    .fact { cursor: default; }
    .fact:hover { background: none; }
    .item small { white-space: normal; }
    .item app-icon.good { color: var(--fill-good); } .item app-icon.warning { color: var(--fill-warning); } .item app-icon.critical { color: var(--fill-critical); } .item app-icon.neutral { color: var(--fill-neutral); }
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class EnvironmentIndicator {
  readonly state = inject(EnvironmentState);
}
