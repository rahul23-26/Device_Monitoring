import { ChangeDetectionStrategy, Component, computed, inject, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { ApiClient, errorMessage } from '../../core/api-client';
import { DeviceCaDto, SigningKeyDto, SystemConfigurationDto } from '../../core/api.models';
import { AsPipe, words } from '../../core/format';
import { Loader } from '../../core/loader';
import { Dialog, Feedback } from '../../shared/dialogs';
import { Badge, PageHeader, State, Tabs } from '../../shared/ui';

@Component({
  selector: 'app-settings',
  imports: [PageHeader, State, Badge, Tabs, Dialog, FormsModule, AsPipe],
  template: `
    <app-page-header heading="System configuration" text="Changes apply at once and are recorded in the audit log. Passwords and keys are never shown here." />
    <p><app-tabs [options]="[{ value: 'values', label: 'Settings' }, { value: 'security', label: 'Keys and certificates' }]" [(selected)]="tab" /></p>
    @if (tab() === 'values') {
      @if (settings.data()) {
        <p><input type="search" placeholder="Search settings" aria-label="Search settings" (input)="search.set($any($event.target).value)" /></p>
        <div class="stack">
          @for (g of groups(); track g.name) {
            <section class="card"><h2>{{ g.name }}</h2><div class="table-wrap"><table><tbody>
              @for (s of g.items; track s.key) {<tr><td>{{ s.description || s.key }}<small class="mono">{{ s.key }}</small></td><td class="num value">{{ s.value }}</td><td class="nowrap num">{{ s.updatedAt | as: 'ago' }}</td><td class="num"><button type="button" class="btn small" [disabled]="s.isSecretReference" (click)="edit(s)">Change</button></td></tr>}
            </tbody></table></div></section>
          } @empty {<p class="muted">No setting matches.</p>}
        </div>
      } @else {<div class="card"><app-state [loader]="settings" [lines]="10" /></div>}
    } @else {
      <div class="grid">
        <section class="card">
          <div class="card-head"><h2>Package signing keys</h2><button type="button" class="btn" (click)="rotate()">Create new key</button></div>
          @if (keys.data(); as list) {
            @for (k of list; track k.keyId) {<div class="key"><strong class="mono">{{ k.keyId }}</strong> <app-badge [value]="k.isActive ? 'Active' : 'Trusted'" /> <span class="muted">{{ k.createdAt | as: 'date' }}</span><details><summary>Public key</summary><pre>{{ k.publicKeyPem }}</pre></details></div>}
          } @else {<app-state [loader]="keys" [lines]="3" />}
        </section>
        <section class="card">
          <h2>Device certificate authority</h2>
          @if (ca.data(); as c) {<dl class="facts"><dt>Subject</dt><dd>{{ c.subject }}</dd><dt>Valid until</dt><dd>{{ c.notAfter | as: 'date' }}</dd><dt>Active certificates</dt><dd>{{ c.activeCertificates }}</dd><dt>Revoked certificates</dt><dd>{{ c.revokedCertificates }}</dd></dl><details><summary>Certificate chain</summary><pre>{{ c.chainPem }}</pre></details>}
          @else {<app-state [loader]="ca" [lines]="3" />}
        </section>
      </div>
    }
    @if (editing(); as s) {
      <app-dialog heading="Change setting" (closed)="editing.set(null)">
        <form (ngSubmit)="saveSetting(s)">
          @if (error()) {<div class="form-error" role="alert">{{ error() }}</div>}
          <p>{{ s.description }}</p>
          <label class="field"><span class="mono">{{ s.key }}</span>
            @if (s.valueType === 'Boolean') {<select name="value" [(ngModel)]="value"><option value="true">On</option><option value="false">Off</option></select>}
            @else {<input name="value" [type]="s.valueType === 'Integer' || s.valueType === 'Decimal' ? 'number' : 'text'" [step]="s.valueType === 'Integer' ? 1 : 'any'" [(ngModel)]="value" />}
          </label>
          <footer><button type="button" class="btn" (click)="editing.set(null)">Cancel</button><button class="btn primary" [disabled]="value() === '' || value() === s.value">Save setting</button></footer>
        </form>
      </app-dialog>
    }
  `,
  styles: `.value { font-weight: 600; overflow-wrap: anywhere; } .key { padding: 8px 0; border-bottom: 1px solid var(--line); } summary { cursor: pointer; color: var(--accent); padding: 6px 0; }`,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class Settings {
  private readonly api = inject(ApiClient);
  private readonly feedback = inject(Feedback);
  readonly tab = signal('values');
  readonly search = signal('');
  readonly settings = new Loader(() => this.api.get<SystemConfigurationDto[]>('system/configurations')).load();
  readonly keys = new Loader(() => this.api.get<SigningKeyDto[]>('system/signing-keys')).load();
  readonly ca = new Loader(() => this.api.get<DeviceCaDto>('system/ca')).load();
  readonly editing = signal<SystemConfigurationDto | null>(null);
  readonly value = signal<string | number>('');
  readonly error = signal('');
  readonly groups = computed(() => {
    const text = this.search().toLowerCase();
    const groups = new Map<string, SystemConfigurationDto[]>();
    for (const s of (this.settings.data() ?? []).filter((x) => `${x.key} ${x.description ?? ''}`.toLowerCase().includes(text))) {
      const name = words(s.key.split('.')[0]);
      groups.set(name, [...(groups.get(name) ?? []), s]);
    }
    return [...groups].map(([name, items]) => ({ name, items }));
  });

  edit(s: SystemConfigurationDto): void {
    this.error.set('');
    this.value.set(s.value);
    this.editing.set(s);
  }

  saveSetting(s: SystemConfigurationDto): void {
    this.api.put(`system/configurations/${s.key}`, { value: String(this.value()) }).subscribe({
      next: () => {
        this.editing.set(null);
        this.feedback.done('Setting saved');
        this.settings.load();
      },
      error: (e: unknown) => this.error.set(errorMessage(e)),
    });
  }

  async rotate(): Promise<void> {
    if ((await this.feedback.confirm({ title: 'Create new signing key', text: 'New packages are signed with the new key. Packages signed before stay valid.', confirm: 'Create key', danger: true })) !== null) {
      this.api.post('system/signing-keys/rotate').subscribe({ next: () => { this.feedback.done('New signing key is active'); this.keys.load(); }, error: (e) => this.feedback.failed(e) });
    }
  }
}
