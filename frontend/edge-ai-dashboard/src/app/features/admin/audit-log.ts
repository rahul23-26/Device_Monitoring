import { ChangeDetectionStrategy, Component, computed, signal } from '@angular/core';
import { RouterLink } from '@angular/router';
import { AuditLogDto } from '../../core/api.models';
import { ListLoader } from '../../core/loader';
import { initials } from '../../layout/navigation';
import { Dialog } from '../../shared/dialogs';
import { LIST_UI } from '../../shared/ui';
import { AREAS, actionText, facts, foldRepeats, objectPage, objectText } from './audit-texts';

@Component({
  selector: 'app-audit-log',
  imports: [LIST_UI, Dialog, RouterLink],
  template: `
    <app-page-header heading="Audit Logs" text="Who did what, and when. Every entry is permanent and cannot be changed." />
    <section class="card">
      <app-toolbar [list]="list" placeholder="Search by user name">
        <app-filter [list]="list" name="action" label="Area" [options]="areas" />
        <app-filter [list]="list" name="outcome" label="Result" [options]="['Success', 'Denied', 'Failed']" />
        <label class="day">{{ 'From' | tr }} <input type="date" (change)="day('from', $any($event.target).value)" /></label><label class="day">{{ 'to' | tr }} <input type="date" (change)="day('to', $any($event.target).value)" /></label>
      </app-toolbar>
      @if (list.data()) {
        @if (list.total() > 0) {
          <div class="table-wrap"><table>
            <thead><tr><th>{{ 'Who' | tr }}</th><th>{{ 'What Happened' | tr }}</th><th>{{ 'Where' | tr }}</th><th>{{ 'Result' | tr }}</th><th>{{ 'When' | tr }}</th><th></th></tr></thead>
            <tbody>@for (r of rows(); track r.entry.id) {
              @let a = r.entry;
              <tr><td><div class="who"><span class="avatar" [class.machine]="!a.username">@if (a.username) {{{ short(a.username) }}} @else {<app-icon [name]="a.deviceId ? 'cpu' : 'server'" [size]="15" />}</span>{{ a.username || ((a.deviceId ? 'Device' : 'Platform') | tr) }}</div></td>
                <td class="what">{{ text(a.action) | tr }}@if (r.times > 1) {<small>{{ r.times }} {{ 'times in a row' | tr }}</small>}</td>
                <td>@if (page(a.entityType, a.entityId); as link) {<a [routerLink]="link">{{ object(a.entityType) | tr }}</a>} @else {<span class="muted">{{ (object(a.entityType) | tr) || '–' }}</span>}</td>
                <td><app-badge [value]="a.outcome" /></td><td class="nowrap">{{ a.occurredAt | as: 'ago' }}<small>{{ a.occurredAt | as: 'date' }}</small></td><td class="num"><button type="button" class="btn small" (click)="entry.set(a)">{{ 'Details' | tr }}</button></td></tr>
            }</tbody>
          </table></div>
          <app-pager [list]="list" />
        } @else {<app-empty icon="logs" [heading]="list.filtered() ? 'No entry matches' : 'No entries yet'" [text]="list.filtered() ? 'Change the search or clear the filters.' : 'Every action in the platform is recorded here.'" />}
      } @else {<app-state [loader]="list" [lines]="8" />}
    </section>
    @if (entry(); as a) {
      <app-dialog [heading]="text(a.action)" (closed)="entry.set(null)"><div class="body">
        <dl class="facts">
          <dt>{{ 'Who' | tr }}</dt><dd>{{ a.username || ((a.deviceId ? 'Device' : 'Platform') | tr) }}</dd>
          <dt>{{ 'When' | tr }}</dt><dd>{{ a.occurredAt | as: 'date' }}</dd>
          <dt>{{ 'Result' | tr }}</dt><dd><app-badge [value]="a.outcome" /></dd>
          @for (f of details(a.details); track f[0]) {<dt>{{ f[0] }}</dt><dd>{{ f[1] }}</dd>}
        </dl>
        <details><summary>{{ 'Technical details' | tr }}</summary><dl class="facts">
          <dt>{{ 'Action code' | tr }}</dt><dd class="mono">{{ a.action }}</dd>@if (a.entityId) {<dt>{{ object(a.entityType) | tr }}</dt><dd class="mono">{{ a.entityId }}</dd>}
          @if (a.deviceId) {<dt>{{ 'Device' | tr }}</dt><dd class="mono">{{ a.deviceId }}</dd>}@if (a.ipAddress) {<dt>{{ 'Network address' | tr }}</dt><dd class="mono">{{ a.ipAddress }}</dd>}@if (a.requestId) {<dt>{{ 'Request' | tr }}</dt><dd class="mono">{{ a.requestId }}</dd>}
        </dl></details>
      </div></app-dialog>
    }
  `,
  styles: `
    .day { display: inline-flex; align-items: center; gap: 8px; color: var(--muted); font-size: 13px; }
    .who { display: flex; align-items: center; gap: 10px; font-weight: 500; }
    .avatar { display: grid; place-items: center; width: 28px; height: 28px; border-radius: 50%; background: var(--accent-soft); color: var(--accent); font-size: 11px; font-weight: 600; flex: none; }
    .machine { background: var(--sunken); color: var(--muted); }
    .what { font-weight: 500; }
    .what small { font-weight: 400; }
    details { margin-top: 18px; }
    details dl { margin-top: 10px; }
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class AuditLog {
  readonly areas = AREAS;
  readonly list = new ListLoader<AuditLogDto>('audit-logs').load();
  readonly rows = computed(() => foldRepeats(this.list.items()));
  readonly entry = signal<AuditLogDto | null>(null);
  readonly text = actionText;
  readonly object = objectText;
  readonly page = objectPage;
  readonly details = facts;
  readonly short = (name: string): string => initials(name.replace(/[._-]/g, ' '));

  /** The end day is included. */
  day(name: 'from' | 'to', value: string): void {
    this.list.filter(name, value ? new Date(`${value}T${name === 'from' ? '00:00:00' : '23:59:59.999'}`).toISOString() : '');
  }
}
