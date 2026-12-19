import { ChangeDetectionStrategy, Component, computed, effect, inject, linkedSignal, signal, untracked } from '@angular/core';
import { RouterLink } from '@angular/router';
import { ApiClient, Page } from '../../core/api-client';
import { DeviceSummaryDto, DriftMetricDto } from '../../core/api.models';
import { AuthService } from '../../core/auth.service';
import { fixed, sensor } from '../../core/format';
import { Loader } from '../../core/loader';
import { LineChart } from '../../shared/charts';
import { RANGES, since } from '../../shared/telemetry';
import { Kpi, LIST_UI, Tabs } from '../../shared/ui';

type Level = DriftMetricDto['level'];

/** Latest measurements of one model version: over the whole fleet, and of each device. */
export interface DriftVersion {
  id: string;
  modelId: string;
  model: string;
  version: string;
  computedAt: string;
  level: Level;
  features: DriftMetricDto[];
  devices: DriftMetricDto[];
}

const RANK: Record<Level, number> = { Critical: 0, Warning: 1, None: 2 };
const CRITICAL = 0.25;
/** A version that was not measured for this long no longer runs. */
const STALE_MS = 30 * 60_000;
/** Training values between minus and plus this many standard deviations count as the expected range. */
const EXPECTED = 2;

const VERDICT: Record<Level, { tone: string; icon: string; badge: string; title: string; text: string; next: string }> = {
  None: { tone: 'good', icon: 'check-circle', badge: 'Normal', title: 'Normal', text: 'Model inputs are within expected ranges.', next: 'Nothing to do. The inputs are compared with the training data every few minutes.' },
  Warning: { tone: 'warning', icon: 'warning', badge: 'Warning', title: 'Warning', text: 'Input patterns are changing.', next: 'Watch the inputs below and check their sensors. The model still works, but may become less reliable.' },
  Critical: { tone: 'critical', icon: 'alert-circle', badge: 'Critical', title: 'Critical', text: 'Significant input changes detected. Review the model.', next: 'Check the sensors of the affected devices first. If they work, train a new version with recent data.' },
};

export function groupDrift(metrics: DriftMetricDto[]): DriftVersion[] {
  const groups = new Map<string, DriftVersion>();
  for (const m of metrics) {
    const group = groups.get(m.modelVersionId) ?? { id: m.modelVersionId, modelId: m.modelId, model: m.modelName, version: m.version, computedAt: m.computedAt, level: 'None', features: [], devices: [] };
    (m.deviceId ? group.devices : group.features).push(m);
    if (m.computedAt > group.computedAt) group.computedAt = m.computedAt;
    if (!m.deviceId && RANK[m.level] < RANK[group.level]) group.level = m.level;
    groups.set(m.modelVersionId, group);
  }
  const list = [...groups.values()].filter((v) => v.features.length > 0);
  list.forEach((v) => v.features.sort((a, b) => RANK[a.level] - RANK[b.level] || b.psi - a.psi));
  return list.sort((a, b) => b.computedAt.localeCompare(a.computedAt));
}

/** Range of the current values next to the expected range, both in standard deviations of the training data. */
export function rangeOf(m: DriftMetricDto): { from: number; to: number; mean: number } {
  const unit = m.baselineStd > 1e-9 ? m.baselineStd : 1e-9;
  const mean = (m.observedMean - m.baselineMean) / unit;
  const half = (m.observedStd / unit) * EXPECTED;
  return { from: mean - half, to: mean + half, mean };
}

@Component({
  selector: 'app-drift',
  imports: [LIST_UI, Tabs, Kpi, LineChart, RouterLink],
  template: `
    <app-page-header heading="Drift Detection" text="Compares what your devices measure now with the data the model was trained on.">
      @if (versions().length > 1) {
        <label class="pick">{{ 'Model version' | tr }}<select (change)="versionId.set($any($event.target).value)">@for (v of versions(); track v.id) {<option [value]="v.id" [selected]="v.id === versionId()">{{ v.model }} {{ v.version }}</option>}</select></label>
      }
    </app-page-header>
    @if (overview.data()) {
      @if (version(); as v) {
        @let verdict = verdicts[v.level];
        <div class="stack">
          <section class="banner" [class]="verdict.tone" role="status">
            <span class="banner-icon"><app-icon [name]="verdict.icon" [size]="21" /></span>
            <div><h2>{{ verdict.title | tr }} – {{ verdict.text | tr }}</h2><p>{{ (stale() ? 'No device runs this version at the moment. These are its last measurements.' : verdict.next) | tr }}</p></div>
            <div class="actions"><a class="btn" [routerLink]="['/models', v.modelId]" [queryParams]="{ version: v.id }">{{ 'Review Model' | tr }}</a>@if (v.level === 'Critical' && auth.can('models.manage')) {<a class="btn primary" routerLink="/models/upload" [queryParams]="{ model: v.modelId }">{{ 'Upload New Version' | tr }}</a>}</div>
          </section>
          <div class="kpis">
            <app-kpi label="Drift Score" icon="waves" hint="Distance between current inputs and training data (PSI). Up to 0.10 is normal, from 0.25 it is critical." [value]="score(worst()!.psi)" [tone]="tones[v.level]" [note]="(v.level === 'None' ? 'Highest of all inputs' : 'Highest: ') + (v.level === 'None' ? '' : input(worst()!.featureName))" />
            <app-kpi label="Inputs Changed" icon="activity" [value]="changed() + ' / ' + v.features.length" [tone]="changed() ? tones[v.level] : 'good'" [note]="changed() ? 'Outside the expected range' : 'All as expected'" />
            <app-kpi label="Affected Devices" icon="cpu" [value]="affected().length" [tone]="affected().length ? 'warning' : 'good'" [note]="affected().length ? groups() || 'In no group' : 'No device stands out'" />
            <app-kpi label="Last Evaluation" icon="clock" [value]="v.computedAt | as: 'ago'" [note]="(worst()!.sampleCount | as: 'count') + ' values compared'" />
          </div>
          <section class="card">
            <div class="card-head"><h2>{{ 'Training Data Compared With Current Inputs' | tr }} <app-hint text="The grey band is the range known from the training data. The blue line shows where the values are now, the dot is their average." /></h2><span class="keys"><i class="band"></i>{{ 'Expected range' | tr }}<i class="now"></i>{{ 'Current inputs' | tr }}</span></div>
            <div class="inputs" role="list">
              @for (f of shown(); track f.featureName) {
                @let r = range(f);
                <button type="button" role="listitem" [class.on]="f.featureName === feature()" [attr.aria-pressed]="f.featureName === feature()" (click)="feature.set(f.featureName)">
                  <span class="name" [title]="f.featureName">{{ input(f.featureName) | tr }}</span>
                  <span class="plot" [appTip]="'Training ' + two(f.baselineMean) + ' ± ' + two(f.baselineStd) + ', now ' + two(f.observedMean) + ' ± ' + two(f.observedStd)"><span class="band" [style.left.%]="at(-2)" [style.right.%]="100 - at(2)"></span><span class="now" [style.left.%]="at(r.from)" [style.right.%]="100 - at(r.to)"></span><i [style.left.%]="at(r.mean)"></i></span>
                  <span class="score"><strong>{{ score(f.psi) }}</strong></span>
                  <app-badge [value]="verdicts[f.level].badge" />
                </button>
              }
            </div>
            @if (v.features.length > first) {<button type="button" class="btn link more" (click)="all.set(!all())">{{ (all() ? 'Show Fewer Inputs' : 'Show All Inputs') | tr }}@if (!all()) { ({{ v.features.length }})}</button>}
          </section>
          <div class="split">
            <section class="card">
              @if (series.data()) {<app-line-chart [heading]="('Drift Over Time' | tr) + ': ' + (input(feature()) | tr)" [times]="times()" [series]="line()" [format]="score" [limit]="critical" limitLabel="Critical from" empties="No evaluation in this period." />}
              @else {<app-state [loader]="series" />}
              <div class="under"><app-tabs [options]="ranges" [(selected)]="period" /></div>
            </section>
            <section class="card">
              <h2>{{ 'Score per Device' | tr }}: {{ input(feature()) | tr }}</h2>
              <ul class="devices">
                @for (d of byDevice(); track d.deviceId) {<li><a [routerLink]="['/devices', d.deviceId]">{{ deviceName(d) }}</a><span class="muted">{{ score(d.psi) }}</span><app-badge [value]="verdicts[d.level].badge" /></li>}
                @empty {<li class="muted">{{ 'No device has enough values of its own yet. The score covers all devices together.' | tr }}</li>}
              </ul>
            </section>
          </div>
          @if (versions().length > 1) {
            <section class="card">
              <h2>{{ 'All Monitored Versions' | tr }}</h2>
              <div class="table-wrap"><table>
                <thead><tr><th>{{ 'Model' | tr }}</th><th>{{ 'Version' | tr }}</th><th>{{ 'Status' | tr }}</th><th class="num">{{ 'Drift Score' | tr }}</th><th>{{ 'Last Evaluation' | tr }}</th></tr></thead>
                <tbody>@for (o of versions(); track o.id) {<tr class="go" [class.chosen]="o.id === v.id" (click)="versionId.set(o.id)"><td>{{ o.model }}</td><td><span class="ver">{{ o.version }}</span></td><td><app-badge [value]="verdicts[o.level].badge" /></td><td class="num">{{ score(highest(o)) }}</td><td class="nowrap">{{ o.computedAt | as: 'ago' }}</td></tr>}</tbody>
              </table></div>
            </section>
          }
        </div>
      } @else {<div class="card"><app-empty icon="waves" heading="No drift evaluation yet" text="It starts a few minutes after a model with training statistics runs on your devices." /></div>}
    } @else {<div class="card"><app-state [loader]="overview" [lines]="8" /></div>}
  `,
  styles: `
    .pick { display: flex; align-items: center; gap: 9px; color: var(--muted); font-size: 13px; font-weight: 500; }
    .banner .actions { flex: none; align-self: center; }
    .keys { display: flex; align-items: center; gap: 7px; color: var(--muted); font-size: 12.5px; }
    .keys i { width: 18px; height: 10px; border-radius: 3px; }
    .keys .now { margin-left: 12px; height: 4px; background: var(--series-1); }
    .keys .band, .plot .band { background: color-mix(in srgb, var(--fill-neutral) 30%, transparent); }
    .inputs { display: grid; gap: 2px; margin: 0 -8px 6px; }
    .inputs button { display: grid; grid-template-columns: minmax(110px, 170px) minmax(120px, 1fr) 52px 104px; gap: 18px; align-items: center; padding: 8px; border: 0; border-radius: 9px; background: none; color: var(--text); font: inherit; text-align: left; cursor: pointer; transition: background .14s; }
    .inputs button:hover { background: var(--sunken); }
    .inputs button.on { background: var(--accent-soft); }
    .name { font-weight: 500; font-size: 13.5px; overflow: hidden; text-overflow: ellipsis; }
    .score { text-align: right; font-size: 13.5px; font-variant-numeric: tabular-nums; }
    .plot { position: relative; height: 22px; touch-action: auto; }
    .plot::before { content: ''; position: absolute; inset: 10.5px 0 auto; height: 1px; background: var(--line); }
    .plot span { position: absolute; border-radius: 4px; transition: left .5s var(--ease), right .5s var(--ease); }
    .plot .band { inset-block: 3px; }
    .plot .now { top: 9px; height: 4px; border-radius: 2px; background: var(--series-1); min-width: 4px; }
    .plot i { position: absolute; top: 5px; width: 12px; height: 12px; margin-left: -6px; border-radius: 50%; background: var(--series-1); border: 2px solid var(--surface); transition: left .5s var(--ease); }
    .more { margin-left: -6px; }
    .under { margin-top: 12px; }
    .devices { list-style: none; margin: 0; padding: 0; max-height: 290px; overflow: auto; }
    .devices li { display: flex; align-items: center; gap: 12px; padding: 9px 0; border-top: 1px solid var(--line); font-size: 13.5px; font-variant-numeric: tabular-nums; }
    .devices li:first-child { border: 0; padding-top: 0; }
    .devices a { flex: 1; min-width: 0; overflow: hidden; text-overflow: ellipsis; color: var(--text); font-weight: 500; }
    @media (max-width: 640px) { .inputs button { grid-template-columns: 1fr auto auto; gap: 6px 12px; } .inputs .plot { grid-column: 1 / -1; grid-row: 2; } }
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class Drift {
  readonly auth = inject(AuthService);
  private readonly api = inject(ApiClient);
  readonly ranges = RANGES;
  readonly verdicts = VERDICT;
  readonly tones = { None: 'good', Warning: 'warning', Critical: 'critical' } as const;
  readonly critical = CRITICAL;
  readonly first = 8;
  readonly period = signal('1h');
  readonly all = signal(false);
  readonly overview = new Loader(() => this.api.get<DriftMetricDto[]>('drift')).load().every(20);
  private readonly fleet = new Loader(() => this.api.get<Page<DeviceSummaryDto>>('devices', { pageSize: 200 }));
  readonly versions = computed(() => groupDrift(this.overview.data() ?? []));
  /** The newest version until the reader chooses another. */
  readonly versionId = linkedSignal<string, string>({ source: () => this.versions()[0]?.id ?? '', computation: (id, old) => (old && this.versions().some((v) => v.id === old.value) ? old.value : id) });
  readonly version = computed(() => this.versions().find((v) => v.id === this.versionId()));
  readonly worst = computed(() => this.version()?.features.reduce((a, b) => (b.psi > a.psi ? b : a)));
  readonly feature = linkedSignal<string | undefined, string>({ source: () => this.versionId() && this.version()?.features[0]?.featureName, computation: (name, old) => (old && this.version()?.features.some((f) => f.featureName === old.value) ? old.value : (name ?? '')) });
  readonly shown = computed(() => (this.all() ? this.version()!.features : this.version()!.features.slice(0, this.first)));
  readonly changed = computed(() => this.version()?.features.filter((f) => f.level !== 'None').length ?? 0);
  readonly stale = computed(() => Date.now() - Date.parse(this.version()!.computedAt) > STALE_MS);
  readonly affected = computed(() => [...new Set((this.version()?.devices ?? []).filter((d) => d.level !== 'None').map((d) => d.deviceId!))]);
  readonly groups = computed(() => {
    const ids = this.affected();
    return [...new Set((this.fleet.data()?.items ?? []).filter((d) => ids.includes(d.id)).flatMap((d) => d.groups.map((g) => g.name)))].slice(0, 2).join(', ');
  });
  /** Both ends of the comparison, in standard deviations: wide enough for the largest change, but readable. */
  private readonly span = computed(() => Math.min(12, Math.max(4, ...(this.version()?.features ?? []).map((f) => { const r = rangeOf(f); return Math.max(Math.abs(r.from), Math.abs(r.to)); }))));
  readonly series: Loader<DriftMetricDto[]> = new Loader(() => this.api.get<DriftMetricDto[]>(`drift/models/${this.version()!.modelId}`, { versionId: this.versionId(), ...since(this.period()) }));
  private readonly measured = computed(() => (this.series.data() ?? []).filter((m) => m.featureName === this.feature() && !m.deviceId).sort((a, b) => a.windowEnd.localeCompare(b.windowEnd)));
  readonly times = computed(() => this.measured().map((m) => m.windowEnd));
  readonly line = computed(() => [{ name: 'Drift score', values: this.measured().map((m) => m.psi) }]);
  readonly byDevice = computed(() => (this.version()?.devices ?? []).filter((d) => d.featureName === this.feature()).sort((a, b) => b.psi - a.psi));
  readonly range = rangeOf;
  readonly input = sensor;

  constructor() {
    if (this.auth.can('devices.read')) this.fleet.load();
    effect(() => {
      this.period();
      if (this.versionId()) untracked(() => this.series.load());
    });
  }

  /** Place of a value on the comparison, 0 to 100. */
  at = (sigma: number): number => ((Math.max(-this.span(), Math.min(this.span(), sigma)) + this.span()) / (2 * this.span())) * 100;
  highest = (v: DriftVersion): number => Math.max(...v.features.map((f) => f.psi));
  deviceName = (d: DriftMetricDto): string => this.fleet.data()?.items.find((x) => x.id === d.deviceId)?.name ?? d.deviceCode ?? '';
  score = (v: number): string => (v >= 10 ? v.toFixed(0) : fixed(v, 2));
  two = (v: number): string => fixed(v, 2);
}
