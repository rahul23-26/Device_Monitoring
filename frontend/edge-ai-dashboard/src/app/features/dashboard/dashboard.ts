import { ChangeDetectionStrategy, Component, DestroyRef, computed, inject, signal } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { RouterLink } from '@angular/router';
import { Subscription } from 'rxjs';
import { ApiClient, Page } from '../../core/api-client';
import { CampaignDto, DashboardDto, DeviceSummaryDto, NotificationDto } from '../../core/api.models';
import { AuthService } from '../../core/auth.service';
import { Features } from '../../core/features.service';
import { compact, relative } from '../../core/format';
import { LiveService } from '../../core/live.service';
import { Loader } from '../../core/loader';
import { SystemHealth } from '../../core/system-health.service';
import { EnvironmentState } from '../../layout/environment';
import { SEVERITY_ICONS, pageOf } from '../../layout/topbar';
import { LineChart } from '../../shared/charts';
import { RANGES, asCount, asMs, asPercent, finished, latency, problems, times, volume } from '../../shared/telemetry';
import { Kpi, LIST_UI, Meter, Option, Tabs, Tone } from '../../shared/ui';
import { Cell, Cells, Donut, Pipeline, Segment, SplitBar } from '../../shared/widgets';
import { Assistant } from '../assistant/assistant';
import { groupNames, healthyTargets, isRunning, stagesOf } from '../deployments/stages';

const FLEET_LIMIT = 200;
const ATTENTION_LIMIT = 5;
/** More failed inferences than this share need attention. */
const ERROR_LIMIT = 0.05;

const ACTIVITY: Option[] = [{ value: 'volume', label: 'Inferences' }, { value: 'latency', label: 'Latency' }, { value: 'problems', label: 'Errors' }];
const CHARTS: Record<string, { hint: string }> = {
  volume: { hint: 'How many predictions all devices made together.' },
  latency: { hint: 'Time a device needs for one prediction. 95% of all predictions are faster than the 95th percentile.' },
  problems: { hint: 'Share of predictions that failed, and share that reported an anomaly.' },
};

/** Connection of a device as one cell. */
function cellOf(d: DeviceSummaryDto): Cell {
  const states: Record<string, { tone: Tone; icon: string; note: string }> = {
    Online: { tone: 'good', icon: 'wifi', note: 'Online' },
    DeploymentInProgress: { tone: 'info', icon: 'arrow-down', note: 'Online, updating' },
    Offline: { tone: 'critical', icon: 'wifi-off', note: `Offline, last seen ${d.lastSeenAt ? relative(d.lastSeenAt) : 'never'}` },
    Maintenance: { tone: 'warning', icon: 'wrench', note: 'In maintenance' },
    Error: { tone: 'critical', icon: 'x', note: 'Reports an error' },
    Registered: { tone: 'neutral', icon: 'clock', note: 'Waiting for its agent to connect' },
    Provisioning: { tone: 'info', icon: 'dot', note: 'Agent enrolled, connecting' },
    Decommissioned: { tone: 'neutral', icon: 'minus', note: 'Retired' },
  };
  const state = states[d.status] ?? { tone: 'neutral' as Tone, icon: 'minus', note: 'Not connected yet' };
  return { id: d.id, name: d.name, link: `/devices/${d.id}`, ...state };
}

@Component({
  selector: 'app-dashboard',
  imports: [LIST_UI, Kpi, Meter, Tabs, LineChart, Donut, SplitBar, Cells, Pipeline, RouterLink, Assistant],
  template: `
    <app-page-header [heading]="('Welcome back,' | tr) + ' ' + name()" text="Monitor your AI models and connected edge devices.">
      @if (dashboard.data(); as d) {<span class="updated"><i aria-hidden="true"></i>{{ 'Updated' | tr }} {{ d.generatedAt | as: 'time' }}</span>}
      <app-tabs [options]="ranges" [(selected)]="range" (changed)="restart()" />
    </app-page-header>
    @if (dashboard.data(); as d) {
      <div class="stack">
        @if (d.activeDriftAlerts > 0 || pending() > 0) {
          <div class="notices">
            @if (d.activeDriftAlerts > 0) {<a routerLink="/drift" class="warning"><app-icon name="waves" [size]="17" /><span><strong>{{ 'Model inputs are changing' | tr }}</strong> {{ d.activeDriftAlerts }} {{ (d.activeDriftAlerts === 1 ? 'drift alert is open' : 'drift alerts are open') | tr }}</span><b>{{ 'Review Drift' | tr }}<app-icon name="arrow-right" [size]="15" /></b></a>}
            @if (pending() > 0) {<a routerLink="/approvals" class="info"><app-icon name="check-square" [size]="17" /><span><strong>{{ 'Waiting for approval' | tr }}</strong> {{ pending() }} {{ (pending() === 1 ? 'deployment' : 'deployments') | tr }}</span><b>{{ 'Open Approvals' | tr }}<app-icon name="arrow-right" [size]="15" /></b></a>}
          </div>
        }
        @if (d.sources; as s) {
          @if (measured() || s.simulated > 0 || s.unlabelled > 0) {
            <div class="notices">
              <a href="" class="warning" (click)="$event.preventDefault(); toggleMeasured()"><app-icon name="flask" [size]="17" /><span><strong>{{ (measured() ? 'Showing measured data only' : 'These figures include simulated data') | tr }}</strong> {{ s.real | as: 'count' }} {{ 'real' | tr }} · {{ s.simulated | as: 'count' }} {{ 'simulated' | tr }} · {{ s.unlabelled | as: 'count' }} {{ 'of unknown origin' | tr }}</span><b>{{ (measured() ? 'Show All Data' : 'Show Measured Data Only') | tr }}<app-icon name="arrow-right" [size]="15" /></b></a>
            </div>
          }
        }
        <div class="kpis">
          <app-kpi label="Total Devices" icon="cpu" [value]="d.kpis.totalDevices" link="/devices" [note]="d.kpis.offlineDevices ? d.kpis.offlineDevices + ' offline' : 'All reachable'" [tone]="d.kpis.offlineDevices ? 'warning' : 'good'" />
          <app-kpi label="Online Devices" icon="wifi" [value]="d.kpis.onlineDevices" link="/devices" [params]="{ status: 'Online' }" [note]="d.kpis.totalDevices ? ((d.kpis.onlineDevices / d.kpis.totalDevices) * 100).toFixed(0) + '% of the fleet' : 'No devices yet'" />
          <app-kpi label="Registered Models" icon="box" [value]="d.kpis.totalModels" [link]="auth.can('models.read') ? '/models' : ''" [note]="d.kpis.activeModelVersions + (d.kpis.activeModelVersions === 1 ? ' version ready' : ' versions ready')" />
          <app-kpi label="Active Deployments" icon="rocket" [value]="d.kpis.activeDeployments" [link]="auth.can('deployments.read') ? '/rollouts' : ''" [note]="d.kpis.activeDeployments ? 'Rolling out now' : 'Nothing is rolling out'" [tone]="d.kpis.activeDeployments ? 'info' : ''" />
          <app-kpi label="Average Latency" icon="gauge" hint="Average time of one prediction on a device." [value]="split(d.kpis.averageInferenceLatencyMs)" unit="ms" [trend]="averages()" note="Per prediction" />
          <app-kpi label="Model Error Rate" icon="alert-circle" hint="Share of predictions that failed." [value]="(d.kpis.modelErrorRate * 100).toFixed(d.kpis.modelErrorRate < .1 ? 2 : 1)" unit="%" [trend]="errors()" [tone]="d.kpis.modelErrorRate > errorLimit ? 'critical' : 'good'" [note]="d.kpis.modelErrorRate > errorLimit ? 'Above the 5% limit' : 'Within the 5% limit'" />
        </div>
        <div class="split even">
          <section class="card">
            @if (d.trend.length) {
              <app-line-chart [heading]="'Inference Activity'" [hint]="charts[view()].hint" [times]="times()" [series]="series()" [format]="format()" [empties]="simulation() ? 'Waiting for inference activity. Start a simulation to see live metrics.' : 'No inference results yet. Results appear here as soon as a connected device runs a model.'" />
              <div class="under"><app-tabs [options]="views" [(selected)]="view" /><span class="support">{{ d.kpis.totalInferenceRequests | as: 'count' }} {{ 'predictions in this period' | tr }}</span></div>
            } @else {
              <h2>{{ 'Inference Activity' | tr }}</h2>
              @if (simulation()) {
                <app-empty icon="activity" heading="Waiting for inference activity" text="Start a simulation to see live metrics.">@if (auth.can('devices.manage')) {<a class="btn" routerLink="/demo">{{ 'Open Demo Control Center' | tr }}</a>}</app-empty>
              } @else {
                <app-empty icon="activity" heading="No inference results yet" text="Results appear here as soon as a connected device runs a model." />
              }
            }
          </section>
          <section class="card fill">
            <div class="card-head"><h2>{{ 'Device Health' | tr }}</h2><a routerLink="/devices">{{ 'All devices' | tr }}</a></div>
            @if (d.kpis.totalDevices) {<app-donut [segments]="healthSegments()" label="devices" />} @else {<app-empty icon="cpu" heading="No devices registered" text="Add an edge device to start managing your fleet." />}
          </section>
        </div>
        <div class="grid thirds">
          <section class="card">
            <div class="card-head"><h2>{{ 'Device Connectivity' | tr }} <app-hint text="One square for each device. A device without connection keeps working and sends its data later." /></h2><span class="support">{{ d.kpis.onlineDevices + ' of ' + d.kpis.totalDevices + ' online' | tr }}</span></div>
            <div class="connect"><app-split-bar [segments]="links()" />@if (cells().length) {<app-cells [cells]="cells()" [more]="d.kpis.totalDevices - cells().length" />}</div>
          </section>
          @if (auth.can('deployments.read')) {
            <section class="card">
              <div class="card-head"><h2>{{ 'Deployment Success' | tr }}</h2><a routerLink="/deployments">{{ 'All deployments' | tr }}</a></div>
              @if (success() === null) {<app-empty icon="rocket" heading="No finished deployment yet" text="The success rate appears after the first deployment." />}
              @else {<div class="rate"><strong>{{ success() }}<small>%</small></strong><div><p>{{ 'of finished deployments reached every device. Faulty ones were stopped and rolled back.' | tr }}</p></div></div><app-split-bar [segments]="results()" />}
            </section>
          }
          <section class="card">
            <div class="card-head"><h2>{{ 'Edge Efficiency' | tr }} <app-hint text="Devices send summaries instead of all sensor values. This saves network traffic and cost." /></h2><span class="support">{{ d.kpis.resourceUtilization.devicesReporting }} {{ 'devices reporting' | tr }}</span></div>
            <div class="rate"><strong>{{ d.transferSavings.reductionPercent.toFixed(1) }}<small>%</small></strong><div><p>{{ 'less data sent to the platform' | tr }}</p><span class="goal" [class.good]="d.transferSavings.meetsTarget">{{ (d.transferSavings.meetsTarget ? 'Target reached' : 'Below the target') | tr }} ({{ d.transferSavings.targetPercent }}%)</span></div></div>
            <div><app-meter label="Processor" [value]="d.kpis.resourceUtilization.cpuPercent" /><app-meter label="Memory" [value]="d.kpis.resourceUtilization.memoryPercent" /><app-meter label="Disk" [value]="d.kpis.resourceUtilization.diskPercent" /></div>
          </section>
        </div>
        <app-assistant path="briefing" heading="AI Fleet Briefing" action="Brief Me" intro="The assistant reads the last 24 hours of your fleet and tells you what needs attention first." />
        <div class="split">
          <div class="stack">
            @if (auth.can('deployments.read')) {
              <section class="card">
                <div class="card-head"><h2>{{ 'Active Deployments' | tr }}</h2><a routerLink="/rollouts">{{ 'Rollout Monitoring' | tr }}</a></div>
                @if (deployments.data()) {
                  @for (c of running(); track c.id) {
                    <div class="deployment"><div class="row"><a [routerLink]="['/deployments', c.id]">{{ c.name }}</a><app-badge [value]="c.status" /></div><p class="support">{{ c.modelName }} {{ c.version }} → {{ groups(c) }}</p><app-pipeline [stages]="stages(c)" /></div>
                  } @empty {
                    @if (recent().length) {
                      <p class="idle"><app-icon name="check-circle" [size]="17" />{{ 'Nothing is rolling out right now. These were the latest:' | tr }}</p>
                      <ul class="rows">@for (c of recent(); track c.id) {<li><div><a [routerLink]="['/deployments', c.id]">{{ c.name }}</a><small>{{ c.modelName }} {{ c.version }}, {{ healthy(c) + ' of ' + c.targetsTotal + ' devices' | tr }}</small></div><app-badge [value]="c.status" /><time>{{ c.completedAt ?? c.updatedAt | as: 'ago' }}</time></li>}</ul>
                    } @else {
                      <app-empty icon="rocket" heading="No active deployments" text="Create a deployment to get your model running.">@if (auth.can('deployments.manage')) {<a class="btn primary" routerLink="/deployments/new">{{ 'Create Deployment' | tr }}</a>}</app-empty>
                    }
                  }
                } @else {<app-state [loader]="deployments" [lines]="4" />}
              </section>
            }
            <section class="card">
              <div class="card-head"><h2>{{ 'Devices Requiring Attention' | tr }}</h2>@if (attention().length) {<span class="count">{{ attention().length }}</span>}</div>
              @if (fleet.data()) {
                <ul class="rows">
                  @for (a of attention().slice(0, limit); track a.device.id) {
                    <li class="sick"><app-icon [name]="a.icon" [class]="a.tone" [size]="18" /><div><a [routerLink]="['/devices', a.device.id]">{{ a.device.name }}</a><small>{{ a.text | tr }}</small></div></li>
                  } @empty {<li class="fine"><span class="ok"><app-icon name="check" [size]="20" /></span><div><strong>{{ 'All devices are fine' | tr }}</strong><small>{{ 'Nothing needs your attention.' | tr }}</small></div></li>}
                </ul>
                @if (attention().length > limit) {<a class="more" routerLink="/devices">{{ 'Show all' | tr }} {{ attention().length }}</a>}
              } @else {<app-state [loader]="fleet" [lines]="4" />}
            </section>
          </div>
          <section class="card">
            <div class="card-head"><h2>{{ 'Recent Activity' | tr }}</h2><a routerLink="/notifications">{{ 'All activity' | tr }}</a></div>
            @if (activity.data(); as page) {
              @if (page.items.length) {
                <ul class="rows">@for (n of page.items; track n.id) {
                  <li><app-icon [name]="icons[n.severity]" [class]="tones[n.severity]" [size]="18" /><div>@if (target(n); as page) {<a [routerLink]="page">{{ n.title | as: 'plain' }}</a>} @else {<span class="title">{{ n.title | as: 'plain' }}</span>}<small>{{ n.message | as: 'plain' }}</small></div><time>{{ n.createdAt | as: 'ago' }}</time></li>
                }</ul>
              } @else {<app-empty icon="bell" heading="No activity yet" text="Deployments, alerts and device events appear here." />}
            } @else {<app-state [loader]="activity" [lines]="5" />}
          </section>
        </div>
      </div>
    } @else if (dashboard.error()) {
      <div class="card"><app-state [loader]="dashboard" /></div>
    } @else {
      <div class="stack" aria-hidden="true"><div class="kpis">@for (k of [1, 2, 3, 4, 5, 6]; track k) {<div class="kpi skeleton"><span style="width: 60%"></span><span style="width: 40%; height: 28px"></span></div>}</div><div class="split"><div class="card"><app-state [loader]="dashboard" [lines]="7" /></div><div class="card"><app-state [loader]="dashboard" [lines]="7" /></div></div></div>
    }
  `,
  styles: `
    .updated { display: inline-flex; align-items: center; gap: 7px; color: var(--muted); font-size: 12.5px; font-variant-numeric: tabular-nums; white-space: nowrap; }
    .updated i { width: 7px; height: 7px; border-radius: 50%; background: var(--fill-good); }
    .notices { display: grid; gap: 10px; grid-template-columns: repeat(auto-fit, minmax(min(100%, 380px), 1fr)); }
    .notices a { display: flex; align-items: center; gap: 12px; padding: 11px 16px; border-radius: 11px; border: 1px solid; color: var(--text); font-size: 13.5px; }
    .notices a:hover { text-decoration: none; }
    .notices a > span { flex: 1; }
    .notices strong { margin-right: 6px; }
    .notices b { display: inline-flex; align-items: center; gap: 5px; font-weight: 600; white-space: nowrap; }
    .notices .warning { background: var(--warning-soft); border-color: color-mix(in srgb, var(--fill-warning) 34%, transparent); }
    .notices .warning app-icon { color: var(--warning); }
    .notices .info { background: var(--accent-soft); border-color: color-mix(in srgb, var(--accent) 22%, transparent); }
    .notices .info app-icon { color: var(--accent); }
    .under { display: flex; justify-content: space-between; align-items: center; gap: 12px; flex-wrap: wrap; margin-top: 12px; }
    .connect { display: grid; gap: 18px; }
    .rate { display: flex; align-items: center; gap: 18px; margin-bottom: 20px; }
    .rate > strong { font-size: 36px; font-weight: 700; line-height: 1; letter-spacing: -.03em; font-variant-numeric: tabular-nums; }
    .rate small { font-size: 19px; color: var(--muted); margin-left: 2px; }
    .rate p { margin: 0; color: var(--muted); font-size: 13px; max-width: 46ch; }
    .goal { font-size: 12.5px; font-weight: 600; color: var(--warning); }
    .goal.good { color: var(--good); }
    .fill { display: flex; flex-direction: column; }
    .fill app-donut { margin: auto 0; }
    .rows { list-style: none; margin: 0; padding: 0; }
    .rows li { display: flex; align-items: flex-start; gap: 12px; padding: 11px 0; border-top: 1px solid var(--line); }
    .rows li:first-child { border-top: 0; padding-top: 2px; }
    .rows div { flex: 1; min-width: 0; display: grid; }
    .rows a, .rows .title { font-weight: 500; font-size: 13.5px; color: var(--text); overflow-wrap: anywhere; }
    .rows a:hover { color: var(--accent); }
    .rows small { color: var(--muted); display: -webkit-box; -webkit-line-clamp: 2; -webkit-box-orient: vertical; overflow: hidden; }
    .rows time { color: var(--muted); font-size: 12.5px; white-space: nowrap; padding-top: 1px; }
    .rows > li > app-icon { margin-top: 1px; }
    .rows app-icon.warning { color: var(--fill-warning); }
    .rows app-icon.critical { color: var(--fill-critical); }
    .rows app-icon.info { color: var(--accent); }
    .rows .fine { align-items: center; padding: 18px 0; }
    .ok { display: grid; place-items: center; width: 42px; height: 42px; border-radius: 50%; background: var(--good-soft); color: var(--good); flex: none; }
    .count { font-size: 12px; font-weight: 600; padding: 2px 9px; border-radius: 10px; background: var(--warning-soft); color: var(--warning); }
    .more { font-size: 13px; font-weight: 500; }
    .idle { display: flex; align-items: center; gap: 8px; color: var(--muted); font-size: 13px; margin: 0 0 12px; }
    .idle app-icon { color: var(--fill-good); }
    .deployment + .deployment { margin-top: 18px; padding-top: 18px; border-top: 1px solid var(--line); }
    .deployment p { margin: 2px 0 14px; }
    .row { display: flex; justify-content: space-between; gap: 12px; }
    .row a { font-weight: 600; color: var(--text); }
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class Dashboard {
  readonly auth = inject(AuthService);
  readonly features = inject(Features);
  readonly health = inject(SystemHealth);
  private readonly environment = inject(EnvironmentState);
  /** Whether to suggest a simulation: not where it is switched off, and not while real devices are the only ones connected. */
  readonly simulation = computed(() => {
    const e = this.environment.data();
    return !e || (e.simulationAllowed === true && e.mode !== 'Real');
  });
  private readonly api = inject(ApiClient);
  private readonly live = inject(LiveService);
  private readonly destroyRef = inject(DestroyRef);
  private stream?: Subscription;
  readonly ranges = RANGES;
  readonly range = signal('1h');
  readonly views = ACTIVITY;
  readonly view = signal('volume');
  readonly charts = CHARTS;
  readonly errorLimit = ERROR_LIMIT;
  readonly limit = ATTENTION_LIMIT;
  readonly icons = SEVERITY_ICONS;
  readonly tones: Record<string, string> = { Info: 'info', Warning: 'warning', Critical: 'critical' };
  /** Only data of devices with a real source. */
  readonly measured = signal(false);
  readonly dashboard = new Loader(() => this.api.get<DashboardDto>('telemetry/dashboard', this.query()));
  readonly deployments = new Loader(() => this.api.get<Page<CampaignDto>>('deployments', { pageSize: 20, sort: 'startedAt:desc' }));
  readonly activity = new Loader(() => this.api.get<Page<NotificationDto>>('notifications', { pageSize: 5 }));
  readonly approvals = new Loader(() => this.api.get<Page<unknown>>('approvals', { status: 'Pending', pageSize: 1 }));
  readonly fleet = new Loader(() => this.api.get<Page<DeviceSummaryDto>>('devices', { pageSize: FLEET_LIMIT, sort: 'name:asc' }));
  readonly name = computed(() => this.auth.user()?.fullName ?? '');
  readonly pending = computed(() => this.approvals.data()?.totalCount ?? 0);
  readonly times = computed(() => times(this.trend()));
  readonly series = computed(() => ({ volume, latency, problems })[this.view() as 'volume' | 'latency' | 'problems'](this.trend()));
  readonly format = computed(() => ({ volume: asCount, latency: asMs, problems: asPercent })[this.view() as 'volume' | 'latency' | 'problems']);
  readonly averages = computed(() => latency(this.trend())[0].values);
  readonly errors = computed(() => problems(this.trend())[0].values);
  readonly healthSegments = computed<Segment[]>(() => {
    const h = this.dashboard.data()?.devicesByHealth ?? {};
    return [
      { name: 'Healthy', value: h['Healthy'] ?? 0, tone: 'good' },
      { name: 'Degraded', value: h['Degraded'] ?? 0, tone: 'warning' },
      { name: 'Unhealthy', value: h['Unhealthy'] ?? 0, tone: 'critical' },
      { name: 'Unknown', value: h['Unknown'] ?? 0, tone: 'neutral' },
    ];
  });
  readonly links = computed<Segment[]>(() => {
    const k = this.dashboard.data()?.kpis;
    return k ? [{ name: 'Online', value: k.onlineDevices, tone: 'good' }, { name: 'Offline', value: k.offlineDevices, tone: 'critical' }, { name: 'Other', value: Math.max(0, k.totalDevices - k.onlineDevices - k.offlineDevices), tone: 'neutral' }] : [];
  });
  readonly cells = computed(() => (this.fleet.data()?.items ?? []).map(cellOf));
  /** Finished deployments that reached every device, in percent. Null before the first one. */
  readonly success = computed(() => {
    const k = this.dashboard.data()?.kpis;
    const all = k ? k.successfulDeployments + k.failedDeployments : 0;
    return all > 0 ? Math.round((k!.successfulDeployments / all) * 100) : null;
  });
  readonly results = computed<Segment[]>(() => {
    const k = this.dashboard.data()!.kpis;
    return [{ name: 'Successful', value: k.successfulDeployments, tone: 'good' }, { name: 'Stopped or rolled back', value: k.failedDeployments, tone: 'warning' }, { name: 'Active', value: k.activeDeployments, tone: 'info' }];
  });
  readonly running = computed(() => (this.deployments.data()?.items ?? []).filter(isRunning).slice(0, 2));
  readonly recent = computed(() => (this.deployments.data()?.items ?? []).filter((c) => c.startedAt && !isRunning(c)).slice(0, 4));
  readonly attention = computed(() =>
    (this.fleet.data()?.items ?? [])
      .filter((d) => d.status === 'Offline' || d.status === 'Error' || d.health === 'Unhealthy' || d.health === 'Degraded')
      .map((device) => {
        const { status, health } = device;
        if (status === 'Offline') return { device, icon: 'wifi-off', tone: 'critical', rank: 1, text: `Offline since ${device.lastSeenAt ? relative(device.lastSeenAt).replace(' ago', '') : 'the registration'}. Check power and network.` };
        if (status === 'Error' || health === 'Unhealthy') return { device, icon: 'x-circle', tone: 'critical', rank: 0, text: 'Unhealthy. Open the device to see what is wrong.' };
        return { device, icon: 'warning', tone: 'warning', rank: 2, text: 'Works, but with problems. Check errors and load.' };
      })
      .sort((a, b) => a.rank - b.rank),
  );
  private readonly trend = computed(() => finished(this.dashboard.data()?.trend ?? []));
  readonly stages = stagesOf;
  readonly groups = groupNames;
  readonly healthy = healthyTargets;
  readonly target = pageOf;
  readonly split = (ms: number): string => asMs(ms).replace(' ms', '');

  constructor() {
    this.restart();
    this.activity.load().every(30);
    if (this.auth.can('devices.read')) this.fleet.load().every(15);
    if (this.auth.can('deployments.read')) {
      this.deployments.load().every(5);
      if (this.features.on('approval')) this.approvals.load().every(30);
    }
  }

  toggleMeasured(): void {
    this.measured.update((m) => !m);
    this.restart();
  }

  private query(): Record<string, string> {
    return this.measured() ? { range: this.range(), source: 'real' } : { range: this.range() };
  }

  restart(): void {
    this.dashboard.load();
    this.stream?.unsubscribe();
    this.stream = this.live
      .events<DashboardDto>('telemetry/stream', ['dashboard'], this.query())
      .pipe(takeUntilDestroyed(this.destroyRef))
      .subscribe((e) => {
        this.dashboard.data.set(e.data);
        if (!this.measured()) this.health.use(e.data); // the health indicator judges the whole fleet
      });
  }
}
