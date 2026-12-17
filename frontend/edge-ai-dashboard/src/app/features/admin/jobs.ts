import { ChangeDetectionStrategy, Component, inject } from '@angular/core';
import { ApiClient } from '../../core/api-client';
import { JobStatusDto } from '../../core/api.models';
import { AsPipe } from '../../core/format';
import { Loader } from '../../core/loader';
import { Badge, PageHeader, State } from '../../shared/ui';

@Component({
  selector: 'app-jobs',
  imports: [PageHeader, State, Badge, AsPipe],
  template: `
    <app-page-header heading="Background jobs" text="Work the platform does by itself. The counters start again when the platform restarts." />
    <section class="card">
      @if (jobs.data(); as list) {
        <div class="table-wrap"><table>
          <thead><tr><th>Job</th><th>State</th><th class="num">Every</th><th>Last run</th><th class="num">Took</th><th class="num">Runs</th><th class="num">Failures</th><th>Last result</th></tr></thead>
          <tbody>@for (j of list; track j.name) {
            <tr><td>{{ j.name.replaceAll('-', ' ') | as: 'words' }}<small>{{ j.description }}</small></td><td><app-badge [value]="state(j)" /></td><td class="num nowrap">{{ j.intervalSeconds | as: 'duration' }}</td><td class="nowrap">{{ j.lastRunAt | as: 'ago' }}</td><td class="num nowrap">{{ j.lastDurationMs | as: 'ms' }}</td><td class="num">{{ j.runs | as: 'count' }}</td><td class="num">{{ j.failures }}</td><td>{{ j.lastResult || '–' }}@if (j.lastError) {<small>{{ j.lastFailureAt | as: 'ago' }}: {{ j.lastError }}</small>}</td></tr>
          }</tbody>
        </table></div>
      } @else {<app-state [loader]="jobs" />}
    </section>
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class Jobs {
  private readonly api = inject(ApiClient);
  readonly jobs = new Loader(() => this.api.get<JobStatusDto[]>('system/jobs')).load().every(10);
  readonly state = (j: JobStatusDto) => jobState(j, Date.now());
}

/** A job is late after three missed runs. */
export function jobState(j: JobStatusDto, now: number): 'Waiting' | 'Failed' | 'Late' | 'Healthy' {
  if (!j.lastRunAt) return 'Waiting';
  if (j.lastFailureAt && Date.parse(j.lastFailureAt) >= Date.parse(j.lastRunAt)) return 'Failed';
  return now - Date.parse(j.lastRunAt) > Math.max(j.intervalSeconds * 3, 30) * 1000 ? 'Late' : 'Healthy';
}
