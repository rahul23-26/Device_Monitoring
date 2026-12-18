import { ChangeDetectionStrategy, Component, computed, inject, signal } from '@angular/core';
import { RouterLink } from '@angular/router';
import { ApiClient } from '../../core/api-client';
import { DashboardDto, ErrorAnalysisDto, InferencePointDto, TransferSavingsReportDto } from '../../core/api.models';
import { AuthService } from '../../core/auth.service';
import { bytes } from '../../core/format';
import { Loader } from '../../core/loader';
import { SectionTabs } from '../../layout/section-tabs';
import { Bars, LineChart } from '../../shared/charts';
import { RANGES, asCount, asMs, asPercent, finished, latency, problems, since, times, volume } from '../../shared/telemetry';
import { Kpi, LIST_UI, Option, Tabs } from '../../shared/ui';

const ROWS = 12;
const ERROR_LIMIT = 0.05;

@Component({
  selector: 'app-telemetry',
  imports: [LIST_UI, SectionTabs, Tabs, Kpi, LineChart, Bars, RouterLink],
  template: `
    <app-page-header heading="Inference Monitoring" text="What your AI models are doing on the devices right now.">
      @if (overview.data(); as d) {<span class="live"><i aria-hidden="true"></i>{{ 'Live, updated' | tr }} {{ d.generatedAt | as: 'time' }}</span>}
      <app-tabs [options]="ranges" [(selected)]="range" (changed)="reload()" />
    </app-page-header>
    <app-section-tabs of="/telemetry" />
    @if (overview.data(); as d) {
      @if (d.kpis.totalInferenceRequests > 0) {
        <div class="stack">
          <div class="kpis">
            <app-kpi label="Inferences" icon="zap" hint="Predictions that all devices made in this period." [value]="d.kpis.totalInferenceRequests | as: 'count'" [trend]="counts()" note="In this period" />
            <app-kpi label="Average Latency" icon="gauge" hint="Average time of one prediction on a device." [value]="ms(d.kpis.averageInferenceLatencyMs).replace(' ms', '')" unit="ms" [trend]="averages()" note="Per prediction" />
            <app-kpi label="Inference Error Rate" icon="alert-circle" [value]="d.kpis.modelErrorRate | as: 'percent'" [tone]="d.kpis.modelErrorRate > limit ? 'critical' : 'good'" [note]="d.kpis.modelErrorRate > limit ? 'Above the 5% limit' : 'Within the 5% limit'" />
            <app-kpi label="Devices Available" icon="wifi" [value]="d.kpis.onlineDevices + ' / ' + d.kpis.totalDevices" [tone]="d.kpis.offlineDevices ? 'warning' : 'good'" [note]="d.kpis.offlineDevices ? d.kpis.offlineDevices + ' offline' : 'All online'" link="/devices" />
            <app-kpi label="Processor Use" icon="cpu" [value]="percent(d.kpis.resourceUtilization.cpuPercent)" note="Average of all devices" />
            <app-kpi label="Memory Use" icon="memory" [value]="percent(d.kpis.resourceUtilization.memoryPercent)" note="Average of all devices" />
          </div>
          <div class="grid">
            <section class="card"><app-line-chart heading="Inferences per Interval" [times]="times()" [series]="volume()" [format]="count" /></section>
            <section class="card"><app-line-chart heading="Inference Latency" hint="95% of all predictions are faster than the 95th percentile." [times]="times()" [series]="latency()" [format]="ms" /></section>
          </div>
          <section class="card">
            <app-tabs look="line" [options]="tabs()" [(selected)]="tab" />
            @switch (tab()) {
              @case ('activity') {
                <div class="table-wrap"><table>
                  <thead><tr><th>{{ 'Time' | tr }}</th><th class="num">{{ 'Inferences' | tr }}</th><th class="num">{{ 'Average Latency' | tr }}</th><th class="num">{{ 'Slowest' | tr }}</th><th class="num">{{ 'Errors' | tr }}</th><th class="num">{{ 'Anomalies' | tr }} <app-hint text="Unusual sensor values that the model reported." /></th><th>{{ 'State' | tr }}</th></tr></thead>
                  <tbody>@for (p of recent(); track p.bucketStart) {
                    <tr><td class="nowrap">{{ p.bucketStart | as: range() === '1h' ? 'time' : 'date' }}</td><td class="num">{{ p.inferences | as: 'count' }}</td><td class="num">{{ p.inferences ? (p.latencyAvgMs | as: 'ms') : '–' }}</td><td class="num">{{ p.inferences ? (p.latencyMaxMs | as: 'ms') : '–' }}</td><td class="num">{{ p.failures | as: 'count' }}</td><td class="num">{{ p.anomalies | as: 'count' }}</td><td><app-badge [value]="stateOf(p)[0]" [text]="stateOf(p)[1]" /></td></tr>
                  }</tbody>
                </table></div>
              }
              @case ('errors') {
                <app-line-chart heading="Errors and Anomalies" hint="Share of all predictions." [times]="times()" [series]="problems()" [format]="percent" />
                @if (errors.data(); as e) {
                  @if (e.totalFailures > 0) {
                    <div class="split lower">
                      <div class="table-wrap"><table>
                        <thead><tr><th>{{ 'What Went Wrong' | tr }}</th><th class="num">{{ 'Count' | tr }}</th><th class="num">{{ 'Devices' | tr }}</th><th>{{ 'Last Seen' | tr }}</th></tr></thead>
                        <tbody>@for (g of e.byCode; track g.code) {<tr><td>{{ g.code | as: 'words' }}<small>{{ g.sampleMessage }}</small></td><td class="num">{{ g.count | as: 'count' }}</td><td class="num">{{ g.devices }}</td><td class="nowrap">{{ g.lastSeenAt | as: 'ago' }}</td></tr>}</tbody>
                      </table></div>
                      <div><h3>{{ 'Errors by Device' | tr }}</h3><app-bars [items]="byDevice()" [format]="count" /></div>
                    </div>
                  } @else {<p class="fine"><app-icon name="check-circle" [size]="18" />{{ 'No errors. Every prediction in this period succeeded.' | tr }}</p>}
                } @else {<app-state [loader]="errors" />}
              }
              @case ('savings') {
                @if (savings.data(); as s) {
                  <p class="lead"><strong>{{ s.total.reductionPercent.toFixed(1) }}%</strong> {{ 'less network traffic:' | tr }} {{ s.total.uploadedBytes | as: 'bytes' }} {{ 'sent instead of' | tr }} {{ s.total.rawBytes | as: 'bytes' }}. {{ 'Devices process sensor data themselves and send only the results.' | tr }}</p>
                  <app-line-chart heading="Data per Interval" [times]="times()" [series]="traffic()" [format]="size" />
                  <div class="table-wrap lower"><table>
                    <thead><tr><th>{{ 'Device' | tr }}</th><th class="num">{{ 'Sensor Data' | tr }}</th><th class="num">{{ 'Sent' | tr }}</th><th class="num">{{ 'Saved' | tr }}</th></tr></thead>
                    <tbody>@for (d of s.devices; track d.deviceId) {<tr><td><a [routerLink]="['/devices', d.deviceId]">{{ d.deviceName }}</a></td><td class="num">{{ d.savings.rawBytes | as: 'bytes' }}</td><td class="num">{{ d.savings.uploadedBytes | as: 'bytes' }}</td><td class="num">{{ d.savings.reductionPercent.toFixed(1) }}%</td></tr>}</tbody>
                  </table></div>
                } @else {<app-state [loader]="savings" />}
              }
            }
          </section>
        </div>
      } @else {
        <div class="card"><app-empty icon="activity" heading="Waiting for inference activity" text="Start a simulation to see live metrics.">@if (auth.can('devices.manage')) {<a class="btn primary" routerLink="/demo">{{ 'Open Demo Control Center' | tr }}</a>}</app-empty></div>
      }
    } @else {<div class="card"><app-state [loader]="overview" [lines]="8" /></div>}
  `,
  styles: `
    .live { display: inline-flex; align-items: center; gap: 7px; color: var(--muted); font-size: 12.5px; font-variant-numeric: tabular-nums; white-space: nowrap; }
    .live i { width: 7px; height: 7px; border-radius: 50%; background: var(--fill-good); }
    app-tabs + * { margin-top: 14px; }
    .lower { margin-top: 18px; }
    .lead { margin: 14px 0 16px; color: var(--muted); max-width: 90ch; }
    .lead strong { color: var(--good); font-size: 16px; }
    .fine { display: flex; gap: 8px; align-items: center; margin: 16px 0 2px; }
    .fine app-icon { color: var(--fill-good); }
    h3 { font-size: 13.5px; margin: 8px 0 12px; }
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class Telemetry {
  readonly auth = inject(AuthService);
  private readonly api = inject(ApiClient);
  readonly ranges = RANGES;
  readonly limit = ERROR_LIMIT;
  readonly range = signal('1h');
  readonly tab = signal('activity');
  readonly tabs = computed<Option[]>(() => [{ value: 'activity', label: 'Recent Activity' }, { value: 'errors', label: 'Errors', count: this.errors.data()?.byCode.length }, { value: 'savings', label: 'Data Savings' }]);
  readonly overview = new Loader(() => this.api.get<DashboardDto>('telemetry/dashboard', { range: this.range() })).load().every(10);
  readonly errors = new Loader(() => this.api.get<ErrorAnalysisDto>('telemetry/errors', since(this.range()))).load().every(15);
  readonly savings = new Loader(() => this.api.get<TransferSavingsReportDto>('telemetry/transfer-savings', since(this.range()))).load().every(15);
  private readonly trend = computed(() => finished(this.overview.data()?.trend ?? []));
  readonly recent = computed(() => this.trend().slice(-ROWS).reverse());
  readonly times = computed(() => times(this.trend()));
  readonly latency = computed(() => latency(this.trend()));
  readonly averages = computed(() => this.latency()[0].values);
  readonly volume = computed(() => volume(this.trend()));
  readonly counts = computed(() => this.volume()[0].values);
  readonly problems = computed(() => problems(this.trend()));
  readonly traffic = computed(() => {
    const points = this.trend();
    return [{ name: 'Sensor data', values: points.map((p) => p.rawBytes) }, { name: 'Sent', values: points.map((p) => p.uploadedBytes) }];
  });
  readonly byDevice = computed(() => (this.errors.data()?.byDevice ?? []).slice(0, 8).map((d) => ({ name: d.name, value: d.failures, note: `${(d.errorRate * 100).toFixed(1)}% of ${d.inferences} predictions failed` })));
  readonly ms = asMs;
  readonly count = asCount;
  readonly percent = asPercent;
  readonly size = bytes;

  /** Badge state and words for one interval. */
  stateOf(p: InferencePointDto): [string, string] {
    if (p.inferences === 0) return ['Pending', 'No activity'];
    return p.failures / p.inferences > ERROR_LIMIT ? ['Critical', 'Many errors'] : p.failures > 0 ? ['Warning', 'Some errors'] : ['Healthy', 'Normal'];
  }

  reload(): void {
    this.overview.load();
    this.errors.load();
    this.savings.load();
  }
}
