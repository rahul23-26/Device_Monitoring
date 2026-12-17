import { ChangeDetectionStrategy, Component } from '@angular/core';
import { RouterLink } from '@angular/router';
import { RollbackRecordDto } from '../../core/api.models';
import { duration } from '../../core/format';
import { ListLoader } from '../../core/loader';
import { LIST_UI } from '../../shared/ui';

@Component({
  selector: 'app-rollback-list',
  imports: [LIST_UI, RouterLink],
  template: `
    <app-page-header heading="Rollback history" text="Every return to a previous version, with its cause and how long it took. The limit is 2 minutes." />
    <section class="card">
      <app-toolbar [list]="list" placeholder="Search campaigns">
        <app-filter [list]="list" name="trigger" label="Trigger" [options]="[{ value: 'Auto', label: 'Automatic' }, { value: 'Manual', label: 'Manual' }]" />
        <app-filter [list]="list" name="status" label="Status" [options]="['InProgress', 'Completed', 'PartiallyCompleted', 'Failed']" />
      </app-toolbar>
      @if (list.data()) {
        @if (list.total() > 0) {
          <div class="table-wrap"><table>
            <thead><tr><th>Campaign</th><th>Cause</th><th>Versions</th><th>Status</th><th class="num">Devices restored</th><th class="num">Duration</th><th>Found</th></tr></thead>
            <tbody>
              @for (r of list.items(); track r.id) {
                <tr><td><a [routerLink]="['/deployments', r.campaignId]">{{ r.campaignName }}</a></td><td>{{ r.triggerType === 'Auto' ? 'Automatic' : 'Manual' }}<small>{{ r.triggerReason }}</small></td><td>{{ r.fromVersion }} → {{ r.toVersion || 'previous' }}</td><td><app-badge [value]="r.status" /></td>
                  <td class="num">{{ r.devicesRolledBack }} of {{ r.devicesTotal }}</td><td class="num">{{ r.durationMs == null ? 'Running' : span(r.durationMs / 1000) }}<small>{{ r.withinSla === false ? 'Over the limit' : r.withinSla ? 'Within the limit' : '' }}</small></td><td class="nowrap">{{ r.detectedAt | as: 'date' }}</td></tr>
              }
            </tbody>
          </table></div>
          <app-pager [list]="list" />
        } @else {<app-empty heading="No rollbacks" [text]="list.filtered() ? 'Change the filters.' : 'No version had to be rolled back so far.'" />}
      } @else {<app-state [loader]="list" />}
    </section>
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class RollbackList {
  readonly list = new ListLoader<RollbackRecordDto>('rollbacks').load().every(10);
  readonly span = duration;
}
