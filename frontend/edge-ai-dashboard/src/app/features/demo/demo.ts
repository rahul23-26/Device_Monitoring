import { ChangeDetectionStrategy, Component, DestroyRef, computed, inject, signal } from '@angular/core';
import { RouterLink } from '@angular/router';
import { forkJoin, of, switchMap } from 'rxjs';
import { ApiClient, Page } from '../../core/api-client';
import { CampaignDto, DeviceDetailDto, DeviceSummaryDto, ModelVersionDto, SimulationSwitches } from '../../core/api.models';
import { AuthService } from '../../core/auth.service';
import { EnvironmentState } from '../../layout/environment';
import { Loader } from '../../core/loader';
import { Feedback } from '../../shared/dialogs';
import { LIST_UI, Tabs } from '../../shared/ui';
import { NO_SIMULATION } from '../devices/device-detail';

type Kind = 'offline' | 'drift' | 'errors' | 'anomalies' | 'load';

interface Scenario {
  kind: Kind;
  icon: string;
  title: string;
  text: string;
  /** What the audience should look at, and where. */
  watch: string;
  link: string;
  page: string;
  short: string;
  /** The simulated part works only with simulated sensors. */
  simulatedOnly?: boolean;
  switches: (strong: boolean) => Partial<SimulationSwitches>;
}

const OFFLINE_SECONDS = { light: 60, strong: 180 };
/** The processor load ends by itself, because it slows down everything else on that computer. */
const LOAD_SECONDS = 60;
/** Simulation settings are read from this many devices; a demonstration fleet is smaller. */
const DETAIL_LIMIT = 60;

const SCENARIOS: Scenario[] = [
  { kind: 'offline', icon: 'wifi-off', title: 'Network Loss', text: 'Devices lose their connection, keep working, and send all stored results when they are back.', watch: 'The device turns offline and then catches up. No result is lost.', link: '/devices', page: 'Device Fleet', short: 'Offline', switches: (strong) => ({ disconnected: true, disconnectSeconds: strong ? OFFLINE_SECONDS.strong : OFFLINE_SECONDS.light }) },
  { kind: 'drift', icon: 'waves', title: 'Changing Inputs', text: 'Sensor values move away from the training data, as with a worn or wrongly calibrated sensor.', watch: 'The drift score rises within a few minutes, and an alert appears.', link: '/drift', page: 'Drift Detection', short: 'Inputs changing', simulatedOnly: true, switches: (strong) => ({ featureDrift: strong ? 0.8 : 0.2 }) },
  { kind: 'errors', icon: 'alert-circle', title: 'Failing Predictions', text: 'A share of all predictions fails on the chosen devices.', watch: 'The inference error rate rises above its limit, and the devices become unhealthy.', link: '/telemetry', page: 'Inference Monitoring', short: 'Failing', switches: (strong) => ({ inferenceErrorRate: strong ? 0.4 : 0.1 }) },
  { kind: 'anomalies', icon: 'eye', title: 'Machine Fault', text: 'The machine behaves abnormally, for example a damaged bearing. The AI model should notice it.', watch: 'The model reports anomalies, and a person can judge them.', link: '/reviews', page: 'Anomaly Review', short: 'Machine fault', simulatedOnly: true, switches: (strong) => ({ anomalyRate: strong ? 0.6 : 0.2 }) },
  { kind: 'load', icon: 'cpu', title: 'Processor Overload', text: 'The processor of one device is fully loaded for 60 seconds.', watch: 'Processor use rises to 100%, and predictions become slower.', link: '/devices', page: 'Device Fleet', short: 'Overloaded', switches: () => ({ cpuSpike: true }) },
];

const PATH = [
  { icon: 'package', title: 'Upload and Sign a Model', text: 'Show the file check, the signature and its verification.', link: '/models/upload', permission: 'models.manage' },
  { icon: 'rocket', title: 'Deploy It Step by Step', text: 'Compatibility check, 10% canary, health check, then all devices.', link: '/deployments/new', permission: 'deployments.manage' },
  { icon: 'radio', title: 'Follow the Rollout Live', text: 'Every device reports its progress in real time.', link: '/rollouts', permission: 'deployments.read' },
  { icon: 'undo', title: 'Let a Faulty Version Fail', text: 'The platform stops it at the canary and restores the previous version by itself.', link: '/deployments/new', permission: 'deployments.manage' },
  { icon: 'logs', title: 'Prove Every Step', text: 'The audit logs show who did what, and when.', link: '/audit', permission: 'audit.read' },
];

/** What is switched on at a device, from its stored settings and from the one-time actions of this page. */
export function activeKinds(s: SimulationSwitches | null | undefined): Kind[] {
  return s ? [...(s.disconnected ? ['offline' as const] : []), ...(s.featureDrift > 0 ? ['drift' as const] : []), ...(s.inferenceErrorRate > 0 ? ['errors' as const] : []), ...(s.anomalyRate > 0 ? ['anomalies' as const] : []), ...(s.cpuSpike ? ['load' as const] : [])] : [];
}

@Component({
  selector: 'app-demo',
  imports: [LIST_UI, Tabs, RouterLink],
  template: `
    <app-page-header heading="Demo Control Center" text="Show how the platform reacts when something goes wrong. Choose devices, start a situation, and watch.">
      <button type="button" class="btn" [class.primary]="active().length" [disabled]="busy() || !active().length" (click)="reset()"><app-icon name="undo" [size]="16" />{{ 'Return Everything to Normal' | tr }}</button>
    </app-page-header>
    <div class="stack">
      @if (environment.data(); as e) {
        @if (e.simulationAllowed === false) {
          <section class="banner critical" role="status">
            <span class="banner-icon"><app-icon name="flask" [size]="20" /></span>
            <div><h2>{{ 'Simulation is switched off on this platform' | tr }}</h2><p>{{ 'The platform runs in real operating mode. It refuses to start a situation and does not accept generated data. An administrator can change this in Settings (simulation.allowed).' | tr }}</p></div>
          </section>
        } @else if (e.simulationAllowed && !active().length) {
          <p class="support">{{ 'Situations started here are test faults, not real events. A device with a situation running is marked on every page, and its results count as simulated.' | tr }}</p>
        }
      }
      @if (active().length) {
        <section class="banner warning" role="status">
          <span class="banner-icon"><app-icon name="flask" [size]="20" /></span>
          <div><h2>{{ 'A simulation is running' | tr }}</h2><ul class="running">@for (a of active(); track a.id) {<li><strong>{{ a.name }}</strong>@for (k of a.kinds; track k) {<span class="chip"><app-icon [name]="scenario(k).icon" [size]="12" />{{ scenario(k).short | tr }}</span>}<button type="button" class="btn link small" [disabled]="busy()" (click)="stop([a.id])">{{ 'Stop' | tr }}</button></li>}</ul></div>
        </section>
      }
      <section class="card">
        <div class="card-head"><h2><span class="n">1</span>{{ 'Choose Devices' | tr }}</h2><div class="actions"><span class="support">{{ chosen().length + ' of ' + devices().length + ' chosen' | tr }}</span><button type="button" class="btn small" (click)="all()">{{ (chosen().length === devices().length ? 'Choose None' : 'Choose All') | tr }}</button></div></div>
        @if (fleet.data()) {
          @if (devices().length) {
            <div class="devices">@for (d of devices(); track d.id) {
              <button type="button" [attr.aria-pressed]="chosen().includes(d.id)" [class.on]="chosen().includes(d.id)" (click)="toggle(d.id)"><i [class]="d.status === 'Offline' || d.status === 'Error' ? 'critical' : d.status === 'Maintenance' ? 'warning' : 'good'" aria-hidden="true"></i><span><strong>{{ d.name }}</strong><small>{{ d.status | as: 'label' }}{{ real().has(d.id) ? ', ' + ('real sensors' | tr) : '' }}</small></span>@if (chosen().includes(d.id)) {<app-icon name="check" [size]="15" />}</button>
            }</div>
          } @else {<app-empty icon="cpu" heading="No devices registered" text="Add an edge device to start managing your fleet."><a class="btn primary" routerLink="/devices/add">{{ 'Add Device' | tr }}</a></app-empty>}
        } @else {<app-state [loader]="fleet" [lines]="3" />}
      </section>
      <section>
        <div class="part"><h2><span class="n">2</span>{{ 'Start a Situation' | tr }}</h2><span class="strength">{{ 'Strength' | tr }} <app-tabs [options]="[{ value: 'light', label: 'Light' }, { value: 'strong', label: 'Strong' }]" [(selected)]="strength" /></span></div>
        <div class="scenarios">
          @for (s of scenarios; track s.kind) {
            <article class="card">
              <span class="tile"><app-icon [name]="s.icon" [size]="20" /></span>
              <h3>{{ s.title | tr }}</h3>
              <p>{{ s.text | tr }}</p>
              <p class="watch"><app-icon name="eye" [size]="14" /><span>{{ s.watch | tr }}</span></p>
              @if (s.simulatedOnly && realChosen()) {<p class="note"><app-icon name="info" [size]="14" /><span>{{ 'Devices with real sensors ignore this.' | tr }}</span></p>}
              <footer><button type="button" class="btn primary" [disabled]="busy() || !chosen().length" (click)="start(s)"><app-icon name="play" [size]="14" />{{ 'Start' | tr }}</button><a class="btn" [routerLink]="watchLink(s)">{{ s.page | tr }}</a></footer>
            </article>
          }
          <article class="card">
            <span class="tile"><app-icon name="undo" [size]="20" /></span>
            <h3>{{ 'Faulty Model Update' | tr }}</h3>
            <p>{{ 'A version with a fault is deployed. Only the first 10% of the devices ever receive it.' | tr }}</p>
            <p class="watch"><app-icon name="eye" [size]="14" /><span>{{ 'The health check fails, and the previous version is restored automatically.' | tr }}</span></p>
            <footer>@if (auth.can('deployments.manage')) {<a class="btn primary" routerLink="/deployments/new" [queryParams]="faulty() ? { version: faulty() } : {}"><app-icon name="rocket" [size]="14" />{{ 'Deploy It' | tr }}</a>}<a class="btn" routerLink="/deployments/rollbacks">{{ 'Rollback History' | tr }}</a></footer>
          </article>
        </div>
      </section>
      <section class="card">
        <h2>{{ 'Suggested Demonstration' | tr }}</h2>
        <ol class="path">@for (p of path(); track p.title; let i = $index) {<li><span class="n">{{ i + 1 }}</span><app-icon [name]="p.icon" [size]="18" /><div><strong>{{ p.title | tr }}</strong><small>{{ p.text | tr }}</small></div><a class="btn small" [routerLink]="p.link" [attr.aria-label]="('Open' | tr) + ': ' + (p.title | tr)">{{ 'Open' | tr }}<app-icon name="arrow-right" [size]="13" /></a></li>}</ol>
      </section>
    </div>
  `,
  styles: `
    .n { display: inline-grid; place-items: center; width: 24px; height: 24px; border-radius: 50%; background: var(--accent-soft); color: var(--accent); font-size: 12.5px; font-weight: 600; flex: none; }
    .running { list-style: none; margin: 8px 0 0; padding: 0; display: grid; gap: 6px; }
    .running li { display: flex; align-items: center; gap: 10px; flex-wrap: wrap; font-size: 13.5px; }
    .running .chip { background: var(--surface); }
    .devices { display: grid; gap: 8px; grid-template-columns: repeat(auto-fill, minmax(min(100%, 205px), 1fr)); max-height: 280px; overflow: auto; }
    .devices button { display: flex; align-items: center; gap: 10px; padding: 10px 12px; border: 1px solid var(--line); border-radius: 10px; background: var(--surface); color: var(--text); font: inherit; text-align: left; cursor: pointer; transition: border-color .14s, background .14s; }
    .devices button:hover { border-color: var(--accent); }
    .devices button.on { border-color: var(--accent); background: color-mix(in srgb, var(--accent-soft) 60%, var(--surface)); }
    .devices button > app-icon { color: var(--accent); }
    .devices span { flex: 1; min-width: 0; display: grid; }
    .devices strong { font-size: 13.5px; font-weight: 500; overflow: hidden; text-overflow: ellipsis; white-space: nowrap; }
    .devices small { color: var(--muted); }
    .devices i { width: 8px; height: 8px; border-radius: 50%; background: var(--fill-good); flex: none; }
    .devices i.critical { background: var(--fill-critical); }
    .devices i.warning { background: var(--fill-warning); }
    .part { display: flex; justify-content: space-between; align-items: center; gap: 12px; flex-wrap: wrap; margin-bottom: 14px; }
    .part h2, .card-head h2 { display: flex; align-items: center; gap: 10px; font-size: 16px; }
    .strength { display: inline-flex; align-items: center; gap: 10px; color: var(--muted); font-size: 13px; }
    .scenarios { display: grid; gap: 18px; grid-template-columns: repeat(auto-fill, minmax(min(100%, 320px), 1fr)); }
    article { display: flex; flex-direction: column; }
    .tile { display: grid; place-items: center; width: 42px; height: 42px; border-radius: 12px; background: var(--indigo-soft); color: var(--indigo); margin-bottom: 14px; }
    article h3 { font-size: 15px; margin: 0 0 4px; }
    article p { margin: 0 0 12px; color: var(--muted); font-size: 13.5px; }
    .watch, .note { display: flex; gap: 8px; font-size: 13px; }
    .watch { color: var(--text); }
    .watch app-icon, .note app-icon { margin-top: 2px; color: var(--accent); }
    article footer { display: flex; gap: 8px; flex-wrap: wrap; margin-top: auto; padding-top: 6px; }
    .path { list-style: none; margin: 0; padding: 0; }
    .path li { display: flex; align-items: center; gap: 14px; padding: 12px 0; border-top: 1px solid var(--line); }
    .path li:first-child { border: 0; padding-top: 0; }
    .path li:last-child { padding-bottom: 0; }
    .path li > app-icon { color: var(--muted); }
    .path div { flex: 1; min-width: 0; }
    .path strong { display: block; font-size: 13.5px; }
    .path small { color: var(--muted); }
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class Demo {
  readonly auth = inject(AuthService);
  readonly environment = inject(EnvironmentState);
  private readonly api = inject(ApiClient);
  private readonly feedback = inject(Feedback);
  readonly scenarios = SCENARIOS;
  readonly path = computed(() => PATH.filter((p) => this.auth.can(p.permission)));
  readonly strength = signal('strong');
  readonly busy = signal(false);
  readonly fleet = new Loader(() => this.api.get<Page<DeviceSummaryDto>>('devices', { pageSize: 200, sort: 'name:asc' })).load().every(5);
  readonly devices = computed(() => this.fleet.data()?.items ?? []);
  private readonly picked = signal<string[] | null>(null);
  /** The first connected device until the presenter chooses. */
  readonly chosen = computed(() => this.picked() ?? this.devices().filter((d) => d.status === 'Online').slice(0, 1).map((d) => d.id));
  private readonly details = new Loader(() => this.fleetDetails());
  readonly real = computed(() => new Set((this.details.data() ?? []).filter((d) => d.configuration.sensorSource !== 'simulated').map((d) => d.id)));
  readonly realChosen = computed(() => this.chosen().some((id) => this.real().has(id)));
  /** Network loss and processor load are one-time actions; the platform does not store them. They end at this time. */
  private readonly oneTime = signal<Map<string, Partial<Record<'offline' | 'load', number>>>>(new Map());
  private readonly now = signal(Date.now());
  readonly active = computed(() =>
    (this.details.data() ?? [])
      .map((d) => ({ id: d.id, name: d.name, kinds: activeKinds(this.current(d)) }))
      .filter((a) => a.kinds.length > 0),
  );
  private readonly deployments = new Loader(() => this.api.get<Page<CampaignDto>>('deployments', { status: 'RolledBack', pageSize: 1, sort: 'startedAt:desc' }).pipe(switchMap((p) => (p.items[0] ? this.api.get<ModelVersionDto[]>(`models/${p.items[0].modelId}/versions`).pipe(switchMap((versions) => of(versions.find((v) => v.id === p.items[0].modelVersionId && v.status === 'Released')?.id ?? ''))) : of('')))));
  /** A released version that has already failed once, so that the presenter need not search for it. */
  readonly faulty = computed(() => this.deployments.data() ?? '');

  constructor() {
    this.details.load();
    if (this.auth.can('deployments.read') && this.auth.can('models.read')) this.deployments.load();
    const timer = setInterval(() => this.now.set(Date.now()), 1000);
    inject(DestroyRef).onDestroy(() => clearInterval(timer));
  }

  scenario = (kind: Kind): Scenario => SCENARIOS.find((s) => s.kind === kind)!;
  watchLink = (s: Scenario): string => (s.link === '/devices' && this.chosen().length === 1 ? `/devices/${this.chosen()[0]}` : s.link);

  toggle(id: string): void {
    const list = this.chosen();
    this.picked.set(list.includes(id) ? list.filter((x) => x !== id) : [...list, id]);
  }

  all(): void {
    this.picked.set(this.chosen().length === this.devices().length ? [] : this.devices().map((d) => d.id));
  }

  async start(s: Scenario): Promise<void> {
    // The load uses every processor core of the computer the device runs on, so one device is enough.
    const ids = s.kind === 'load' ? this.chosen().slice(0, 1) : this.chosen();
    if (s.kind === 'load' && (await this.feedback.confirm({ title: 'Overload the Processor', text: `Every processor core of the computer behind ${this.nameOf(ids[0])} is fully used for ${LOAD_SECONDS} seconds. Simulated devices share one computer, so all of them become slower.`, confirm: 'Start' })) === null) return;
    const strong = this.strength() === 'strong';
    this.send(ids, s.switches(strong), s.kind === 'offline' ? `${this.count(ids)} will be offline for ${strong ? OFFLINE_SECONDS.strong : OFFLINE_SECONDS.light} seconds` : `${s.title}: started on ${this.count(ids)}`, () => {
      const seconds = s.kind === 'offline' ? (strong ? OFFLINE_SECONDS.strong : OFFLINE_SECONDS.light) : s.kind === 'load' ? LOAD_SECONDS : 0;
      if (seconds) this.remember(ids, s.kind as 'offline' | 'load', Date.now() + seconds * 1000);
      if (s.kind === 'load') setTimeout(() => this.oneTime().get(ids[0])?.load && this.send(ids, { cpuSpike: false }, 'The processor load has ended', () => this.remember(ids, 'load', 0)), LOAD_SECONDS * 1000);
    });
  }

  stop(ids: string[]): void {
    this.send(ids, NO_SIMULATION, 'Back to normal', () => this.oneTime.update((m) => new Map([...m].filter(([id]) => !ids.includes(id)))));
  }

  reset(): void {
    this.stop(this.active().map((a) => a.id));
  }

  private nameOf = (id: string): string => this.devices().find((d) => d.id === id)?.name ?? '';
  private count = (ids: string[]): string => (ids.length === 1 ? this.nameOf(ids[0]) : `${ids.length} devices`);

  /** The stored switches of a device together with the one-time actions that are still running. */
  private current(d: DeviceDetailDto): SimulationSwitches {
    const until = this.oneTime().get(d.id);
    return { ...NO_SIMULATION, ...d.configuration.simulation, disconnected: (until?.offline ?? 0) > this.now(), cpuSpike: (until?.load ?? 0) > this.now() };
  }

  private remember(ids: string[], kind: 'offline' | 'load', until: number): void {
    this.oneTime.update((m) => new Map([...m, ...ids.map((id) => [id, { ...m.get(id), [kind]: until }] as const)]));
  }

  private fleetDetails() {
    return this.api.get<Page<DeviceSummaryDto>>('devices', { pageSize: DETAIL_LIMIT, sort: 'name:asc' }).pipe(switchMap((p) => (p.items.length ? forkJoin(p.items.map((d) => this.api.get<DeviceDetailDto>(`devices/${d.id}`))) : of([]))));
  }

  /** Reads the settings of each device again, changes only the simulation and sends them back. */
  private send(ids: string[], change: Partial<SimulationSwitches>, message: string, then: () => void): void {
    if (!ids.length) return;
    this.busy.set(true);
    forkJoin(ids.map((id) => this.api.get<DeviceDetailDto>(`devices/${id}`).pipe(switchMap((d) => this.api.put(`devices/${id}/configuration`, { ...d.configuration, simulation: { ...this.current(d), ...change } }))))).subscribe({
      next: () => {
        this.busy.set(false);
        then();
        this.feedback.done(message);
        this.details.load();
      },
      error: (e) => {
        this.busy.set(false);
        this.feedback.failed(e);
        this.details.load();
      },
    });
  }
}
