import { ChangeDetectionStrategy, Component, computed, effect, inject, signal, untracked } from '@angular/core';
import { RouterLink } from '@angular/router';
import { ApiClient } from '../../core/api-client';
import { DriftMetricDto } from '../../core/api.models';
import { AsPipe } from '../../core/format';
import { Loader } from '../../core/loader';
import { LineChart } from '../../shared/charts';
import { RANGES, since } from '../../shared/telemetry';
import { Badge, Empty, Kpi, PageHeader, State, Tabs } from '../../shared/ui';

/** Latest measurements of one model version over the whole fleet. */
interface Version {
  key: string;
  modelId: string;
  versionId: string;
  name: string;
  features: DriftMetricDto[];
}

const ORDER = { Critical: 0, Warning: 1, None: 2 };

@Component({
  selector: 'app-drift',
  imports: [PageHeader, Tabs, State, Empty, Kpi, Badge, LineChart, RouterLink, AsPipe],
  template: `
    <app-page-header heading="Drift monitoring" text="Compares what devices measure now with the data the model was trained on. A large difference means the model may no longer be reliable." />
    @if (overview.data()) {
      @if (versions().length) {
        <div class="stack">
          <div class="kpis">
            <app-kpi label="Critical" [value]="count('Critical')" note="Retrain or check the sensor" [tone]="count('Critical') ? 'attention' : ''" />
            <app-kpi label="Warning" [value]="count('Warning')" note="Watch" /><app-kpi label="Stable inputs" [value]="count('None')" />
          </div>
          @if (chosen(); as c) {
            <section class="card">
              <div class="card-head"><h2>{{ c.feature }} over time <small class="muted">Choose another input in the tables below</small></h2><app-tabs [options]="ranges" [(selected)]="range" /></div>
              @if (series.data()) {
                <app-line-chart heading="Drift (PSI), whole fleet" [times]="fleetTimes()" [series]="fleetSeries()" [format]="three" [limit]="0.25" limitLabel="Critical from" />
                <h3 class="gap">Latest value by device</h3>
                <div class="table-wrap"><table><thead><tr><th>Device</th><th>State</th><th class="num">Drift (PSI)</th><th class="num">Mean: now</th></tr></thead><tbody>
                  @for (d of byDevice(); track d.deviceId) {<tr><td><a [routerLink]="['/devices', d.deviceId]">{{ d.deviceCode }}</a></td><td><app-badge [value]="d.level === 'None' ? 'Stable' : d.level" /></td><td class="num">{{ d.psi | as: 'three' }}</td><td class="num">{{ d.observedMean | as: 'three' }}</td></tr>} @empty {<tr><td colspan="4" class="muted">No device has enough samples of its own.</td></tr>}
                </tbody></table></div>
              } @else {<app-state [loader]="series" />}
            </section>
          }
          @for (v of versions(); track v.key) {
            <section class="card">
              <div class="card-head"><h2><a [routerLink]="['/models', v.modelId]" [queryParams]="{ version: v.versionId }">{{ v.name }}</a></h2><span class="muted">Checked {{ v.features[0].computedAt | as: 'ago' }}</span></div>
              <div class="table-wrap"><table>
                <thead><tr><th>Input</th><th>State</th><th class="num">Drift (PSI)</th><th class="num">Mean shift (σ)</th><th class="num">Mean: training</th><th class="num">Mean: now</th><th class="num">Samples</th></tr></thead>
                <tbody>@for (f of v.features; track f.featureName) {
                  <tr [class.chosen]="chosen()?.key === v.key && chosen()?.feature === f.featureName"><td><button type="button" class="btn link" (click)="choose(v, f.featureName)">{{ f.featureName }}</button></td><td><app-badge [value]="f.level === 'None' ? 'Stable' : f.level" /></td>
                    <td class="num">{{ f.psi | as: 'three' }}</td><td class="num">{{ f.meanShiftZ | as: 'two' }}</td><td class="num">{{ f.baselineMean | as: 'three' }}</td><td class="num">{{ f.observedMean | as: 'three' }}</td><td class="num">{{ f.sampleCount | as: 'count' }}</td></tr>
                }</tbody>
              </table></div>
            </section>
          }
        </div>
      } @else {<div class="card"><app-empty heading="No drift measurements yet" text="They appear a few minutes after a version with baseline statistics runs on devices." /></div>}
    } @else {<div class="card"><app-state [loader]="overview" [lines]="8" /></div>}
  `,
  styles: `.chosen { background: var(--accent-soft); } .gap { margin-top: 16px; }`,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class Drift {
  private readonly api = inject(ApiClient);
  readonly ranges = RANGES;
  readonly range = signal('1h');
  readonly chosen = signal<{ key: string; modelId: string; versionId: string; feature: string } | null>(null);
  readonly overview = new Loader(() => this.api.get<DriftMetricDto[]>('drift')).load().every(20);
  readonly series: Loader<DriftMetricDto[]> = new Loader(() => this.api.get<DriftMetricDto[]>(`drift/models/${this.chosen()!.modelId}`, { versionId: this.chosen()!.versionId, ...since(this.range()) }));
  readonly versions = computed(() => {
    const groups = new Map<string, Version>();
    for (const m of (this.overview.data() ?? []).filter((x) => !x.deviceId)) {
      const group = groups.get(m.modelVersionId) ?? { key: m.modelVersionId, modelId: m.modelId, versionId: m.modelVersionId, name: `${m.modelName} ${m.version}`, features: [] };
      group.features.push(m);
      groups.set(m.modelVersionId, group);
    }
    const list = [...groups.values()];
    list.forEach((v) => v.features.sort((a, b) => ORDER[a.level] - ORDER[b.level] || b.psi - a.psi));
    return list.sort((a, b) => b.features[0].computedAt.localeCompare(a.features[0].computedAt));
  });
  private readonly feature = computed(() => (this.series.data() ?? []).filter((m) => m.featureName === this.chosen()?.feature).sort((a, b) => a.windowEnd.localeCompare(b.windowEnd)));
  private readonly fleet = computed(() => this.feature().filter((m) => !m.deviceId));
  readonly fleetTimes = computed(() => this.fleet().map((m) => m.windowEnd));
  readonly fleetSeries = computed(() => [{ name: 'PSI', values: this.fleet().map((m) => m.psi) }]);
  readonly byDevice = computed(() => [...new Map(this.feature().filter((m) => m.deviceId).map((m) => [m.deviceId!, m])).values()].sort((a, b) => b.psi - a.psi));

  constructor() {
    effect(() => {
      this.range();
      if (this.chosen()) untracked(() => this.series.load());
    });
    effect(() => {
      const first = this.versions()[0];
      if (first && !untracked(this.chosen)) untracked(() => this.chosen.set({ key: first.key, modelId: first.modelId, versionId: first.versionId, feature: first.features[0].featureName }));
    });
  }

  choose(v: Version, feature: string): void {
    this.chosen.set({ key: v.key, modelId: v.modelId, versionId: v.versionId, feature });
    scrollTo({ top: 0 });
  }

  count(level: DriftMetricDto['level']): number {
    return this.versions().flatMap((v) => v.features).filter((f) => f.level === level).length;
  }

  three = (v: number): string => (v >= 10 ? v.toFixed(0) : v.toFixed(2));
}
