import { ChangeDetectionStrategy, Component, computed, inject, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { ApiClient, errorMessage } from '../../core/api-client';
import { DeviceCaDto, SigningKeyDto, SystemConfigurationDto } from '../../core/api.models';
import { Loader } from '../../core/loader';
import { SectionTabs } from '../../layout/section-tabs';
import { Dialog, Feedback } from '../../shared/dialogs';
import { LIST_UI, Tabs } from '../../shared/ui';
import { settingName, settingText, settingValue } from './setting-texts';

/** Groups in the order in which people look for them. Several parts of the configuration can share one group. */
const GROUPS: { name: string; icon: string; parts: string[] }[] = [
  { name: 'Features', icon: 'sliders', parts: ['feature'] },
  { name: 'Deployments and Rollback', icon: 'rocket', parts: ['campaign', 'approval', 'rollback'] },
  { name: 'Model Uploads and Tests', icon: 'box', parts: ['upload', 'evaluation', 'package', 'signing'] },
  { name: 'Devices', icon: 'cpu', parts: ['presence', 'telemetry', 'certificates', 'ca'] },
  { name: 'Drift and Anomalies', icon: 'waves', parts: ['drift', 'review'] },
  { name: 'Sign-In Security', icon: 'lock', parts: ['auth'] },
  { name: 'Cost Assumptions', icon: 'bar-chart', parts: ['cost'] },
];

@Component({
  selector: 'app-settings',
  imports: [LIST_UI, SectionTabs, Tabs, Dialog, FormsModule],
  template: `
    <app-page-header heading="Settings" text="How the platform behaves. Changes apply at once and are recorded in the audit logs." />
    <app-section-tabs of="/settings" />
    <div class="bar"><app-tabs [options]="[{ value: 'values', label: 'General' }, { value: 'security', label: 'Keys and Certificates' }]" [(selected)]="tab" />
      @if (tab() === 'values') {<span class="find"><app-icon name="search" [size]="16" /><input type="search" [placeholder]="'Search settings' | tr" [attr.aria-label]="'Search settings' | tr" (input)="search.set($any($event.target).value)" /></span>}</div>
    @if (tab() === 'values') {
      @if (settings.data()) {
        <div class="columns">
          @for (g of groups(); track g.name) {
            <section class="card"><h2><app-icon [name]="g.icon" [size]="17" />{{ g.name | tr }}</h2>
              <ul>@for (s of g.items; track s.key) {
                <li><div><strong>{{ name(s.key) | tr }}</strong><small>{{ text(s) | tr }}</small></div>
                  @if (s.valueType === 'Boolean') {<button type="button" class="switch" role="switch" [attr.aria-checked]="s.value === 'true'" [attr.aria-label]="name(s.key) | tr" (click)="flip(s)"><i></i></button>}
                  @else {<span class="value">{{ show(s) | tr }}</span>@if (!s.isSecretReference) {<button type="button" class="icon-btn" [attr.aria-label]="('Change' | tr) + ' ' + (name(s.key) | tr)" appTip="Change" (click)="edit(s)"><app-icon name="pencil" [size]="15" /></button>}}
                </li>
              }</ul>
            </section>
          } @empty {<div class="card"><app-empty icon="search" heading="No setting matches" text="Try another word." /></div>}
        </div>
      } @else {<div class="card"><app-state [loader]="settings" [lines]="10" /></div>}
    } @else {
      <div class="grid">
        <section class="card">
          <div class="card-head"><h2>{{ 'Package Signing Keys' | tr }} <app-hint text="Every model package is signed with the active key. Devices accept packages of all trusted keys." /></h2><button type="button" class="btn small" (click)="rotate()"><app-icon name="refresh" [size]="14" />{{ 'Create New Key' | tr }}</button></div>
          @if (keys.data(); as list) {
            @for (k of list; track k.keyId) {<div class="key"><div><strong class="mono">{{ k.keyId }}</strong><app-badge [value]="k.isActive ? 'Active' : 'Trusted'" /></div><small class="muted">{{ 'Created' | tr }} {{ k.createdAt | as: 'date' }}</small><details><summary>{{ 'Public key' | tr }}</summary><pre>{{ k.publicKeyPem }}</pre></details></div>}
          } @else {<app-state [loader]="keys" [lines]="3" />}
        </section>
        <section class="card">
          <h2>{{ 'Device Certificates' | tr }}</h2>
          @if (ca.data(); as c) {<dl class="facts"><dt>{{ 'Issued by' | tr }}</dt><dd>{{ c.subject }}</dd><dt>{{ 'Valid until' | tr }}</dt><dd>{{ c.notAfter | as: 'date' }}</dd><dt>{{ 'Active' | tr }}</dt><dd>{{ c.activeCertificates }}</dd><dt>{{ 'Revoked' | tr }}</dt><dd>{{ c.revokedCertificates }}</dd></dl><details class="chain"><summary>{{ 'Certificate chain' | tr }}</summary><pre>{{ c.chainPem }}</pre></details>}
          @else {<app-state [loader]="ca" [lines]="3" />}
        </section>
      </div>
    }
    @if (editing(); as s) {
      <app-dialog [heading]="name(s.key)" (closed)="editing.set(null)">
        <form (ngSubmit)="saveSetting(s)">
          @if (error()) {<div class="form-error" role="alert">{{ error() }}</div>}
          <p class="muted">{{ text(s) | tr }}</p>
          <label class="field"><span>{{ 'Value' | tr }}</span>
            <input name="value" [type]="s.valueType === 'Integer' || s.valueType === 'Decimal' ? 'number' : 'text'" [step]="s.valueType === 'Integer' ? 1 : 'any'" [(ngModel)]="value" /><small>{{ 'Now' | tr }}: {{ show(s) | tr }}. {{ 'Code name' | tr }}: <span class="mono">{{ s.key }}</span></small>
          </label>
          <footer><button type="button" class="btn" (click)="editing.set(null)">{{ 'Cancel' | tr }}</button><button class="btn primary" [disabled]="value() === '' || value() === s.value">{{ 'Save Setting' | tr }}</button></footer>
        </form>
      </app-dialog>
    }
  `,
  styles: `
    .bar { display: flex; justify-content: space-between; align-items: center; gap: 12px; flex-wrap: wrap; margin-bottom: 18px; }
    .columns { columns: 2 440px; column-gap: 18px; }
    .columns .card { break-inside: avoid; margin-bottom: 18px; }
    h2 { display: flex; align-items: center; gap: 9px; }
    h2 app-icon { color: var(--accent); }
    ul { list-style: none; margin: 0; padding: 0; }
    li { display: flex; align-items: center; gap: 12px; padding: 11px 0; border-top: 1px solid var(--line); min-height: 52px; }
    li:first-child { border-top: 0; padding-top: 2px; }
    li:last-child { padding-bottom: 0; }
    li > div { flex: 1; min-width: 0; }
    li strong { display: block; font-size: 13.5px; font-weight: 500; }
    li small { color: var(--muted); display: block; }
    .value { font-weight: 600; font-size: 13.5px; text-align: right; overflow-wrap: anywhere; font-variant-numeric: tabular-nums; max-width: 45%; }
    .switch { position: relative; flex: none; width: 40px; height: 24px; border-radius: 12px; border: 0; padding: 0; background: var(--line-strong); cursor: pointer; transition: background .18s; }
    .switch i { position: absolute; top: 3px; left: 3px; width: 18px; height: 18px; border-radius: 50%; background: #fff; box-shadow: 0 1px 2px rgb(0 0 0 / 25%); transition: transform .18s var(--ease); }
    .switch[aria-checked='true'] { background: var(--fill-good); }
    .switch[aria-checked='true'] i { transform: translateX(16px); }
    .key { padding: 12px 0; border-top: 1px solid var(--line); }
    .key:first-of-type { border: 0; padding-top: 0; }
    .key > div { display: flex; align-items: center; gap: 10px; }
    .key details, .chain { margin-top: 8px; }
  `,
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
  readonly name = settingName;
  readonly text = settingText;
  readonly show = settingValue;
  readonly groups = computed(() => {
    const text = this.search().toLowerCase();
    const found = (this.settings.data() ?? []).filter((s) => `${settingName(s.key)} ${settingText(s)} ${s.key}`.toLowerCase().includes(text));
    const part = (s: SystemConfigurationDto) => s.key.split('.')[0];
    const known = new Set(GROUPS.flatMap((g) => g.parts));
    return [...GROUPS.map((g) => ({ ...g, items: g.parts.flatMap((p) => found.filter((s) => part(s) === p)) })), { name: 'Other', icon: 'settings', parts: [], items: found.filter((s) => !known.has(part(s))) }].filter((g) => g.items.length > 0);
  });

  edit(s: SystemConfigurationDto): void {
    this.error.set('');
    this.value.set(s.value);
    this.editing.set(s);
  }

  async flip(s: SystemConfigurationDto): Promise<void> {
    const on = s.value !== 'true';
    if ((await this.feedback.confirm({ title: `${on ? 'Switch On' : 'Switch Off'}: ${settingName(s.key)}`, text: settingText(s), confirm: on ? 'Switch On' : 'Switch Off' })) !== null) {
      this.api.put(`system/configurations/${s.key}`, { value: String(on) }).subscribe({ next: () => this.saved(), error: (e) => this.feedback.failed(e) });
    }
  }

  saveSetting(s: SystemConfigurationDto): void {
    this.api.put(`system/configurations/${s.key}`, { value: String(this.value()) }).subscribe({ next: () => this.saved(), error: (e: unknown) => this.error.set(errorMessage(e)) });
  }

  async rotate(): Promise<void> {
    if ((await this.feedback.confirm({ title: 'Create New Signing Key', text: 'New packages are signed with the new key. Packages signed before stay valid.', confirm: 'Create New Key' })) !== null) {
      this.api.post('system/signing-keys/rotate').subscribe({ next: () => { this.feedback.done('The new signing key is active'); this.keys.load(); }, error: (e) => this.feedback.failed(e) });
    }
  }

  private saved(): void {
    this.editing.set(null);
    this.feedback.done('Setting saved');
    this.settings.load();
  }
}
