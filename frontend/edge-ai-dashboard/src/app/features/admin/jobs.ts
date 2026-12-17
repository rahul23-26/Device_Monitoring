import { ChangeDetectionStrategy, Component, inject } from '@angular/core';
import { ApiClient } from '../../core/api-client';
import { JobStatusDto } from '../../core/api.models';
import { Loader } from '../../core/loader';
import { SectionTabs } from '../../layout/section-tabs';
import { LIST_UI } from '../../shared/ui';

const NAMES: Record<string, string> = {
  'anomaly-reviews': 'Collect Anomalies', 'device-health': 'Check Device Health', drift: 'Detect Drift', presence: 'Detect Offline Devices', retention: 'Clean Up Old Data', rollouts: 'Control Deployments', webhooks: 'Deliver Notifications',
};

@Component({
  selector: 'app-jobs',
  imports: [LIST_UI, SectionTabs],
  template: `
    <app-page-header heading="Settings" text="Work the platform does by itself. The counters start again when the platform restarts." />
    <app-section-tabs of="/settings" />
    <section class="card">
      @if (jobs.data(); as list) {
        <div class="table-wrap"><table>
          <thead><tr><th>{{ 'Job' | tr }}</th><th>{{ 'State' | tr }}</th><th>{{ 'Runs Every' | tr }}</th><th>{{ 'Last Run' | tr }}</th><th class="num">{{ 'Runs' | tr }}</th><th class="num">{{ 'Failures' | tr }}</th><th>{{ 'Last Result' | tr }}</th></tr></thead>
          <tbody>@for (j of list; track j.name) {
            <tr><td><strong>{{ names[j.name] ?? (j.name.replaceAll('-', ' ') | as: 'words') | tr }}</strong><small>{{ j.description | as: 'plain' }}</small></td><td><app-badge [value]="state(j)" /></td><td class="nowrap">{{ j.intervalSeconds | as: 'duration' }}</td><td class="nowrap">{{ j.lastRunAt | as: 'ago' }}<small>{{ 'took' | tr }} {{ j.lastDurationMs | as: 'ms' }}</small></td><td class="num">{{ j.runs | as: 'count' }}</td><td class="num">{{ j.failures }}</td><td>{{ j.lastResult | as: 'plain' }}@if (j.lastError) {<small>{{ j.lastFailureAt | as: 'ago' }}: {{ j.lastError }}</small>}</td></tr>
          }</tbody>
        </table></div>
      } @else {<app-state [loader]="jobs" [lines]="7" />}
    </section>
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class Jobs {
  private readonly api = inject(ApiClient);
  readonly names: Partial<typeof NAMES> = NAMES;
  readonly jobs = new Loader(() => this.api.get<JobStatusDto[]>('system/jobs')).load().every(10);
  readonly state = (j: JobStatusDto) => jobState(j, Date.now());
}

/** A job is late after three missed runs. */
export function jobState(j: JobStatusDto, now: number): 'Waiting' | 'Failed' | 'Late' | 'Healthy' {
  if (!j.lastRunAt) return 'Waiting';
  if (j.lastFailureAt && Date.parse(j.lastFailureAt) >= Date.parse(j.lastRunAt)) return 'Failed';
  return now - Date.parse(j.lastRunAt) > Math.max(j.intervalSeconds * 3, 30) * 1000 ? 'Late' : 'Healthy';
}
