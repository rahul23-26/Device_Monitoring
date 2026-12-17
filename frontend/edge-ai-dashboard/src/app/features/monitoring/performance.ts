import { ChangeDetectionStrategy, Component, computed, effect, inject, linkedSignal, signal, untracked } from '@angular/core';
import { RouterLink } from '@angular/router';
import { ApiClient, Page } from '../../core/api-client';
import { ModelDto, ModelTelemetryDto, VersionTelemetryDto } from '../../core/api.models';
import { Loader } from '../../core/loader';
import { SectionTabs } from '../../layout/section-tabs';
import { LineChart } from '../../shared/charts';
import { RANGES, asCount, asMs, asPercent, finished, latency, problems, since, times, volume } from '../../shared/telemetry';
import { Kpi, LIST_UI, Tabs } from '../../shared/ui';

const ERROR_LIMIT = 0.05;

@Component({
  selector: 'app-performance',
  imports: [LIST_UI, SectionTabs, Tabs, Kpi, LineChart, RouterLink],
  template: `
    <app-page-header heading="Inference Monitoring" text="Speed and reliability of one model, compared by version.">
      <app-tabs [options]="ranges" [(selected)]="range" />
    </app-page-header>
    <app-section-tabs of="/telemetry" />
    @if (models.data()?.items?.length === 0) {<div class="card"><app-empty icon="bar-chart" heading="No models yet" text="Upload your first AI model to get started. Its performance appears here once it runs on devices." /></div>}
    @else if (model.data(); as m) {
      <div class="stack">
        <div class="pick"><label>{{ 'Model' | tr }}<select (change)="modelId.set($any($event.target).value)">@for (o of models.data()?.items ?? []; track o.id) {<option [value]="o.id" [selected]="o.id === modelId()">{{ o.name }}</option>}</select></label>
          <label>{{ 'Version' | tr }}<select (change)="versionId.set($any($event.target).value)"><option value="">{{ 'All versions' | tr }}</option>@for (v of m.versions; track v.versionId) {<option [value]="v.versionId" [selected]="v.versionId === versionId()">{{ v.version }}</option>}</select></label></div>
        @let s = summary();
        @if (s && s.inferences > 0) {
          <div class="kpis">
            <app-kpi label="Inferences" icon="zap" [value]="s.inferences | as: 'count'" note="In this period" /><app-kpi label="Average Latency" icon="gauge" [value]="ms(s.latencyAvgMs).replace(' ms', '')" unit="ms" note="Per prediction" />
            <app-kpi label="95th Percentile" icon="timer" hint="95% of all predictions are faster than this." [value]="ms(s.latencyP95Ms).replace(' ms', '')" unit="ms" note="Slow predictions" />
            <app-kpi label="Model Error Rate" icon="alert-circle" [value]="s.errorRate | as: 'percent'" [tone]="s.errorRate > limit ? 'critical' : 'good'" [note]="s.errorRate > limit ? 'Above the 5% limit' : 'Within the 5% limit'" />
            <app-kpi label="Anomalies Found" icon="eye" hint="Unusual sensor values that the model reported." [value]="s.anomalies | as: 'count'" [note]="(s.anomalies / s.inferences | as: 'percent') + ' of all predictions'" />
          </div>
          <div class="grid">
            <section class="card"><app-line-chart heading="Inference Latency" [times]="times()" [series]="latency()" [format]="ms" /></section>
            <section class="card"><app-line-chart heading="Errors and Anomalies" hint="Share of all predictions." [times]="times()" [series]="problems()" [format]="percent" /></section>
          </div>
          <section class="card">
            <h2>{{ 'Compare Versions' | tr }}</h2>
            <div class="table-wrap"><table>
              <thead><tr><th>{{ 'Version' | tr }}</th><th>{{ 'Status' | tr }}</th><th class="num">{{ 'Devices' | tr }}</th><th class="num">{{ 'Inferences' | tr }}</th><th class="num">{{ 'Average Latency' | tr }}</th><th class="num">{{ '95th Percentile' | tr }}</th><th class="num">{{ 'Errors' | tr }}</th><th class="num">{{ 'Anomalies' | tr }}</th></tr></thead>
              <tbody>@for (v of m.versions; track v.versionId) {
                <tr class="go" [class.chosen]="v.versionId === versionId()" (click)="versionId.set(v.versionId === versionId() ? '' : v.versionId)"><td><button type="button" class="ver" [attr.aria-pressed]="v.versionId === versionId()">{{ v.version }}</button></td><td><app-badge [value]="v.status" /></td><td class="num">{{ v.devices }}</td><td class="num">{{ v.summary.inferences | as: 'count' }}</td>
                  <td class="num">{{ v.summary.latencyAvgMs | as: 'ms' }}</td><td class="num">{{ v.summary.latencyP95Ms | as: 'ms' }}</td><td class="num">{{ v.summary.errorRate | as: 'percent' }}</td><td class="num">{{ v.summary.inferences ? (v.summary.anomalies / v.summary.inferences | as: 'percent') : '–' }}</td></tr>
              }</tbody>
            </table></div>
          </section>
          @if (versionId() && version.data(); as v) {
            <section class="card"><h2>{{ 'Devices With This Version' | tr }}</h2><div class="table-wrap"><table>
              <thead><tr><th>{{ 'Device' | tr }}</th><th class="num">{{ 'Inferences' | tr }}</th><th class="num">{{ 'Average Latency' | tr }}</th><th class="num">{{ 'Errors' | tr }}</th></tr></thead>
              <tbody>@for (d of v.devices; track d.deviceId) {<tr><td><a [routerLink]="['/devices', d.deviceId]">{{ d.deviceName }}</a></td><td class="num">{{ d.summary.inferences | as: 'count' }}</td><td class="num">{{ d.summary.latencyAvgMs | as: 'ms' }}</td><td class="num">{{ d.summary.errorRate | as: 'percent' }}</td></tr>}</tbody>
            </table></div></section>
          }
        } @else {<div class="card"><app-empty icon="bar-chart" heading="No activity in this period" text="This model did not run on any device. Choose a longer period or another model." /></div>}
      </div>
    } @else {<div class="card"><app-state [loader]="models.error() ? models : model" [lines]="8" /></div>}
  `,
  styles: `
    .pick { display: flex; gap: 14px; flex-wrap: wrap; }
    .pick label { display: flex; align-items: center; gap: 9px; color: var(--muted); font-size: 13px; font-weight: 500; }
    button.ver { border: 0; cursor: pointer; }
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class Performance {
  private readonly api = inject(ApiClient);
  readonly ranges = RANGES;
  readonly limit = ERROR_LIMIT;
  readonly range = signal('1h');
  readonly models = new Loader(() => this.api.get<Page<ModelDto>>('models', { pageSize: 200, sort: 'name:asc' })).load();
  readonly modelId = linkedSignal(() => this.models.data()?.items[0]?.id ?? '');
  readonly versionId = linkedSignal({ source: this.modelId, computation: () => '' });
  readonly model: Loader<ModelTelemetryDto> = new Loader(() => this.api.get<ModelTelemetryDto>(`telemetry/models/${this.modelId()}`, since(this.range())));
  readonly version: Loader<VersionTelemetryDto> = new Loader(() => this.api.get<VersionTelemetryDto>(`telemetry/models/${this.modelId()}/versions/${this.versionId()}`, since(this.range())));
  readonly summary = computed(() => (this.versionId() ? this.model.data()?.versions.find((v) => v.versionId === this.versionId())?.summary : this.model.data()?.summary));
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
