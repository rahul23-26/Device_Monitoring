import { ChangeDetectionStrategy, Component, inject } from '@angular/core';
import { RouterLink } from '@angular/router';
import { CampaignDto } from '../../core/api.models';
import { AuthService } from '../../core/auth.service';
import { ListLoader } from '../../core/loader';
import { LIST_UI } from '../../shared/ui';

export const healthyTargets = (c: CampaignDto): number => c.waves.reduce((sum, w) => sum + (w.byStatus['Healthy'] ?? 0), 0);

@Component({
  selector: 'app-campaign-list',
  imports: [LIST_UI, RouterLink],
  template: `
    <app-page-header heading="Deployment campaigns" text="Staged rollouts: first a small canary group, then every device.">
      @if (auth.can('deployments.manage')) {
        <a class="btn primary" routerLink="/deployments/new">New campaign</a>
      }
    </app-page-header>
    <section class="card">
      <app-toolbar [list]="list" placeholder="Search campaigns">
        <app-filter [list]="list" name="status" label="Status" [options]="['Draft', 'Scheduled', 'Canary', 'InProgress', 'Paused', 'Successful', 'RollingBack', 'RolledBack', 'Failed', 'Cancelled']" />
      </app-toolbar>
      @if (list.data()) {
        @if (list.total() > 0) {
          <div class="table-wrap">
            <table>
              <thead><tr><th appSort="name" [list]="list">Campaign</th><th>Model version</th><th>Groups</th><th appSort="status" [list]="list">Status</th><th class="num">Updated devices</th><th appSort="startedAt" [list]="list">Started</th><th appSort="createdAt" [list]="list">Created</th></tr></thead>
              <tbody>
                @for (c of list.items(); track c.id) {
                  <tr>
                    <td><a [routerLink]="['/deployments', c.id]">{{ c.name }}</a><small>{{ c.failureReason }}</small></td>
                    <td>{{ c.modelName }} {{ c.version }}</td><td>@for (g of c.groups; track g.id) {{{ g.name }}{{ $last ? '' : ', ' }}}</td><td><app-badge [value]="c.status" /></td>
                    <td class="num">{{ healthy(c) }} of {{ c.targetsTotal }}</td><td class="nowrap">{{ c.startedAt | as: 'ago' }}</td><td class="nowrap">{{ c.createdAt | as: 'ago' }}</td>
                  </tr>
                }
              </tbody>
            </table>
          </div>
          <app-pager [list]="list" />
        } @else if (list.filtered()) {
          <app-empty heading="No campaign matches" text="Change the search or the filters." />
        } @else {
          <app-empty heading="No campaigns yet" text="Create a campaign to send a released model version to device groups." />
        }
      } @else {
        <app-state [loader]="list" />
      }
    </section>
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class CampaignList {
  readonly auth = inject(AuthService);
  readonly list = new ListLoader<CampaignDto>('deployments').load().every(5);
  readonly healthy = healthyTargets;
}
