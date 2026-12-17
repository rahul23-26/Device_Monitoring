import { ChangeDetectionStrategy, Component, computed, inject, signal } from '@angular/core';
import { RouterLink } from '@angular/router';
import { ApiClient } from '../../core/api-client';
import { DashboardDto, ErrorAnalysisDto, TransferSavingsReportDto } from '../../core/api.models';
import { AsPipe, bytes } from '../../core/format';
import { Loader } from '../../core/loader';
import { Bars, LineChart } from '../../shared/charts';
import { RANGES, asCount, asMs, asPercent, finished, latency, problems, since, times, volume } from '../../shared/telemetry';
import { Empty, Kpi, PageHeader, State, Tabs } from '../../shared/ui';

@Component({
  selector: 'app-telemetry',
  imports: [PageHeader, Tabs, Kpi, State, Empty, LineChart, Bars, RouterLink, AsPipe],
  template: `
    <app-page-header heading="Edge telemetry" text="What all devices measured, the errors they met and the network traffic they saved.">
      <app-tabs [options]="ranges" [(selected)]="range" (changed)="reload()" />
    </app-page-header>
    <div class="stack">
      @if (overview.data(); as d) {
        <div class="kpis">
          <app-kpi label="Inference requests" [value]="d.kpis.totalInferenceRequests | as: 'count'" />
          <app-kpi label="Average latency" [value]="d.kpis.averageInferenceLatencyMs | as: 'ms'" />
          <app-kpi label="Model error rate" [value]="d.kpis.modelErrorRate | as: 'percent'" />
          <app-kpi label="Data transfer saved" [value]="d.transferSavings.reductionPercent.toFixed(1) + '%'" [note]="(d.transferSavings.meetsTarget ? 'Meets' : 'Below') + ' the target of ' + d.transferSavings.targetPercent + '%'" />
        </div>
        <div class="grid">
          <section class="card"><app-line-chart heading="Inference latency" [times]="times()" [series]="latency()" [format]="ms" /></section>
          <section class="card"><app-line-chart heading="Inference requests per interval" [times]="times()" [series]="volume()" [format]="count" /></section>
          <section class="card"><app-line-chart heading="Errors and anomalies, share of requests" [times]="times()" [series]="problems()" [format]="percent" /></section>
          <section class="card"><app-line-chart heading="Data per interval" [times]="times()" [series]="traffic()" [format]="size" /></section>
        </div>
      } @else {<div class="card"><app-state [loader]="overview" [lines]="8" /></div>}
      <div class="grid">
        <section class="card">
          <h2>Errors</h2>
          @if (errors.data(); as e) {
            @if (e.totalFailures > 0) {
              <p>{{ e.totalFailures | as: 'count' }} failed requests, {{ e.errorRate | as: 'percent' }} of all.</p>
              <div class="table-wrap"><table>
                <thead><tr><th>Error</th><th class="num">Count</th><th class="num">Devices</th><th>Last</th></tr></thead>
                <tbody>@for (g of e.byCode; track g.code) {<tr><td class="mono">{{ g.code }}<small>{{ g.sampleMessage }}</small></td><td class="num">{{ g.count | as: 'count' }}</td><td class="num">{{ g.devices }}</td><td class="nowrap">{{ g.lastSeenAt | as: 'ago' }}</td></tr>}</tbody>
              </table></div>
              <h3 class="gap">By device</h3><app-bars [items]="byDevice()" [format]="count" />
            } @else {<app-empty heading="No errors" text="Every request in this period succeeded." />}
          } @else {<app-state [loader]="errors" />}
        </section>
        <section class="card">
          <h2>Network traffic saved</h2>
          @if (savings.data(); as s) {
            @if (s.devices.length) {
              <p>{{ s.total.uploadedBytes | as: 'bytes' }} sent instead of {{ s.total.rawBytes | as: 'bytes' }}.</p>
              <div class="table-wrap"><table>
                <thead><tr><th>Device</th><th class="num">Raw data</th><th class="num">Sent</th><th class="num">Saved</th></tr></thead>
                <tbody>@for (d of s.devices; track d.deviceId) {<tr><td><a [routerLink]="['/devices', d.deviceId]">{{ d.deviceName }}</a></td><td class="num">{{ d.savings.rawBytes | as: 'bytes' }}</td><td class="num">{{ d.savings.uploadedBytes | as: 'bytes' }}</td><td class="num">{{ d.savings.reductionPercent.toFixed(1) }}%</td></tr>}</tbody>
              </table></div>
            } @else {<app-empty heading="No telemetry" text="No device sent data in this period." />}
          } @else {<app-state [loader]="savings" />}
        </section>
      </div>
    </div>
  `,
  styles: `.gap { margin-top: 16px; }`,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class Telemetry {
  private readonly api = inject(ApiClient);
  readonly ranges = RANGES;
  readonly range = signal('1h');
  readonly overview = new Loader(() => this.api.get<DashboardDto>('telemetry/dashboard', { range: this.range() })).load().every(10);
  readonly errors = new Loader(() => this.api.get<ErrorAnalysisDto>('telemetry/errors', since(this.range()))).load().every(15);
  readonly savings = new Loader(() => this.api.get<TransferSavingsReportDto>('telemetry/transfer-savings', since(this.range()))).load().every(15);
  private readonly trend = computed(() => finished(this.overview.data()?.trend ?? []));
  readonly times = computed(() => times(this.trend()));
  readonly latency = computed(() => latency(this.trend()));
  readonly volume = computed(() => volume(this.trend()));
  readonly problems = computed(() => problems(this.trend()));
  readonly traffic = computed(() => {
    const points = this.trend();
    return [{ name: 'Raw sensor data', values: points.map((p) => p.rawBytes) }, { name: 'Sent', values: points.map((p) => p.uploadedBytes) }];
  });
  readonly byDevice = computed(() => (this.errors.data()?.byDevice ?? []).slice(0, 8).map((d) => ({ name: d.name, value: d.failures, note: `${(d.errorRate * 100).toFixed(1)}% of ${d.inferences} requests` })));
  readonly ms = asMs;
  readonly count = asCount;
  readonly percent = asPercent;
  readonly size = bytes;

  reload(): void {
    this.overview.load();
    this.errors.load();
    this.savings.load();
  }
}
