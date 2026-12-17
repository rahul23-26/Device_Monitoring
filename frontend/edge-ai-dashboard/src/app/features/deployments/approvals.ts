import { ChangeDetectionStrategy, Component, inject } from '@angular/core';
import { RouterLink } from '@angular/router';
import { ApprovalDto } from '../../core/api.models';
import { AuthService } from '../../core/auth.service';
import { ListLoader } from '../../core/loader';
import { LIST_UI } from '../../shared/ui';
import { Decisions } from './decisions';

@Component({
  selector: 'app-approvals',
  imports: [LIST_UI, RouterLink],
  template: `
    <app-page-header heading="Approvals" text="A rollout reaches devices only after a second person agreed. Nobody can approve a rollout they prepared." />
    <section class="card">
      <app-toolbar [list]="list" placeholder="Search rollouts"><app-filter [list]="list" name="status" label="Status" [options]="['Pending', 'Approved', 'Rejected', 'Withdrawn']" /></app-toolbar>
      @if (list.data()) {
        @if (list.total() > 0) {
          <div class="table-wrap"><table>
            <thead><tr><th>Rollout</th><th>Asked by</th><th>Status</th><th>Decision</th><th></th></tr></thead>
            <tbody>@for (a of list.items(); track a.id) {
              <tr>
                <td><a [routerLink]="['/deployments', a.entityId]">{{ a.summary }}</a><small>{{ a.requestComment }}</small></td>
                <td>{{ a.requestedByName }}<small>{{ a.requestedAt | as: 'ago' }}</small></td>
                <td><app-badge [value]="a.status" /></td>
                <td>{{ a.decidedByName || '–' }}<small>{{ a.decisionComment }}</small></td>
                <td>@if (a.status === 'Pending') {
                  @if (a.requestedBy === auth.user()?.id) {<button type="button" class="btn small" (click)="withdraw(a)">Withdraw</button>}
                  @else if (auth.can('deployments.approve')) {<div class="actions"><button type="button" class="btn small primary" (click)="approve(a)">Approve</button><button type="button" class="btn small" (click)="reject(a)">Reject</button></div>}
                }</td>
              </tr>
            }</tbody>
          </table></div>
          <app-pager [list]="list" />
        } @else {<app-empty heading="No requests" [text]="list.filtered() ? 'Change the search or the filter.' : 'A request appears here when someone asks to start a rollout.'" />}
      } @else {<app-state [loader]="list" />}
    </section>
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class Approvals {
  readonly auth = inject(AuthService);
  private readonly decisions = inject(Decisions);
  readonly list = new ListLoader<ApprovalDto>('approvals').load().every(20);
  private readonly reload = () => void this.list.load();

  approve = (a: ApprovalDto) => this.decisions.approve(a, this.reload);
  reject = (a: ApprovalDto) => this.decisions.reject(a, this.reload);
  withdraw = (a: ApprovalDto) => this.decisions.withdraw(a, this.reload);
}
