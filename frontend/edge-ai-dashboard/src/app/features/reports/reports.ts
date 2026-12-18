import { ChangeDetectionStrategy, Component, WritableSignal, computed, inject, signal } from '@angular/core';
import { ApiClient } from '../../core/api-client';
import { AiUsageDto, ReportInfoDto } from '../../core/api.models';
import { AuthService } from '../../core/auth.service';
import { save } from '../../core/download';
import { Loader } from '../../core/loader';
import { Bars } from '../../shared/charts';
import { Feedback } from '../../shared/dialogs';
import { Kpi, LIST_UI } from '../../shared/ui';

const DAY_MS = 86_400_000;
const day = (d: Date) => new Date(d.getTime() - d.getTimezoneOffset() * 60_000).toISOString().slice(0, 10);

/** Names and symbols of the files; the platform supplies the list. */
const FILES: Record<string, { icon: string; title: string; text: string }> = {
  devices: { icon: 'cpu', title: 'Device Fleet', text: 'Every device with its type, groups, status and installed model.' },
  deployments: { icon: 'rocket', title: 'Deployments', text: 'All deployments of the period with result and duration.' },
  rollbacks: { icon: 'undo', title: 'Rollbacks', text: 'What went wrong, and how fast the previous version was restored.' },
  approvals: { icon: 'check-square', title: 'Approvals', text: 'Who asked, who decided, when and why.' },
  'ai-usage': { icon: 'bar-chart', title: 'AI Use and Cost', text: 'Predictions, errors, data volume and cost of each model version.' },
  reviews: { icon: 'eye', title: 'Reviewed Anomalies', text: 'Anomalies with the decision of a person, ready to train a new version.' },
  audit: { icon: 'logs', title: 'Audit Logs', text: 'Every recorded action of the period.' },
};

@Component({
  selector: 'app-reports',
  imports: [LIST_UI, Kpi, Bars],
  template: `
    <app-page-header heading="Reports" text="What your edge AI costs and saves, and files for your own analysis.">
      <label class="day">{{ 'From' | tr }} <input type="date" [value]="from()" [max]="to()" (change)="period(from, $any($event.target).value)" /></label>
      <label class="day">{{ 'to' | tr }} <input type="date" [value]="to()" [min]="from()" (change)="period(to, $any($event.target).value)" /></label>
    </app-page-header>
    <div class="stack">
      @if (auth.can('telemetry.read')) {
        @if (usage.data(); as u) {
          <div class="kpis">
            <app-kpi label="Inferences" icon="zap" [value]="u.inferences | as: 'count'" [note]="u.devices + (u.devices === 1 ? ' device' : ' devices')" />
            <app-kpi label="Cost at the Edge" icon="cpu" [value]="money(u.edgeCost)" note="Data transfer and devices" />
            <app-kpi label="Same Work in the Cloud" icon="cloud" [value]="money(u.cloudCost)" note="At the prices below" />
            <app-kpi label="Saved" icon="trending-up" [value]="money(u.saved)" [tone]="u.saved > 0 ? 'good' : ''" note="In this period" />
            <app-kpi label="AI Assistant" icon="sparkles" [value]="usd(u.assistant.costUsd)" [note]="u.assistant.requests + (u.assistant.requests === 1 ? ' question' : ' questions')" />
          </div>
          <section class="card">
            <h2>{{ 'Edge Compared With Cloud' | tr }}</h2>
            @if (u.models.length) {
              <app-bars [items]="cost()" [format]="money" />
              <p class="support note">{{ 'Assumed prices' | tr }}: {{ money(u.cloudPer1000Inferences) }} {{ 'for 1,000 cloud predictions' | tr }}, {{ money(u.transferPerGb) }} {{ 'for each GB sent' | tr }}, {{ money(u.edgeDevicePerMonth) }} {{ 'for each device and month' | tr }}. {{ 'You can change them in the settings.' | tr }}</p>
              <div class="table-wrap"><table>
                <thead><tr><th>{{ 'Model' | tr }}</th><th class="num">{{ 'Devices' | tr }}</th><th class="num">{{ 'Inferences' | tr }}</th><th class="num">{{ 'Errors' | tr }}</th><th class="num">{{ 'Average Latency' | tr }}</th><th class="num">{{ 'Sensor Data' | tr }}</th><th class="num">{{ 'Sent' | tr }}</th><th class="num">{{ 'Edge Cost' | tr }}</th><th class="num">{{ 'Cloud Cost' | tr }}</th></tr></thead>
                <tbody>@for (m of u.models; track m.modelVersionId) {<tr><td>{{ m.modelName }} <span class="ver">{{ m.version }}</span></td><td class="num">{{ m.devices }}</td><td class="num">{{ m.inferences | as: 'count' }}</td><td class="num">{{ m.failures | as: 'count' }}</td><td class="num">{{ m.latencyAvgMs | as: 'ms' }}</td><td class="num">{{ m.rawBytes | as: 'bytes' }}</td><td class="num">{{ m.uploadedBytes | as: 'bytes' }}</td><td class="num">{{ money(m.edgeTransferCost) }}</td><td class="num">{{ money(m.cloudCost) }}</td></tr>}</tbody>
              </table></div>
            } @else {<app-empty icon="bar-chart" heading="No activity in this period" text="Choose a longer period to see use and cost." />}
          </section>
        } @else {<div class="card"><app-state [loader]="usage" /></div>}
      }
      <section class="card">
        <h2>{{ 'Download for Excel' | tr }}</h2>
        @if (reports.data(); as list) {
          <ul class="files">@for (r of list; track r.name) {
            <li><span class="tile"><app-icon [name]="files[r.name]?.icon ?? 'file-text'" [size]="18" /></span><div><strong>{{ files[r.name]?.title ?? r.title | tr }}</strong><small>{{ files[r.name]?.text ?? r.description | tr }}</small></div><button type="button" class="btn small" [disabled]="busy() === r.name" [attr.aria-label]="('Download' | tr) + ' ' + (files[r.name]?.title ?? r.title | tr)" (click)="download(r)"><app-icon [name]="busy() === r.name ? 'loader' : 'download'" [spin]="busy() === r.name" [size]="14" />CSV</button></li>
          }</ul>
        } @else {<app-state [loader]="reports" />}
      </section>
    </div>
  `,
  styles: `
    .day { display: inline-flex; align-items: center; gap: 8px; color: var(--muted); font-size: 13px; }
    .note { margin: 14px 0; }
    .files { list-style: none; margin: 0; padding: 0; display: grid; gap: 12px; grid-template-columns: repeat(auto-fill, minmax(min(100%, 380px), 1fr)); }
    .files li { display: flex; align-items: center; gap: 14px; padding: 13px 14px; border: 1px solid var(--line); border-radius: 11px; }
    .files div { flex: 1; min-width: 0; }
    .files strong { display: block; font-size: 13.5px; }
    .files small { color: var(--muted); }
    .tile { display: grid; place-items: center; width: 38px; height: 38px; border-radius: 10px; background: var(--accent-soft); color: var(--accent); flex: none; }
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class Reports {
  readonly auth = inject(AuthService);
  private readonly api = inject(ApiClient);
  private readonly feedback = inject(Feedback);
  readonly files: Partial<typeof FILES> = FILES;
  readonly from = signal(day(new Date(Date.now() - 29 * DAY_MS)));
  readonly to = signal(day(new Date()));
  readonly busy = signal('');
  readonly usage = new Loader(() => this.api.get<AiUsageDto>('reports/ai-usage', this.range()));
  readonly reports = new Loader(() => this.api.get<ReportInfoDto[]>('reports')).load();
  readonly cost = computed(() => {
    const u = this.usage.data();
    return u ? [{ name: 'At the edge', value: u.edgeCost }, { name: 'In a cloud service', value: u.cloudCost }] : [];
  });
  readonly usd = (value: number): string => new Intl.NumberFormat('en-US', { style: 'currency', currency: 'USD', minimumFractionDigits: 2, maximumFractionDigits: 4 }).format(value);
  readonly money = (value: number): string => {
    const digits = value !== 0 && Math.abs(value) < 1 ? 4 : 2;
    return new Intl.NumberFormat('en-IN', { style: 'currency', currency: this.usage.data()?.currency ?? 'INR', minimumFractionDigits: 2, maximumFractionDigits: digits }).format(value);
  };

  constructor() {
    if (this.auth.can('telemetry.read')) this.usage.load();
  }

  period(field: WritableSignal<string>, value: string): void {
    if (!value) return;
    field.set(value);
    if (this.auth.can('telemetry.read')) this.usage.load();
  }

  download(r: ReportInfoDto): void {
    this.busy.set(r.name);
    this.api.download(`reports/${r.name}.csv?${new URLSearchParams(this.range())}`).subscribe({
      next: (blob) => {
        this.busy.set('');
        save(blob, `edgeai-${r.name}-${this.from()}-${this.to()}.csv`);
        this.feedback.done('Report downloaded');
      },
      error: (e) => {
        this.busy.set('');
        this.feedback.failed(e);
      },
    });
  }

  /** The last day is included. */
  private range(): { from: string; to: string } {
    return { from: new Date(`${this.from()}T00:00:00`).toISOString(), to: new Date(`${this.to()}T23:59:59.999`).toISOString() };
  }
}
