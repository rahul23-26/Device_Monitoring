import { ChangeDetectionStrategy, Component, WritableSignal, computed, inject, signal } from '@angular/core';
import { ApiClient } from '../../core/api-client';
import { AiUsageDto, ReportInfoDto } from '../../core/api.models';
import { AuthService } from '../../core/auth.service';
import { save } from '../../core/download';
import { AsPipe } from '../../core/format';
import { Loader } from '../../core/loader';
import { Bars } from '../../shared/charts';
import { Feedback } from '../../shared/dialogs';
import { Kpi, PageHeader, State } from '../../shared/ui';

const DAY_MS = 86_400_000;
const day = (d: Date) => new Date(d.getTime() - d.getTimezoneOffset() * 60_000).toISOString().slice(0, 10);

@Component({
  selector: 'app-reports',
  imports: [PageHeader, State, Kpi, Bars, AsPipe],
  template: `
    <app-page-header heading="Reports" text="The period applies to the figures and to every file.">
      <label>From <input type="date" [value]="from()" [max]="to()" (change)="period(from, $any($event.target).value)" /></label>
      <label>to <input type="date" [value]="to()" [min]="from()" (change)="period(to, $any($event.target).value)" /></label>
    </app-page-header>
    <div class="stack">
      @if (auth.can('telemetry.read')) {
        @if (usage.data(); as u) {
          <div class="kpis">
            <app-kpi label="Inference requests" [value]="(u.inferences | as: 'count')" [note]="u.devices + ' device(s)'" />
            <app-kpi label="Cost at the edge" [value]="money(u.edgeCost)" note="Data transfer and gateways" />
            <app-kpi label="Same work in a cloud" [value]="money(u.cloudCost)" note="Raw data transfer and requests" />
            <app-kpi label="Saved" [value]="money(u.saved)" note="In this period" />
            <app-kpi label="AI assistant" [value]="usd(u.assistant.costUsd)" [note]="u.assistant.requests + ' question(s), ' + ((u.assistant.inputTokens + u.assistant.outputTokens) | as: 'count') + ' tokens'" />
          </div>
          <section class="card">
            <h2>AI use and cost per model version</h2>
            @if (u.models.length) {
              <app-bars [items]="cost()" [format]="money" />
              <p class="muted note">Assumed prices: {{ money(u.cloudPer1000Inferences) }} per 1,000 cloud requests, {{ money(u.transferPerGb) }} per GB sent, {{ money(u.edgeDevicePerMonth) }} per gateway and month. They can be changed in the system configuration.</p>
              <div class="table-wrap"><table>
                <thead><tr><th>Model version</th><th class="num">Devices</th><th class="num">Requests</th><th class="num">Errors</th><th class="num">Anomalies</th><th class="num">Average latency</th><th class="num">Raw data</th><th class="num">Sent</th><th class="num">Edge cost</th><th class="num">Cloud cost</th></tr></thead>
                <tbody>@for (m of u.models; track m.modelVersionId) {<tr><td>{{ m.modelName }} {{ m.version }}</td><td class="num">{{ m.devices }}</td><td class="num">{{ m.inferences | as: 'count' }}</td><td class="num">{{ m.failures | as: 'count' }}</td><td class="num">{{ m.anomalies | as: 'count' }}</td><td class="num">{{ m.latencyAvgMs | as: 'ms' }}</td><td class="num">{{ m.rawBytes | as: 'bytes' }}</td><td class="num">{{ m.uploadedBytes | as: 'bytes' }}</td><td class="num">{{ money(m.edgeTransferCost) }}</td><td class="num">{{ money(m.cloudCost) }}</td></tr>}</tbody>
              </table></div>
            } @else {<p class="muted">No device sent results in this period.</p>}
          </section>
        } @else {<div class="card"><app-state [loader]="usage" /></div>}
      }
      <section class="card">
        <h2>Files for spreadsheets</h2>
        @if (reports.data(); as list) {
          <div class="table-wrap"><table><tbody>
            @for (r of list; track r.name) {<tr><td>{{ r.title }}<small>{{ r.description }}</small></td><td class="num"><button type="button" class="btn small" [disabled]="busy() === r.name" [attr.aria-label]="'Download ' + r.title" (click)="download(r)">Download CSV</button></td></tr>}
          </tbody></table></div>
        } @else {<app-state [loader]="reports" />}
      </section>
    </div>
  `,
  styles: `label { color: var(--muted); } .note { margin: 12px 0; }`,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class Reports {
  readonly auth = inject(AuthService);
  private readonly api = inject(ApiClient);
  private readonly feedback = inject(Feedback);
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
