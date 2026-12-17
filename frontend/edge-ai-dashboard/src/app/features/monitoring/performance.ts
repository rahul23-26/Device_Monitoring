import { ChangeDetectionStrategy, Component, computed, effect, inject, linkedSignal, signal, untracked } from '@angular/core';
import { RouterLink } from '@angular/router';
import { ApiClient, Page } from '../../core/api-client';
import { ModelDto, ModelTelemetryDto, VersionTelemetryDto } from '../../core/api.models';
import { AsPipe } from '../../core/format';
import { Loader } from '../../core/loader';
import { LineChart } from '../../shared/charts';
import { RANGES, asCount, asMs, asPercent, finished, latency, problems, since, times, volume } from '../../shared/telemetry';
import { Badge, Empty, Kpi, PageHeader, State, Tabs } from '../../shared/ui';

@Component({
  selector: 'app-performance',
  imports: [PageHeader, Tabs, State, Empty, Kpi, Badge, LineChart, RouterLink, AsPipe],
  template: `
    <app-page-header heading="Model performance" text="Speed and reliability of a model in operation, compared by version.">
      <select aria-label="Model" (change)="modelId.set($any($event.target).value)">@for (m of models.data()?.items ?? []; track m.id) {<option [value]="m.id" [selected]="m.id === modelId()">{{ m.name }}</option>}</select>
      <app-tabs [options]="ranges" [(selected)]="range" />
    </app-page-header>
    @if (models.data()?.items?.length === 0) {<div class="card"><app-empty heading="No models yet" text="Performance appears once a model runs on devices." /></div>}
    @else if (model.data(); as m) {
      <div class="stack">
        <div class="kpis">
          <app-kpi label="Inference requests" [value]="m.summary.inferences | as: 'count'" /><app-kpi label="Average latency" [value]="m.summary.latencyAvgMs | as: 'ms'" />
          <app-kpi label="Latency, 95th percentile" [value]="m.summary.latencyP95Ms | as: 'ms'" /><app-kpi label="Model error rate" [value]="m.summary.errorRate | as: 'percent'" />
          <app-kpi label="Anomalies found" [value]="m.summary.anomalies | as: 'count'" />
        </div>
        <section class="card">
          <h2>Versions</h2>
          @if (m.versions.length) {
            <div class="table-wrap"><table>
              <thead><tr><th>Version</th><th>Status</th><th class="num">Devices</th><th class="num">Requests</th><th class="num">Average</th><th class="num">95th percentile</th><th class="num">Highest</th><th class="num">Errors</th><th class="num">Anomalies</th></tr></thead>
              <tbody>@for (v of m.versions; track v.versionId) {
                <tr [class.chosen]="v.versionId === versionId()"><td><button type="button" class="btn link" (click)="versionId.set(v.versionId === versionId() ? '' : v.versionId)">{{ v.version }}</button></td><td><app-badge [value]="v.status" /></td><td class="num">{{ v.devices }}</td><td class="num">{{ v.summary.inferences | as: 'count' }}</td>
                  <td class="num">{{ v.summary.latencyAvgMs | as: 'ms' }}</td><td class="num">{{ v.summary.latencyP95Ms | as: 'ms' }}</td><td class="num">{{ v.summary.latencyMaxMs | as: 'ms' }}</td><td class="num">{{ v.summary.errorRate | as: 'percent' }}</td><td class="num">{{ v.summary.inferences ? ((v.summary.anomalies / v.summary.inferences) | as: 'percent') : '–' }}</td></tr>
              }</tbody>
            </table></div>
          } @else {<app-empty heading="No measurements" text="This model did not run on any device in this period." />}
        </section>
        <h2>{{ versionId() && version.data() ? 'Version ' + version.data()!.version : 'All versions' }}</h2>
        <div class="grid">
          <section class="card"><app-line-chart heading="Inference latency" [times]="times()" [series]="latency()" [format]="ms" /></section>
          <section class="card"><app-line-chart heading="Inference requests per interval" [times]="times()" [series]="volume()" [format]="count" /></section>
          <section class="card"><app-line-chart heading="Errors and anomalies, share of requests" [times]="times()" [series]="problems()" [format]="percent" /></section>
          @if (versionId() && version.data(); as v) {
            <section class="card"><h2>Devices with this version</h2><div class="table-wrap"><table>
              <thead><tr><th>Device</th><th class="num">Requests</th><th class="num">Average</th><th class="num">Errors</th></tr></thead>
              <tbody>@for (d of v.devices; track d.deviceId) {<tr><td><a [routerLink]="['/devices', d.deviceId]">{{ d.deviceName }}</a></td><td class="num">{{ d.summary.inferences | as: 'count' }}</td><td class="num">{{ d.summary.latencyAvgMs | as: 'ms' }}</td><td class="num">{{ d.summary.errorRate | as: 'percent' }}</td></tr>}</tbody>
            </table></div></section>
          }
        </div>
      </div>
    } @else {<div class="card"><app-state [loader]="models.error() ? models : model" [lines]="8" /></div>}
  `,
  styles: `.chosen { background: var(--accent-soft); }`,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class Performance {
  private readonly api = inject(ApiClient);
  readonly ranges = RANGES;
  readonly range = signal('1h');
  readonly models = new Loader(() => this.api.get<Page<ModelDto>>('models', { pageSize: 200, sort: 'name:asc' })).load();
  readonly modelId = linkedSignal(() => this.models.data()?.items[0]?.id ?? '');
  readonly versionId = linkedSignal({ source: this.modelId, computation: () => '' });
  readonly model: Loader<ModelTelemetryDto> = new Loader(() => this.api.get<ModelTelemetryDto>(`telemetry/models/${this.modelId()}`, since(this.range())));
  readonly version: Loader<VersionTelemetryDto> = new Loader(() => this.api.get<VersionTelemetryDto>(`telemetry/models/${this.modelId()}/versions/${this.versionId()}`, since(this.range())));
  readonly points = computed(() => finished((this.versionId() ? this.version.data() : this.model.data())?.series ?? []));
  readonly times = computed(() => times(this.points()));
  readonly latency = computed(() => latency(this.points()));
  readonly volume = computed(() => volume(this.points()));
  readonly problems = computed(() => problems(this.points()));
  readonly ms = asMs;
  readonly count = asCount;
  readonly percent = asPercent;

  constructor() {
    effect(() => {
      this.range();
      if (this.modelId()) untracked(() => this.model.load());
    });
    effect(() => {
      this.range();
      if (this.versionId()) untracked(() => this.version.load());
    });
  }
}
