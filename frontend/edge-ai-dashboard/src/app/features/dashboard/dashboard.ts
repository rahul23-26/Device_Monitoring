import { ChangeDetectionStrategy, Component, DestroyRef, computed, inject, signal } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { RouterLink } from '@angular/router';
import { Subscription } from 'rxjs';
import { ApiClient, Page } from '../../core/api-client';
import { CampaignDto, DashboardDto, NotificationDto } from '../../core/api.models';
import { AuthService } from '../../core/auth.service';
import { Features } from '../../core/features.service';
import { AsPipe } from '../../core/format';
import { LiveService } from '../../core/live.service';
import { Loader } from '../../core/loader';
import { Preferences, TranslatePipe } from '../../core/preferences.service';
import { LineChart } from '../../shared/charts';
import { Icon } from '../../shared/icons';
import { RANGES, asCount, asMs, asPercent, finished, latency, problems, times, volume } from '../../shared/telemetry';
import { Badge, Empty, Kpi, Meter, PageHeader, State, Tabs } from '../../shared/ui';
import { Donut, Segment } from '../../shared/widgets';
import { healthyTargets } from '../deployments/campaign-list';
import { Assistant } from '../assistant/assistant';

const PAGES: Record<string, string> = { Device: '/devices', DeploymentCampaign: '/deployments', Model: '/models' };

@Component({
  selector: 'app-dashboard',
  imports: [PageHeader, Kpi, Meter, Tabs, State, Empty, Badge, LineChart, Donut, Icon, RouterLink, AsPipe, TranslatePipe, Assistant],
  template: `
    <app-page-header heading="Dashboard" text="State of the fleet and its models, updated every 5 seconds.">
      @if (auth.can('models.manage')) {<a class="btn" routerLink="/models/upload"><app-icon name="upload" [size]="16" />{{ 'Upload version' | tr }}</a>}
      @if (auth.can('deployments.manage')) {<a class="btn primary" routerLink="/deployments/new"><app-icon name="rocket" [size]="16" />{{ 'New campaign' | tr }}</a>}
      <app-tabs [options]="ranges" [(selected)]="range" (changed)="restart()" />
    </app-page-header>
    @if (dashboard.data(); as d) {
      <div class="stack">
        <div class="stats">
          <a class="stat good" routerLink="/devices" [queryParams]="{ status: 'Online' }"><app-icon name="check-circle" [size]="22" /><div><strong>{{ d.kpis.onlineDevices }}</strong><span>{{ 'Online' | tr }}</span></div></a>
          <a class="stat" [class.critical]="d.kpis.offlineDevices > 0" routerLink="/devices" [queryParams]="{ status: 'Offline' }"><app-icon name="power" [size]="22" /><div><strong>{{ d.kpis.offlineDevices }}</strong><span>{{ 'Offline' | tr }}</span></div></a>
          <a class="stat" [class.warning]="health(d, 'Degraded') > 0" routerLink="/devices" [queryParams]="{ health: 'Degraded' }"><app-icon name="warning" [size]="22" /><div><strong>{{ health(d, 'Degraded') }}</strong><span>{{ 'Degraded' | tr }}</span></div></a>
          <a class="stat" [class.critical]="health(d, 'Unhealthy') > 0" routerLink="/devices" [queryParams]="{ health: 'Unhealthy' }"><app-icon name="x-circle" [size]="22" /><div><strong>{{ health(d, 'Unhealthy') }}</strong><span>{{ 'Unhealthy' | tr }}</span></div></a>
          <a class="stat" [class.warning]="d.activeDriftAlerts > 0" routerLink="/drift"><app-icon name="trending-up" [size]="22" /><div><strong>{{ d.activeDriftAlerts }}</strong><span>{{ 'Drift alerts' | tr }}</span></div></a>
          @if (auth.can('deployments.read')) {
            <a class="stat" [class.info]="d.kpis.activeDeployments > 0" routerLink="/deployments"><app-icon name="rocket" [size]="22" /><div><strong>{{ d.kpis.activeDeployments }}</strong><span>{{ 'Active rollouts' | tr }}</span></div></a>
            @if (features.on('approval')) {
              <a class="stat" [class.info]="pending() > 0" routerLink="/approvals"><app-icon name="check-square" [size]="22" /><div><strong>{{ pending() }}</strong><span>{{ 'Pending approvals' | tr }}</span></div></a>
            }
          }
        </div>
        <app-assistant path="briefing" heading="Fleet briefing" action="Brief me" intro="The assistant reads the last 24 hours of the fleet, the alerts, drift and campaigns, and says what needs attention first." />
        <div class="kpis">
          <app-kpi label="Total devices" [value]="d.kpis.totalDevices" icon="cpu" [note]="share(d)" />
          <app-kpi label="Total models" [value]="d.kpis.totalModels" icon="box" />
          <app-kpi label="Active model versions" [value]="d.kpis.activeModelVersions" icon="tag" note="Released for deployment" />
          <app-kpi label="Successful deployments" [value]="d.kpis.successfulDeployments" icon="check-circle" tone="good" />
          <app-kpi label="Failed deployments" [value]="d.kpis.failedDeployments" icon="x-circle" [tone]="d.kpis.failedDeployments > 0 ? 'critical' : ''" note="Including rolled back" />
          <app-kpi label="Average latency" [value]="d.kpis.averageInferenceLatencyMs | as: 'ms'" icon="gauge" />
          <app-kpi label="Inference requests" [value]="d.kpis.totalInferenceRequests | as: 'count'" icon="zap" />
          <app-kpi label="Model error rate" [value]="d.kpis.modelErrorRate | as: 'percent'" icon="percent" [tone]="d.kpis.modelErrorRate > 0.05 ? 'attention' : ''" />
          <app-kpi label="Data transfer saved" [value]="d.transferSavings.reductionPercent.toFixed(1) + '%'" icon="cloud" [tone]="d.transferSavings.meetsTarget ? 'good' : 'warning'" [note]="('Target' | tr) + ' ' + d.transferSavings.targetPercent + '%'" />
        </div>
        <div class="grid thirds">
          <section class="card">
            <div class="card-head"><h2>{{ 'Device health' | tr }}</h2><a routerLink="/devices">{{ 'Inventory' | tr }}</a></div>
            <app-donut [segments]="healthSegments()" label="devices" />
          </section>
          @if (auth.can('deployments.read')) {
            <section class="card">
              <div class="card-head"><h2>{{ 'Deployments' | tr }}</h2><a routerLink="/deployments">{{ 'All campaigns' | tr }}</a></div>
              <app-donut [segments]="deploymentSegments()" label="campaigns" />
            </section>
          }
          <section class="card">
            <div class="card-head"><h2>{{ 'Resource use' | tr }}</h2><span class="muted">{{ d.kpis.resourceUtilization.devicesReporting }} {{ 'device(s) reporting' | tr }}</span></div>
            <app-meter label="Processor" [value]="d.kpis.resourceUtilization.cpuPercent" />
            <app-meter label="Memory" [value]="d.kpis.resourceUtilization.memoryPercent" />
            <app-meter label="Disk" [value]="d.kpis.resourceUtilization.diskPercent" />
          </section>
        </div>
        <div class="grid">
          <section class="card"><app-line-chart heading="Inference latency" [times]="times()" [series]="latency()" [format]="ms" /></section>
          <section class="card"><app-line-chart heading="Inference requests per interval" [times]="times()" [series]="volume()" [format]="count" /></section>
          <section class="card"><app-line-chart heading="Errors and anomalies, share of requests" [times]="times()" [series]="problems()" [format]="percent" /></section>
          <section class="card">
            <div class="card-head"><h2>{{ 'Recent alerts' | tr }}</h2><a routerLink="/notifications">{{ 'All notifications' | tr }}</a></div>
            @if (alerts.data(); as page) {
              <ul class="alerts">
                @for (n of page.items; track n.id) {
                  <li [class.unread]="!n.isRead">
                    <app-badge [value]="n.severity" />
                    <div><a [routerLink]="target(n)">{{ n.title }}</a><small class="muted">{{ n.message }}</small></div>
                    <span class="muted nowrap">{{ n.createdAt | as: 'ago' }}</span>
                  </li>
                } @empty {<li class="muted">{{ 'No alerts. Everything is running as expected.' | tr }}</li>}
              </ul>
            } @else {<app-state [loader]="alerts" [lines]="4" />}
          </section>
        </div>
        @if (auth.can('deployments.read')) {
          <section class="card">
            <div class="card-head"><h2>{{ 'Latest campaigns' | tr }}</h2><a routerLink="/deployments">{{ 'All campaigns' | tr }}</a></div>
            @if (campaigns.data(); as page) {
              @if (page.items.length) {
                <div class="table-wrap">
                  <table>
                    <thead><tr><th>Campaign</th><th>Model version</th><th>Status</th><th>Progress</th><th>Started</th></tr></thead>
                    <tbody>
                      @for (c of page.items; track c.id) {
                        <tr>
                          <td><a [routerLink]="['/deployments', c.id]">{{ c.name }}</a><small>{{ groupNames(c) }}</small></td>
                          <td>{{ c.modelName }} {{ c.version }}</td>
                          <td><app-badge [value]="c.status" /></td>
                          <td class="progress"><div class="track"><span [class]="c.status === 'Successful' ? 'done' : ''" [style.width.%]="progress(c)"></span></div><small>{{ healthy(c) }} of {{ c.targetsTotal }} devices</small></td>
                          <td class="nowrap">{{ c.startedAt | as: 'ago' }}</td>
                        </tr>
                      }
                    </tbody>
                  </table>
                </div>
              } @else {
                <app-empty heading="No campaigns yet" text="Release a model version, then create a campaign to send it to devices.">
                  @if (auth.can('deployments.manage')) {<a class="btn primary" routerLink="/deployments/new">{{ 'New campaign' | tr }}</a>}
                </app-empty>
              }
            } @else {
              <app-state [loader]="campaigns" [lines]="3" />
            }
          </section>
        }
      </div>
    } @else {
      <div class="card"><app-state [loader]="dashboard" [lines]="9" /></div>
    }
  `,
  styles: `
    .alerts { list-style: none; margin: 0; padding: 0; display: grid; gap: 2px; }
    .alerts li { display: grid; grid-template-columns: auto 1fr auto; gap: 12px; align-items: start; padding: 8px 6px; border-radius: 6px; border-bottom: 1px solid var(--line); }
    .alerts li:last-child { border-bottom: 0; }
    .alerts li.unread { background: color-mix(in srgb, var(--accent-soft) 45%, transparent); }
    .alerts li div { display: grid; min-width: 0; }
    .alerts small { overflow: hidden; text-overflow: ellipsis; white-space: nowrap; }
    .progress { min-width: 150px; }
    .progress .track { margin-top: 6px; }
    .progress .track .done { background: var(--fill-good); }
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class Dashboard {
  readonly auth = inject(AuthService);
  readonly features = inject(Features);
  private readonly api = inject(ApiClient);
  private readonly live = inject(LiveService);
  private readonly destroyRef = inject(DestroyRef);
  private readonly prefs = inject(Preferences);
  private stream?: Subscription;
  readonly ranges = RANGES;
  readonly range = signal('1h');
  readonly dashboard = new Loader(() => this.api.get<DashboardDto>('telemetry/dashboard', { range: this.range() }));
  readonly campaigns = new Loader(() => this.api.get<Page<CampaignDto>>('deployments', { pageSize: 6 }));
  readonly alerts = new Loader(() => this.api.get<Page<NotificationDto>>('notifications', { pageSize: 5 }));
  readonly approvals = new Loader(() => this.api.get<Page<unknown>>('approvals', { status: 'Pending', pageSize: 1 }));
  readonly pending = computed(() => this.approvals.data()?.totalCount ?? 0);
  readonly times = computed(() => times(this.trend()));
  readonly latency = computed(() => latency(this.trend()));
  readonly volume = computed(() => volume(this.trend()));
  readonly problems = computed(() => problems(this.trend()));
  readonly healthSegments = computed<Segment[]>(() => {
    const h = this.dashboard.data()?.devicesByHealth ?? {};
    return [
      { name: 'Healthy', value: h['Healthy'] ?? 0, tone: 'good' },
      { name: 'Degraded', value: h['Degraded'] ?? 0, tone: 'warning' },
      { name: 'Unhealthy', value: h['Unhealthy'] ?? 0, tone: 'critical' },
      { name: 'Unknown', value: h['Unknown'] ?? 0, tone: 'neutral' },
    ];
  });
  readonly deploymentSegments = computed<Segment[]>(() => {
    const k = this.dashboard.data()?.kpis;
    return k
      ? [
          { name: 'Successful', value: k.successfulDeployments, tone: 'good' },
          { name: 'Failed', value: k.failedDeployments, tone: 'critical' },
          { name: 'Active', value: k.activeDeployments, tone: 'info' },
        ]
      : [];
  });
  private readonly trend = computed(() => finished(this.dashboard.data()?.trend ?? []));
  readonly ms = asMs;
  readonly count = asCount;
  readonly percent = asPercent;
  readonly healthy = healthyTargets;

  constructor() {
    this.restart();
    this.alerts.load().every(30);
    if (this.auth.can('deployments.read')) {
      this.campaigns.load().every(15);
      this.approvals.load().every(30);
    }
  }

  restart(): void {
    this.dashboard.load();
    this.stream?.unsubscribe();
    this.stream = this.live.events<DashboardDto>('telemetry/stream', ['dashboard'], { range: this.range() }).pipe(takeUntilDestroyed(this.destroyRef)).subscribe((e) => this.dashboard.data.set(e.data));
  }

  share(d: DashboardDto): string {
    return d.kpis.totalDevices > 0 ? `${Math.round((d.kpis.onlineDevices / d.kpis.totalDevices) * 100)}% ${this.prefs.text('online')}` : '';
  }

  health(d: DashboardDto, state: string): number {
    return d.devicesByHealth[state] ?? 0;
  }

  groupNames(c: CampaignDto): string {
    return c.groups.map((g) => g.name).join(', ');
  }

  progress(c: CampaignDto): number {
    return c.targetsTotal > 0 ? (healthyTargets(c) / c.targetsTotal) * 100 : 0;
  }

  target(n: NotificationDto): string {
    return n.entityType && n.entityId && PAGES[n.entityType] ? `${PAGES[n.entityType]}/${n.entityId}` : '/notifications';
  }
}
