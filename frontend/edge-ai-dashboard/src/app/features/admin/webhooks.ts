import { ChangeDetectionStrategy, Component, inject, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { ApiClient, errorMessage } from '../../core/api-client';
import { WebhookConnectorDto, WebhookDeliveryDto, WebhookSecretDto } from '../../core/api.models';
import { ListLoader, Loader } from '../../core/loader';
import { Dialog, Feedback } from '../../shared/dialogs';
import { LIST_UI } from '../../shared/ui';

/** Notification types of the platform. */
const EVENTS: [string, string][] = [
  ['deployment.rolled_back', 'Rollout was rolled back'], ['deployment.failed', 'Rollout failed'], ['deployment.canary_passed', 'Canary passed'], ['deployment.succeeded', 'Rollout completed'],
  ['approval.requested', 'Approval needed'], ['approval.approved', 'Rollout approved'], ['approval.rejected', 'Rollout rejected'],
  ['device.offline', 'Devices went offline'], ['device.health', 'Health of a device changed'], ['model.drift', 'Sensor data drifts from the training data'],
];

interface Form { id?: string; name: string; url: string; all: boolean; events: string[]; isEnabled: boolean }

@Component({
  selector: 'app-webhooks',
  imports: [LIST_UI, Dialog, FormsModule],
  template: `
    <app-page-header heading="Connected systems" text="Sends notifications to other systems as signed HTTPS messages, for example to a ticket system or a chat.">
      <button type="button" class="btn primary" (click)="edit(null)">New connection</button>
    </app-page-header>
    <div class="stack">
      <section class="card">
        @if (list.data(); as rows) {
          @if (rows.length) {
            <div class="table-wrap"><table>
              <thead><tr><th>Name</th><th>Sends</th><th>State</th><th class="num">Waiting</th><th class="num">Failed</th><th>Last delivered</th><th></th></tr></thead>
              <tbody>@for (w of rows; track w.id) {
                <tr><td>{{ w.name }}<small class="mono">{{ w.url }}</small></td><td>{{ w.events.includes('*') ? 'Everything' : w.events.length + ' event type(s)' }}</td><td><app-badge [value]="w.isEnabled ? 'Active' : 'Disabled'" /></td><td class="num">{{ w.pending }}</td><td class="num">{{ w.failed }}</td><td class="nowrap">{{ w.lastDeliveredAt | as: 'ago' }}</td>
                  <td><div class="actions"><button type="button" class="btn small" (click)="show(w)">Messages</button><button type="button" class="btn small" (click)="test(w)">Send test</button><button type="button" class="btn small" (click)="key(w)">Key</button><button type="button" class="btn small" (click)="edit(w)">Edit</button><button type="button" class="btn small" (click)="remove(w)">Delete</button></div></td></tr>
              }</tbody>
            </table></div>
          } @else {<app-empty heading="No connected systems" text="Notifications are shown only in this console." />}
        } @else {<app-state [loader]="list" />}
      </section>
      @if (chosen(); as w) {
        <section class="card">
          <div class="card-head"><h2>Messages to {{ w.name }}</h2><button type="button" class="btn small" (click)="deliveries.load()">Refresh</button></div>
          @if (deliveries.data()) {
            @if (deliveries.total() > 0) {
              <div class="table-wrap"><table>
                <thead><tr><th>Created</th><th>Event</th><th>Status</th><th class="num">Attempts</th><th class="num">Answer</th><th>Delivered or next attempt</th></tr></thead>
                <tbody>@for (d of deliveries.items(); track d.id) {<tr><td class="nowrap">{{ d.createdAt | as: 'date' }}</td><td class="mono">{{ d.eventType }}</td><td><app-badge [value]="d.status" /><small>{{ d.lastError }}</small></td><td class="num">{{ d.attempts }}</td><td class="num">{{ d.responseCode ?? '–' }}</td><td class="nowrap">{{ (d.status === 'Failed' ? null : (d.deliveredAt ?? d.nextAttemptAt)) | as: 'ago' }}</td></tr>}</tbody>
              </table></div>
              <app-pager [list]="deliveries" />
            } @else {<p class="muted">Nothing was sent yet.</p>}
          } @else {<app-state [loader]="deliveries" [lines]="3" />}
        </section>
      }
    </div>
    @if (form(); as f) {
      <app-dialog [heading]="f.id ? 'Edit connection' : 'New connection'" (closed)="form.set(null)">
        <form (ngSubmit)="save(f)">
          @if (error()) {<div class="form-error" role="alert">{{ error() }}</div>}
          <label class="field"><span>Name</span><input name="name" required maxlength="128" [(ngModel)]="f.name" /></label>
          <label class="field"><span>Address</span><input name="url" type="url" required maxlength="1024" placeholder="https://" [(ngModel)]="f.url" /></label>
          <div class="field"><span>Send</span>
            <label class="check"><input type="checkbox" name="all" [(ngModel)]="f.all" /> Every notification</label>
            @if (!f.all) {@for (e of events; track e[0]) {<label class="check"><input type="checkbox" [checked]="f.events.includes(e[0])" (change)="toggle(f, e[0])" /> {{ e[1] }}</label>}}
          </div>
          <label class="check"><input type="checkbox" name="enabled" [(ngModel)]="f.isEnabled" /> Connection is active</label>
          <footer><button type="button" class="btn" (click)="form.set(null)">Cancel</button><button class="btn primary" [disabled]="!f.name || !f.url || (!f.all && !f.events.length)">Save connection</button></footer>
        </form>
      </app-dialog>
    }
    @if (secret(); as s) {
      <app-dialog heading="Signature key" (closed)="secret.set(null)"><div class="body"><p>The receiving system uses this key to check the header {{ s.header }}. Give it only to its administrator.</p><pre>{{ s.secret }}</pre></div></app-dialog>
    }
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class Webhooks {
  private readonly api = inject(ApiClient);
  private readonly feedback = inject(Feedback);
  readonly events = EVENTS;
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
        this.feedback.done('Connection saved');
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
    if ((await this.feedback.confirm({ title: `Show the key of ${w.name}`, text: 'This is recorded in the audit log.', confirm: 'Show key' })) !== null) {
      this.api.get<WebhookSecretDto>(`connectors/webhooks/${w.id}/secret`).subscribe({ next: (s) => this.secret.set(s), error: (e) => this.feedback.failed(e) });
    }
  }

  async remove(w: WebhookConnectorDto): Promise<void> {
    if ((await this.feedback.confirm({ title: `Delete ${w.name}`, text: 'The connection and its message history are removed.', confirm: 'Delete connection', danger: true })) !== null) {
      this.api.delete(`connectors/webhooks/${w.id}`).subscribe({
        next: () => {
          this.chosen.set(null);
          this.feedback.done('Connection deleted');
          this.list.load();
        },
        error: (e) => this.feedback.failed(e),
      });
    }
  }
}
