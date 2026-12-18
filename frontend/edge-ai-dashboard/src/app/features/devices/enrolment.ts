import { ChangeDetectionStrategy, Component, inject, linkedSignal, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { RouterLink } from '@angular/router';
import { ApiClient } from '../../core/api-client';
import { DeviceGroupDto, EnrollmentTokenCreatedDto, EnrollmentTokenDto } from '../../core/api.models';
import { AuthService } from '../../core/auth.service';
import { DeviceClasses } from '../../core/device-classes.service';
import { ListLoader, Loader } from '../../core/loader';
import { Dialog, Feedback } from '../../shared/dialogs';
import { LIST_UI } from '../../shared/ui';
import { platformAddress } from './onboarding';

const STEPS = [
  { icon: 'key', title: 'Create an access key', text: 'One key for each device. It works once and then expires.' },
  { icon: 'download', title: 'Start the agent', text: 'Enter the key on the device and start the Edge AI agent.' },
  { icon: 'check-circle', title: 'Done', text: 'The device gets its own certificate and appears in the fleet.' },
];

@Component({
  selector: 'app-enrolment',
  imports: [LIST_UI, Dialog, FormsModule, RouterLink],
  template: `
    <app-page-header heading="Access Keys" text="For devices that you set up by hand. A key lets one device register once.">
      @if (auth.can('devices.manage')) {<a class="btn primary" routerLink="/devices/add"><app-icon name="plus" [size]="16" />{{ 'Add Device' | tr }}</a>}
    </app-page-header>
    <div class="stack">
      <ol class="how">@for (s of steps; track s.title; let i = $index) {<li><span class="tile"><app-icon [name]="s.icon" /></span><div><strong>{{ i + 1 }}. {{ s.title | tr }}</strong><small>{{ s.text | tr }}</small></div></li>}</ol>
      <div class="split">
        <section class="card">
          <h2>{{ 'Access Keys' | tr }}</h2>
          <app-toolbar [list]="list"><app-filter [list]="list" name="state" label="Status" [options]="['Active', 'Used', 'Expired', 'Revoked']" /></app-toolbar>
          @if (list.data()) {
            @if (list.total() > 0) {
              <div class="table-wrap"><table>
                <thead><tr><th>{{ 'Purpose' | tr }}</th><th>{{ 'Device Type' | tr }}</th><th>{{ 'Device Group' | tr }}</th><th>{{ 'Status' | tr }}</th><th>{{ 'Expires' | tr }}</th><th></th></tr></thead>
                <tbody>
                  @for (t of list.items(); track t.id) {
                    <tr><td>{{ t.description || ('No purpose given' | tr) }}<small>{{ 'Created' | tr }} {{ t.createdAt | as: 'ago' }}</small></td><td>{{ classes.name(t.deviceClassCode) }}</td><td>{{ t.deviceGroupName || '–' }}</td><td><app-badge [value]="t.state" /></td><td class="nowrap">{{ t.expiresAt | as: 'ago' }}</td>
                      <td>@if (t.state === 'Active' && auth.can('devices.manage')) {<div class="actions"><button type="button" class="btn small" (click)="revoke(t)">{{ 'Revoke' | tr }}</button></div>}</td></tr>
                  }
                </tbody>
              </table></div>
              <app-pager [list]="list" />
            } @else {<app-empty icon="key" [heading]="list.filtered() ? 'No key matches' : 'No access keys yet'" [text]="list.filtered() ? 'Clear the filter to see all keys.' : 'Create one key for each device you want to add.'" />}
          } @else {<app-state [loader]="list" />}
        </section>
        @if (auth.can('devices.manage')) {
          <form class="card" (ngSubmit)="create()">
            <h2>{{ 'Create Access Key' | tr }}</h2>
            <label class="field"><span>{{ 'Device type' | tr }}</span><select name="class" [(ngModel)]="classId">@for (c of classes.all(); track c.id) {<option [value]="c.id">{{ c.name }}</option>}</select></label>
            <label class="field"><span>{{ 'Add to group' | tr }}</span><select name="group" [(ngModel)]="groupId"><option value="">{{ 'No group' | tr }}</option>@for (g of groups.data() ?? []; track g.id) {<option [value]="g.id">{{ g.name }}</option>}</select></label>
            <label class="field"><span>{{ 'Valid for (hours)' | tr }}</span><input name="ttl" type="number" min="1" max="720" [(ngModel)]="hours" /></label>
            <label class="field"><span>{{ 'Purpose' | tr }}</span><input name="purpose" maxlength="256" [placeholder]="'Press on line 2' | tr" [(ngModel)]="purpose" /></label>
            <button class="btn primary" [disabled]="!classId() || hours() < 1"><app-icon name="key" [size]="15" />{{ 'Create Key' | tr }}</button>
          </form>
        }
      </div>
    </div>
    @if (created(); as c) {
      <app-dialog heading="Your Access Key Is Ready" [wide]="true" (closed)="created.set(null)">
        <div class="body">
          <p>{{ 'Copy the key now. It is shown only once and works only once, until' | tr }} {{ c.expiresAt | as: 'date' }}.</p>
          <pre>{{ c.token }}</pre>
          <h3 class="gap">{{ 'Run this on a Linux device' | tr }}</h3>
          <pre>{{ commands(c) }}</pre>
          <footer class="gap"><button type="button" class="btn" (click)="copy(commands(c))"><app-icon name="copy" [size]="15" />{{ 'Copy Commands' | tr }}</button><button type="button" class="btn" (click)="copy(c.token)"><app-icon name="copy" [size]="15" />{{ 'Copy Key' | tr }}</button><button type="button" class="btn primary" (click)="created.set(null)">{{ 'Done' | tr }}</button></footer>
        </div>
      </app-dialog>
    }
  `,
  styles: `
    .how { list-style: none; margin: 0; padding: 0; display: grid; grid-template-columns: repeat(auto-fit, minmax(240px, 1fr)); gap: 14px; }
    .how li { display: flex; gap: 13px; align-items: flex-start; }
    .how small { display: block; color: var(--muted); max-width: 34ch; }
    .tile { display: grid; place-items: center; width: 38px; height: 38px; border-radius: 11px; background: var(--accent-soft); color: var(--accent); flex: none; }
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class Enrolment {
  readonly auth = inject(AuthService);
  readonly classes = inject(DeviceClasses).load();
  private readonly api = inject(ApiClient);
  private readonly feedback = inject(Feedback);
  readonly steps = STEPS;
  readonly list = new ListLoader<EnrollmentTokenDto>('devices/enrollment-tokens').load().every(20);
  readonly groups = new Loader(() => this.api.get<DeviceGroupDto[]>('device-groups')).load();
  readonly classId = linkedSignal(() => this.classes.all()[0]?.id ?? '');
  readonly groupId = signal('');
  readonly hours = signal(24);
  readonly purpose = signal('');
  readonly created = signal<EnrollmentTokenCreatedDto | null>(null);

  create(): void {
    this.api.post<EnrollmentTokenCreatedDto>('devices/enrollment-tokens', { deviceClassId: this.classId(), deviceGroupId: this.groupId() || null, description: this.purpose().trim() || null, ttlHours: this.hours() }).subscribe({
      next: (t) => {
        this.created.set(t);
        this.purpose.set('');
        this.list.load();
      },
      error: (e) => this.feedback.failed(e),
    });
  }

  async revoke(t: EnrollmentTokenDto): Promise<void> {
    if ((await this.feedback.confirm({ title: 'Revoke Access Key', text: 'No device can register with it any more.', confirm: 'Revoke Key', danger: true })) !== null) {
      this.api.delete(`devices/enrollment-tokens/${t.id}`).subscribe({ next: () => { this.feedback.done('Access key revoked'); this.list.load(); }, error: (e) => this.feedback.failed(e) });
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
    navigator.clipboard.writeText(text).then(() => this.feedback.done('Copied'), () => this.feedback.failed('The browser does not allow copying. Select the text instead.'));
  }
}
