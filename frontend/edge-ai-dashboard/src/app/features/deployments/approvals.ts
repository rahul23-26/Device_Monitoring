import { ChangeDetectionStrategy, Component, inject } from '@angular/core';
import { RouterLink } from '@angular/router';
import { ApprovalDto } from '../../core/api.models';
import { AuthService } from '../../core/auth.service';
import { ListLoader } from '../../core/loader';
import { LIST_UI } from '../../shared/ui';
import { Decisions, requestOf } from './decisions';

@Component({
  selector: 'app-approvals',
  imports: [LIST_UI, RouterLink],
  template: `
    <app-page-header heading="Approvals" text="A second person confirms each deployment before any device receives it. Nobody can approve their own deployment." />
    <section class="card">
      <app-toolbar [list]="list" placeholder="Search requests"><app-filter [list]="list" name="status" label="Status" [options]="['Pending', 'Approved', 'Rejected', 'Withdrawn']" /></app-toolbar>
      @if (list.data()) {
        @if (list.total() > 0) {
          <div class="table-wrap"><table>
            <thead><tr><th>{{ 'Deployment' | tr }}</th><th>{{ 'Requested By' | tr }}</th><th>{{ 'Status' | tr }}</th><th>{{ 'Decision' | tr }}</th><th></th></tr></thead>
            <tbody>@for (a of list.items(); track a.id) {
              <tr>
                <td><a [routerLink]="['/deployments', a.entityId]">{{ request(a.summary).name }}</a><small>{{ request(a.summary).plan | tr }}</small>@if (a.requestComment) {<small>“{{ a.requestComment }}”</small>}</td>
                <td>{{ a.requestedByName }}<small>{{ a.requestedAt | as: 'ago' }}</small></td>
                <td><app-badge [value]="a.status" /></td>
                <td>@if (a.decidedByName) {{{ a.decidedByName }}<small>{{ a.decisionComment || (a.decidedAt | as: 'ago') }}</small>} @else {<span class="muted">{{ (a.status === 'Pending' ? 'Waiting' : '–') | tr }}</span>}</td>
                <td>@if (a.status === 'Pending') {
                  @if (a.requestedBy === auth.user()?.id) {<div class="actions"><button type="button" class="btn small" (click)="withdraw(a)">{{ 'Withdraw' | tr }}</button></div>}
                  @else if (auth.can('deployments.approve')) {<div class="actions"><button type="button" class="btn small primary" (click)="approve(a)">{{ 'Approve' | tr }}</button><button type="button" class="btn small" (click)="reject(a)">{{ 'Reject' | tr }}</button></div>}
                }</td>
              </tr>
            }</tbody>
          </table></div>
          <app-pager [list]="list" />
        } @else if (list.filtered()) {<app-empty icon="search" heading="No request matches" text="Change the search or clear the filter." />}
        @else {<app-empty icon="check-square" heading="Nothing to approve" text="A request appears here when someone asks to start a deployment." />}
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

  readonly request = requestOf;
  approve = (a: ApprovalDto) => this.decisions.approve(a, this.reload);
  reject = (a: ApprovalDto) => this.decisions.reject(a, this.reload);
  withdraw = (a: ApprovalDto) => this.decisions.withdraw(a, this.reload);
}
