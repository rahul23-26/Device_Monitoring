import { ChangeDetectionStrategy, Component, inject, linkedSignal, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { RouterLink } from '@angular/router';
import { ApiClient } from '../../core/api-client';
import { DeviceClassDto, DeviceGroupDto, EnrollmentTokenCreatedDto, EnrollmentTokenDto } from '../../core/api.models';
import { AuthService } from '../../core/auth.service';
import { ListLoader, Loader } from '../../core/loader';
import { Dialog, Feedback } from '../../shared/dialogs';
import { LIST_UI } from '../../shared/ui';
import { platformAddress } from './onboarding';

@Component({
  selector: 'app-enrolment',
  imports: [LIST_UI, Dialog, FormsModule, RouterLink],
  template: `
    <app-page-header heading="Enrolment" text="A device registers once with a one-time token and receives its own certificate.">
      @if (auth.can('devices.manage')) {<a class="btn primary" routerLink="/devices/add">Add device</a>}
    </app-page-header>
    <p class="hint">A token alone does not add a device. The device appears in the inventory when its agent registers with the token. For one device, use Add device: it creates the start file and sends the model.</p>
    <div class="split">
      <section class="card">
        <h2>Tokens</h2>
        <app-toolbar [list]="list"><app-filter [list]="list" name="state" label="State" [options]="['Active', 'Used', 'Expired', 'Revoked']" /></app-toolbar>
        @if (list.data()) {
          @if (list.total() > 0) {
            <div class="table-wrap"><table>
              <thead><tr><th>Purpose</th><th>Class</th><th>Group</th><th>State</th><th>Expires</th><th></th></tr></thead>
              <tbody>
                @for (t of list.items(); track t.id) {
                  <tr><td>{{ t.description || '–' }}<small>Created {{ t.createdAt | as: 'ago' }}</small></td><td>{{ t.deviceClassCode }}</td><td>{{ t.deviceGroupName || '–' }}</td><td><app-badge [value]="t.state" /></td><td class="nowrap">{{ t.expiresAt | as: 'ago' }}</td>
                    <td>@if (t.state === 'Active' && auth.can('devices.manage')) {<button type="button" class="btn small" (click)="revoke(t)">Revoke</button>}</td></tr>
                }
              </tbody>
            </table></div>
            <app-pager [list]="list" />
          } @else {<app-empty heading="No tokens" text="Create one for each device you want to add." />}
        } @else {<app-state [loader]="list" />}
      </section>
      @if (auth.can('devices.manage')) {
        <form class="card" (ngSubmit)="create()">
          <h2>New token</h2>
          <label class="field"><span>Device class</span><select name="class" [(ngModel)]="classId">@for (c of classes.data() ?? []; track c.id) {<option [value]="c.id">{{ c.name }}</option>}</select></label>
          <label class="field"><span>Add to group</span><select name="group" [(ngModel)]="groupId"><option value="">No group</option>@for (g of groups.data() ?? []; track g.id) {<option [value]="g.id">{{ g.name }}</option>}</select></label>
          <label class="field"><span>Valid for (hours)</span><input name="ttl" type="number" min="1" max="720" [(ngModel)]="hours" /></label>
          <label class="field"><span>Purpose</span><input name="purpose" maxlength="256" placeholder="Line 2, press" [(ngModel)]="purpose" /></label>
          <button class="btn primary" [disabled]="!classId() || hours() < 1">Create token</button>
        </form>
      }
    </div>
    @if (created(); as c) {
      <app-dialog heading="Token created" [wide]="true" (closed)="created.set(null)">
        <div class="body">
          <p>Copy the token now. It is shown only once and can be used only once, until {{ c.expiresAt | as: 'date' }}.</p>
          <pre>{{ c.token }}</pre>
          <h3 class="gap">On a Linux device</h3>
          <pre>{{ commands(c) }}</pre>
          <footer class="gap"><button type="button" class="btn" (click)="copy(c.token)">Copy token</button><button type="button" class="btn primary" (click)="created.set(null)">Done</button></footer>
        </div>
      </app-dialog>
    }
  `,
  styles: `.gap { margin-top: 16px; }`,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class Enrolment {
  readonly auth = inject(AuthService);
  private readonly api = inject(ApiClient);
  private readonly feedback = inject(Feedback);
  readonly list = new ListLoader<EnrollmentTokenDto>('devices/enrollment-tokens').load().every(20);
  readonly classes = new Loader(() => this.api.get<DeviceClassDto[]>('device-classes')).load();
  readonly groups = new Loader(() => this.api.get<DeviceGroupDto[]>('device-groups')).load();
  readonly classId = linkedSignal(() => this.classes.data()?.[0]?.id ?? '');
  readonly groupId = signal('');
  readonly hours = signal(24);
  readonly purpose = signal('');
  readonly created = signal<EnrollmentTokenCreatedDto | null>(null);

  create(): void {
    this.api.post<EnrollmentTokenCreatedDto>('devices/enrollment-tokens', { deviceClassId: this.classId(), deviceGroupId: this.groupId() || null, description: this.purpose().trim() || null, ttlHours: this.hours() }).subscribe({
      next: (t) => {
        this.created.set(t);
        this.list.load();
      },
      error: (e) => this.feedback.failed(e),
    });
  }

  async revoke(t: EnrollmentTokenDto): Promise<void> {
    if ((await this.feedback.confirm({ title: 'Revoke token', text: 'No device can register with it any more.', confirm: 'Revoke token', danger: true })) !== null) {
      this.api.delete(`devices/enrollment-tokens/${t.id}`).subscribe({ next: () => this.list.load(), error: (e) => this.feedback.failed(e) });
    }
  }

  commands(c: EnrollmentTokenCreatedDto): string {
    return [
      'umask 077',
      `printf '%s' '${c.token}' > /etc/edgeai/enrollment.token`,
      `export EDGEAGENT_Agent__ApiBaseUrl=${platformAddress(location) || 'https://<platform address>:7443'}`,
      '# Only if the platform uses a certificate of its own:',
      'export EDGEAGENT_Agent__CaCertificateFile=/etc/edgeai/platform-ca.pem',
      'export EDGEAGENT_Agent__DeviceCode=$(hostname)',
      `export EDGEAGENT_Agent__DeviceClassCode=${c.details.deviceClassCode}`,
      'export EDGEAGENT_Agent__EnrollmentTokenFile=/etc/edgeai/enrollment.token',
      'edgeai-agent',
    ].join('\n');
  }

  copy(text: string): void {
    navigator.clipboard.writeText(text).then(() => this.feedback.done('Token copied'), () => this.feedback.failed('The browser does not allow copying. Select the text instead.'));
  }
}
