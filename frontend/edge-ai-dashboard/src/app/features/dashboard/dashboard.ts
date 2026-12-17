import { ChangeDetectionStrategy, Component, DestroyRef, computed, inject, signal } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { RouterLink } from '@angular/router';
import { Subscription } from 'rxjs';
import { ApiClient, Page } from '../../core/api-client';
import { CampaignDto, DashboardDto } from '../../core/api.models';
import { AuthService } from '../../core/auth.service';
import { AsPipe } from '../../core/format';
import { LiveService } from '../../core/live.service';
import { Loader } from '../../core/loader';
import { LineChart } from '../../shared/charts';
import { RANGES, asCount, asMs, asPercent, finished, latency, problems, times, volume } from '../../shared/telemetry';
import { Badge, Empty, Kpi, Meter, PageHeader, State, Tabs } from '../../shared/ui';

@Component({
  selector: 'app-dashboard',
  imports: [PageHeader, Kpi, Meter, Tabs, State, Empty, Badge, LineChart, RouterLink, AsPipe],
  template: `
    <app-page-header heading="Dashboard" text="State of the fleet and its models, updated every 5 seconds.">
      <app-tabs [options]="ranges" [(selected)]="range" (changed)="restart()" />
    </app-page-header>
    @if (dashboard.data(); as d) {
      <div class="stack">
        <div class="kpis">
          <app-kpi label="Total devices" [value]="d.kpis.totalDevices" />
          <app-kpi label="Online devices" [value]="d.kpis.onlineDevices" [note]="share(d)" />
          <app-kpi label="Offline devices" [value]="d.kpis.offlineDevices" [tone]="d.kpis.offlineDevices > 0 ? 'attention' : ''" />
          <app-kpi label="Total models" [value]="d.kpis.totalModels" />
          <app-kpi label="Active model versions" [value]="d.kpis.activeModelVersions" note="Released for deployment" />
          <app-kpi label="Active deployments" [value]="d.kpis.activeDeployments" />
          <app-kpi label="Successful deployments" [value]="d.kpis.successfulDeployments" />
          <app-kpi label="Failed deployments" [value]="d.kpis.failedDeployments" note="Including rolled back" />
          <app-kpi label="Average latency" [value]="d.kpis.averageInferenceLatencyMs | as: 'ms'" />
          <app-kpi label="Inference requests" [value]="d.kpis.totalInferenceRequests | as: 'count'" />
          <app-kpi label="Model error rate" [value]="d.kpis.modelErrorRate | as: 'percent'" [tone]="d.kpis.modelErrorRate > 0.05 ? 'attention' : ''" />
          <app-kpi label="Data transfer saved" [value]="d.transferSavings.reductionPercent.toFixed(1) + '%'" [note]="'Target ' + d.transferSavings.targetPercent + '%'" />
        </div>
        <div class="grid">
          <section class="card"><app-line-chart heading="Inference latency" [times]="times()" [series]="latency()" [format]="ms" /></section>
          <section class="card"><app-line-chart heading="Inference requests per interval" [times]="times()" [series]="volume()" [format]="count" /></section>
          <section class="card"><app-line-chart heading="Errors and anomalies, share of requests" [times]="times()" [series]="problems()" [format]="percent" /></section>
          <section class="card">
            <h2>Resource use, {{ d.kpis.resourceUtilization.devicesReporting }} device(s) reporting</h2>
            <app-meter label="Processor" [value]="d.kpis.resourceUtilization.cpuPercent" />
            <app-meter label="Memory" [value]="d.kpis.resourceUtilization.memoryPercent" />
            <app-meter label="Disk" [value]="d.kpis.resourceUtilization.diskPercent" />
            <h3>Device health</h3>
            <div class="actions">
              @for (h of health(); track h.name) {
                <a routerLink="/devices" [queryParams]="{ health: h.name }"><app-badge [value]="h.name" /> {{ h.count }}</a>
              }
              @if (d.activeDriftAlerts > 0) {
                <a routerLink="/drift">{{ d.activeDriftAlerts }} drift alert(s)</a>
              }
            </div>
          </section>
        </div>
        @if (auth.can('deployments.read')) {
          <section class="card">
            <div class="card-head"><h2>Latest campaigns</h2><a routerLink="/deployments">All campaigns</a></div>
            @if (campaigns.data(); as page) {
              @if (page.items.length) {
                <div class="table-wrap">
                  <table>
                    <thead><tr><th>Campaign</th><th>Model</th><th>Status</th><th>Started</th></tr></thead>
                    <tbody>
                      @for (c of page.items; track c.id) {
                        <tr><td><a [routerLink]="['/deployments', c.id]">{{ c.name }}</a></td><td>{{ c.modelName }} {{ c.version }}</td><td><app-badge [value]="c.status" /></td><td>{{ c.startedAt | as: 'ago' }}</td></tr>
                      }
                    </tbody>
                  </table>
                </div>
              } @else {
                <app-empty heading="No campaigns yet" text="Release a model version, then create a campaign to send it to devices." />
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
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class Dashboard {
  readonly auth = inject(AuthService);
  private readonly api = inject(ApiClient);
  private readonly live = inject(LiveService);
  private readonly destroyRef = inject(DestroyRef);
  private stream?: Subscription;
  readonly ranges = RANGES;
  readonly range = signal('1h');
  readonly dashboard = new Loader(() => this.api.get<DashboardDto>('telemetry/dashboard', { range: this.range() }));
  readonly campaigns = new Loader(() => this.api.get<Page<CampaignDto>>('deployments', { pageSize: 5 }));
  readonly times = computed(() => times(this.trend()));
  readonly latency = computed(() => latency(this.trend()));
  readonly volume = computed(() => volume(this.trend()));
  readonly problems = computed(() => problems(this.trend()));
  readonly health = computed(() => Object.entries(this.dashboard.data()?.devicesByHealth ?? {}).filter(([, count]) => count > 0).map(([name, count]) => ({ name, count })));
  private readonly trend = computed(() => finished(this.dashboard.data()?.trend ?? []));
  readonly ms = asMs;
  readonly count = asCount;
  readonly percent = asPercent;

  constructor() {
    this.restart();
    if (this.auth.can('deployments.read')) {
      this.campaigns.load().every(15);
    }
  }

  restart(): void {
    this.dashboard.load();
    this.stream?.unsubscribe();
    this.stream = this.live.events<DashboardDto>('telemetry/stream', ['dashboard'], { range: this.range() }).pipe(takeUntilDestroyed(this.destroyRef)).subscribe((e) => this.dashboard.data.set(e.data));
  }

  share(d: DashboardDto): string {
    return d.kpis.totalDevices > 0 ? `${Math.round((d.kpis.onlineDevices / d.kpis.totalDevices) * 100)}% of the fleet` : '';
  }
}
