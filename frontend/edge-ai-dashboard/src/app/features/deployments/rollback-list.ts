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
    <app-page-header heading="Rollback History" text="Every time devices returned to a previous version: what went wrong, and how quickly they recovered. The limit is 2 minutes." />
    <section class="card">
      <app-toolbar [list]="list" placeholder="Search deployments">
        <app-filter [list]="list" name="trigger" label="Started By" [options]="[{ value: 'Auto', label: 'Platform (automatic)' }, { value: 'Manual', label: 'A person' }]" />
        <app-filter [list]="list" name="status" label="Recovery Status" [options]="states" />
      </app-toolbar>
      @if (list.data()) {
        @if (list.total() > 0) {
          <div class="table-wrap"><table>
            <thead><tr><th>{{ 'Deployment' | tr }}</th><th>{{ 'What Went Wrong' | tr }}</th><th>{{ 'Version' | tr }}</th><th>{{ 'Recovery Status' | tr }}</th><th class="num">{{ 'Devices Restored' | tr }}</th><th class="num">{{ 'Recovery Time' | tr }}</th><th>{{ 'Detected' | tr }}</th></tr></thead>
            <tbody>
              @for (r of list.items(); track r.id) {
                <tr>
                  <td><a [routerLink]="['/deployments', r.campaignId]">{{ r.campaignName }}</a><small>{{ (r.triggerType === 'Auto' ? 'Automatic rollback' : 'Started by a person') | tr }}</small></td>
                  <td class="why">{{ r.triggerReason | as: 'plain' }}</td>
                  <td class="nowrap"><span class="ver">{{ r.fromVersion }}</span> <app-icon class="to" name="arrow-right" [size]="14" /> @if (r.toVersion) {<span class="ver">{{ r.toVersion }}</span>} @else {<span class="muted">{{ 'previous' | tr }}</span>}</td>
                  <td><app-badge [value]="r.status" [text]="words[r.status]" /></td>
                  <td class="num">{{ r.devicesRolledBack + ' of ' + r.devicesTotal | tr }}</td>
                  <td class="num nowrap">{{ r.durationMs == null ? ('Running' | tr) : span(r.durationMs / 1000) }}<small>{{ (r.withinSla === false ? 'Over the limit' : r.withinSla ? 'Within the limit' : '') | tr }}</small></td>
                  <td class="nowrap" [appTip]="r.detectedAt | as: 'date'">{{ r.detectedAt | as: 'ago' }}</td>
                </tr>
              }
            </tbody>
          </table></div>
          <app-pager [list]="list" />
        } @else if (list.filtered()) {<app-empty icon="search" heading="No rollback matches" text="Change the search or clear the filters." />}
        @else {<app-empty icon="shield" heading="No rollbacks so far" text="Every deployment has worked as planned. If one fails, the platform restores the previous version and records it here." />}
      } @else {<app-state [loader]="list" />}
    </section>
  `,
  styles: `.why { min-width: 220px; } .to { color: var(--muted); margin: 0 2px; }`,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class RollbackList {
  readonly list = new ListLoader<RollbackRecordDto>('rollbacks').load().every(10);
  readonly span = duration;
  readonly words: Record<string, string> = { InProgress: 'Restoring', Completed: 'Recovered', PartiallyCompleted: 'Partly recovered', Failed: 'Not recovered' };
  readonly states = Object.entries(this.words).map(([value, label]) => ({ value, label }));
}
