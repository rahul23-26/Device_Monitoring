import { ChangeDetectionStrategy, Component, signal } from '@angular/core';
import { AuditLogDto } from '../../core/api.models';
import { ListLoader } from '../../core/loader';
import { Dialog } from '../../shared/dialogs';
import { LIST_UI } from '../../shared/ui';

@Component({
  selector: 'app-audit-log',
  imports: [LIST_UI, Dialog],
  template: `
    <app-page-header heading="Audit log" text="Who did what, when and from where. Entries cannot be changed." />
    <section class="card">
      <app-toolbar [list]="list" placeholder="Search action or user">
        <app-filter [list]="list" name="outcome" label="Result" [options]="['Success', 'Denied', 'Failed']" />
        <app-filter [list]="list" name="entityType" label="Object" [options]="['User', 'Role', 'Model', 'ModelVersion', 'Device', 'DeviceGroup', 'DeploymentCampaign', 'SystemConfiguration']" />
        <label>From <input type="date" (change)="day('from', $any($event.target).value)" /></label><label>to <input type="date" (change)="day('to', $any($event.target).value)" /></label>
      </app-toolbar>
      @if (list.data()) {
        @if (list.total() > 0) {
          <div class="table-wrap"><table>
            <thead><tr><th>Time</th><th>User or device</th><th>Action</th><th>Object</th><th>Result</th><th>Address</th><th></th></tr></thead>
            <tbody>@for (a of list.items(); track a.id) {
              <tr><td class="nowrap">{{ a.occurredAt | as: 'date' }}</td><td>{{ a.username || (a.deviceId ? 'Device' : 'System') }}<small class="mono">{{ a.deviceId }}</small></td><td class="mono">{{ a.action }}</td><td>{{ a.entityType || '–' }}<small class="mono">{{ a.entityId }}</small></td><td><app-badge [value]="a.outcome" /></td><td>{{ a.ipAddress || '–' }}</td><td><button type="button" class="btn small" (click)="entry.set(a)">Details</button></td></tr>
            }</tbody>
          </table></div>
          <app-pager [list]="list" />
        } @else {<app-empty heading="No entries" text="Change the search or the filters." />}
      } @else {<app-state [loader]="list" />}
    </section>
    @if (entry(); as a) {
      <app-dialog [heading]="a.action" [wide]="true" (closed)="entry.set(null)"><div class="body"><dl class="facts"><dt>Time</dt><dd>{{ a.occurredAt | as: 'date' }}</dd><dt>Request</dt><dd class="mono">{{ a.requestId || '–' }}</dd><dt>Object</dt><dd class="mono">{{ a.entityType }} {{ a.entityId }}</dd></dl><p></p><pre>{{ pretty(a.details) }}</pre></div></app-dialog>
    }
  `,
  styles: `label { color: var(--muted); }`,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class AuditLog {
  readonly list = new ListLoader<AuditLogDto>('audit-logs').load();
  readonly entry = signal<AuditLogDto | null>(null);

  /** The end day is included. */
  day(name: 'from' | 'to', value: string): void {
    this.list.filter(name, value ? new Date(`${value}T${name === 'from' ? '00:00:00' : '23:59:59.999'}`).toISOString() : '');
  }

  pretty(details: string | null | undefined): string {
    try {
      return details ? JSON.stringify(JSON.parse(details), null, 2) : 'No further details.';
    } catch {
      return details!;
    }
  }
}
