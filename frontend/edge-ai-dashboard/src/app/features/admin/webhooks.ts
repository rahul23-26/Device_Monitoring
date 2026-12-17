import { ChangeDetectionStrategy, Component, inject, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { ApiClient, errorMessage } from '../../core/api-client';
import { WebhookConnectorDto, WebhookDeliveryDto, WebhookSecretDto } from '../../core/api.models';
import { words } from '../../core/format';
import { ListLoader, Loader } from '../../core/loader';
import { SectionTabs } from '../../layout/section-tabs';
import { Dialog, Feedback } from '../../shared/dialogs';
import { LIST_UI } from '../../shared/ui';

/** Notification types of the platform. */
const EVENTS: [string, string][] = [
  ['deployment.rolled_back', 'A deployment was rolled back'], ['deployment.failed', 'A deployment failed'], ['deployment.canary_passed', 'The first devices passed the health check'], ['deployment.succeeded', 'A deployment finished'],
  ['approval.requested', 'An approval is needed'], ['approval.approved', 'A deployment was approved'], ['approval.rejected', 'A deployment was rejected'],
  ['device.offline', 'Devices went offline'], ['device.health', 'The health of a device changed'], ['model.drift', 'Model inputs are changing (drift)'],
];
const eventText = (type: string): string => EVENTS.find(([code]) => code === type)?.[1] ?? words(type);

interface Form { id?: string; name: string; url: string; all: boolean; events: string[]; isEnabled: boolean }

@Component({
  selector: 'app-webhooks',
  imports: [LIST_UI, SectionTabs, Dialog, FormsModule],
  template: `
    <app-page-header heading="Settings" text="Send alerts to your other systems, for example a ticket system or a team chat. Every message is signed.">
      <button type="button" class="btn primary" (click)="edit(null)"><app-icon name="plus" [size]="16" />{{ 'New Integration' | tr }}</button>
    </app-page-header>
    <app-section-tabs of="/settings" />
    <div class="stack">
      <section class="card">
        @if (list.data(); as rows) {
          @if (rows.length) {
            <div class="table-wrap"><table>
              <thead><tr><th>{{ 'System' | tr }}</th><th>{{ 'Receives' | tr }}</th><th>{{ 'Status' | tr }}</th><th class="num">{{ 'Waiting' | tr }}</th><th class="num">{{ 'Failed' | tr }}</th><th>{{ 'Last Message' | tr }}</th><th></th></tr></thead>
              <tbody>@for (w of rows; track w.id) {
                <tr [class.chosen]="w.id === chosen()?.id"><td><strong>{{ w.name }}</strong><small>{{ w.url }}</small></td><td>{{ w.events.includes('*') ? ('All notifications' | tr) : w.events.length + ' ' + ((w.events.length === 1 ? 'notification type' : 'notification types') | tr) }}</td><td><app-badge [value]="w.isEnabled ? 'Active' : 'Disabled'" /></td><td class="num">{{ w.pending }}</td><td class="num">{{ w.failed }}</td><td class="nowrap">{{ w.lastDeliveredAt ? (w.lastDeliveredAt | as: 'ago') : ('Never' | tr) }}</td>
                  <td><div class="actions"><button type="button" class="btn small" (click)="test(w)"><app-icon name="send" [size]="13" />{{ 'Send Test' | tr }}</button><button type="button" class="btn small" (click)="show(w)">{{ 'Messages' | tr }}</button>
                    <button type="button" class="icon-btn" [attr.aria-label]="('Signature key of' | tr) + ' ' + w.name" appTip="Signature key" (click)="key(w)"><app-icon name="key" [size]="15" /></button><button type="button" class="icon-btn" [attr.aria-label]="('Edit' | tr) + ' ' + w.name" appTip="Edit" (click)="edit(w)"><app-icon name="pencil" [size]="15" /></button><button type="button" class="icon-btn" [attr.aria-label]="('Delete' | tr) + ' ' + w.name" appTip="Delete" (click)="remove(w)"><app-icon name="trash" [size]="15" /></button></div></td></tr>
              }</tbody>
            </table></div>
          } @else {<app-empty icon="link" heading="No integrations yet" text="Alerts are shown only in this console. Connect another system to send them there as well."><button type="button" class="btn primary" (click)="edit(null)">{{ 'New Integration' | tr }}</button></app-empty>}
        } @else {<app-state [loader]="list" />}
      </section>
      @if (chosen(); as w) {
        <section class="card">
          <div class="card-head"><h2>{{ 'Messages to' | tr }} {{ w.name }}</h2><button type="button" class="btn small" (click)="deliveries.load()"><app-icon name="refresh" [size]="14" />{{ 'Refresh' | tr }}</button></div>
          @if (deliveries.data()) {
            @if (deliveries.total() > 0) {
              <div class="table-wrap"><table>
                <thead><tr><th>{{ 'Notification' | tr }}</th><th>{{ 'Status' | tr }}</th><th class="num">{{ 'Attempts' | tr }}</th><th class="num">{{ 'Answer' | tr }} <app-hint text="HTTP status that the other system returned. 200 means received." /></th><th>{{ 'Created' | tr }}</th><th>{{ 'Delivered or Next Attempt' | tr }}</th></tr></thead>
                <tbody>@for (d of deliveries.items(); track d.id) {<tr><td>{{ event(d.eventType) | tr }}</td><td><app-badge [value]="d.status" />@if (d.lastError) {<small>{{ d.lastError }}</small>}</td><td class="num">{{ d.attempts }}</td><td class="num">{{ d.responseCode ?? '–' }}</td><td class="nowrap">{{ d.createdAt | as: 'date' }}</td><td class="nowrap">{{ (d.status === 'Failed' ? null : (d.deliveredAt ?? d.nextAttemptAt)) | as: 'ago' }}</td></tr>}</tbody>
              </table></div>
              <app-pager [list]="deliveries" />
            } @else {<app-empty icon="send" heading="Nothing was sent yet" text="Send a test message to check the connection." />}
          } @else {<app-state [loader]="deliveries" [lines]="3" />}
        </section>
      }
    </div>
    @if (form(); as f) {
      <app-dialog [heading]="f.id ? 'Edit Integration' : 'New Integration'" (closed)="form.set(null)">
        <form (ngSubmit)="save(f)">
          @if (error()) {<div class="form-error" role="alert">{{ error() }}</div>}
          <label class="field"><span>{{ 'Name' | tr }}</span><input name="name" required maxlength="128" [placeholder]="'Maintenance tickets' | tr" [(ngModel)]="f.name" /></label>
          <label class="field"><span>{{ 'Address of the other system' | tr }}</span><input name="url" type="url" required maxlength="1024" placeholder="https://" [(ngModel)]="f.url" /></label>
          <div class="field"><span>{{ 'Send' | tr }}</span>
            <label class="check"><input type="checkbox" name="all" [(ngModel)]="f.all" /> {{ 'All notifications' | tr }}</label>
            @if (!f.all) {@for (e of events; track e[0]) {<label class="check"><input type="checkbox" [checked]="f.events.includes(e[0])" (change)="toggle(f, e[0])" /> {{ e[1] | tr }}</label>}}
          </div>
          <label class="check"><input type="checkbox" name="enabled" [(ngModel)]="f.isEnabled" /> {{ 'Integration is active' | tr }}</label>
          <footer><button type="button" class="btn" (click)="form.set(null)">{{ 'Cancel' | tr }}</button><button class="btn primary" [disabled]="!f.name || !f.url || (!f.all && !f.events.length)">{{ 'Save Integration' | tr }}</button></footer>
        </form>
      </app-dialog>
    }
    @if (secret(); as s) {
      <app-dialog heading="Signature Key" (closed)="secret.set(null)"><div class="body"><p>{{ 'The other system uses this key to check that a message is genuine. Give it only to its administrator.' | tr }} {{ 'Message header' | tr }}: <span class="mono">{{ s.header }}</span></p><pre>{{ s.secret }}</pre></div></app-dialog>
    }
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class Webhooks {
  private readonly api = inject(ApiClient);
  private readonly feedback = inject(Feedback);
  readonly events = EVENTS;
  readonly event = eventText;
  readonly list = new Loader(() => this.api.get<WebhookConnectorDto[]>('connectors/webhooks')).load().every(15);
  readonly chosen = signal<WebhookConnectorDto | null>(null);
  readonly deliveries: ListLoader<WebhookDeliveryDto> = new ListLoader<WebhookDeliveryDto>(() => `connectors/webhooks/${this.chosen()!.id}/deliveries`);
  readonly form = signal<Form | null>(null);
  readonly secret = signal<WebhookSecretDto | null>(null);
  readonly error = signal('');

  edit(w: WebhookConnectorDto | null): void {
    this.error.set('');
    const all = !w || w.events.includes('*');
    this.form.set(w ? { id: w.id, name: w.name, url: w.url, all, events: all ? [] : [...w.events], isEnabled: w.isEnabled } : { name: '', url: '', all, events: [], isEnabled: true });
  }

  toggle(f: Form, event: string): void {
    this.form.set({ ...f, events: f.events.includes(event) ? f.events.filter((e) => e !== event) : [...f.events, event] });
  }

  save(f: Form): void {
    const body = { name: f.name.trim(), url: f.url.trim(), events: f.all ? ['*'] : f.events, isEnabled: f.isEnabled };
    (f.id ? this.api.put(`connectors/webhooks/${f.id}`, body) : this.api.post('connectors/webhooks', body)).subscribe({
      next: () => {
        this.form.set(null);
        this.feedback.done('Integration saved');
        this.list.load();
      },
      error: (e: unknown) => this.error.set(errorMessage(e)),
    });
  }

  show(w: WebhookConnectorDto): void {
    this.chosen.set(w);
    this.deliveries.data.set(undefined);
    this.deliveries.goTo(1);
  }

  test(w: WebhookConnectorDto): void {
    this.api.post(`connectors/webhooks/${w.id}/test`).subscribe({
      next: () => {
        this.feedback.done('Test message is on its way');
        this.show(w);
      },
      error: (e) => this.feedback.failed(e),
    });
  }

  async key(w: WebhookConnectorDto): Promise<void> {
    if ((await this.feedback.confirm({ title: `Show the Key of ${w.name}`, text: 'This is recorded in the audit logs.', confirm: 'Show Key' })) !== null) {
      this.api.get<WebhookSecretDto>(`connectors/webhooks/${w.id}/secret`).subscribe({ next: (s) => this.secret.set(s), error: (e) => this.feedback.failed(e) });
    }
  }

  async remove(w: WebhookConnectorDto): Promise<void> {
    if ((await this.feedback.confirm({ title: `Delete ${w.name}`, text: 'The integration and its message history are removed.', confirm: 'Delete Integration', danger: true })) !== null) {
      this.api.delete(`connectors/webhooks/${w.id}`).subscribe({
        next: () => {
          this.chosen.set(null);
          this.feedback.done('Integration deleted');
          this.list.load();
        },
        error: (e) => this.feedback.failed(e),
      });
    }
  }
}
