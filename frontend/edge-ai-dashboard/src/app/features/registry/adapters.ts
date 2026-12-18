import { ChangeDetectionStrategy, Component, computed, inject, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { ApiClient, errorMessage } from '../../core/api-client';
import { AuthService } from '../../core/auth.service';
import { Loader } from '../../core/loader';
import { ADAPTER_EXAMPLES, AdapterCatalogueDto, ConfigurationProblemDto, IntegrationEntryDto, modeLabel } from '../../core/registry.models';
import { SectionTabs } from '../../layout/section-tabs';
import { Kpi, LIST_UI } from '../../shared/ui';
import { REGISTRY_STYLES } from './registry-styles';

const FAMILIES: Record<string, string> = { IndustrialProtocol: 'Industrial protocols', IotProtocol: 'IoT and web protocols', DeviceSpecific: 'Device-specific integrations' };

/** What the platform can talk to, and what it cannot. Protocols without an adapter are listed too, so nobody assumes support. */
@Component({
  selector: 'app-adapters',
  imports: [LIST_UI, Kpi, FormsModule, SectionTabs],
  template: `
    <app-page-header heading="Protocols & Adapters" text="An adapter reads one kind of device. This page lists the adapters this installation has, and the protocols it has none for." />
    <app-section-tabs of="/registry" />
    <div class="stack">
      @if (catalogue.data(); as c) {
        <div class="kpis">
          <app-kpi label="Included adapters" icon="check-circle" [value]="included().length" tone="good" note="Ready to use" />
          <app-kpi label="Not included" icon="minus" [value]="c.entries.length - included().length" tone="neutral" note="Need an adapter to be written" />
          <app-kpi label="Secrets given to the platform" icon="key" [value]="c.secretNames.length" note="Names only, never values" />
        </div>
        @for (g of groups(); track g.family) {
          <section class="card">
            <div class="card-head"><h2>{{ g.label | tr }}</h2></div>
            <div class="table-wrap"><table><thead><tr><th>{{ 'Protocol' | tr }}</th><th>{{ 'Availability' | tr }}</th><th>{{ 'Devices are' | tr }}</th><th>{{ 'Can do' | tr }}</th><th>{{ 'Note' | tr }}</th></tr></thead><tbody>
              @for (e of g.entries; track e.key) {
                <tr [class.muted]="!e.adapter">
                  <td><strong>{{ e.name }}</strong><small class="mono">{{ e.key }}@if (e.adapter) { · v{{ e.adapter.version }}}</small></td>
                  <td><app-badge [value]="e.adapter ? 'Active' : 'Deprecated'" [text]="e.adapter ? 'Included' : 'Not included'" /></td>
                  <td>@if (e.adapter) {<span class="chip">{{ mode(e.adapter.mode) | tr }}</span>} @else {–}</td>
                  <td>@if (e.adapter; as a) {{{ 'Read values' | tr }}@if (a.supportsIdentification) {, {{ 'identify the device' | tr }}}@if (a.supportsDiscovery) {, {{ 'discover its values' | tr }}}} @else {{{ 'Nothing' | tr }}}</td>
                  <td>{{ e.note }}</td>
                </tr>
              }
            </tbody></table></div>
          </section>
        }
        <section class="card">
          <div class="card-head"><h2>{{ 'Secrets' | tr }}</h2></div>
          <p class="muted">{{ 'Adapter settings never hold a password or a key. They name a secret, and the platform is given its value where it runs, as the setting AdapterSecrets__NAME. Only the names are shown here.' | tr }}</p>
          @if (c.secretNames.length) {<div class="chips">@for (n of c.secretNames; track n) {<span class="chip mono"><app-icon name="key" [size]="13" />{{ n }}</span>}</div>}
          @else {<p class="muted">{{ 'No secret has been given to the platform.' | tr }}</p>}
        </section>
        @if (canManage) {
          <section class="card">
            <div class="card-head"><h2>{{ 'Check settings' | tr }}</h2><span class="muted">{{ 'Nothing is saved and no device is contacted' | tr }}</span></div>
            <div class="form-grid">
              <label class="field"><span>{{ 'Adapter' | tr }}</span><select name="key" [ngModel]="key()" (ngModelChange)="choose($event)">@for (e of included(); track e.key) {<option [value]="e.key">{{ e.name }}</option>}</select></label>
            </div>
            <label class="field"><span>{{ 'Settings (JSON)' | tr }}</span><textarea name="settings" class="mono" rows="10" spellcheck="false" [ngModel]="settings()" (ngModelChange)="settings.set($event)"></textarea></label>
            @if (error()) {<div class="form-error" role="alert">{{ error() }}</div>}
            @if (checked(); as r) {
              @if (r.valid) {<p class="tipbox"><app-icon name="check-circle" [size]="16" /><span>{{ 'The settings are complete.' | tr }}</span></p>}
              @for (p of r.problems; track p.field + p.message) {<p class="tipbox warning"><app-icon name="warning" [size]="16" /><span><strong class="mono">{{ p.field }}</strong> {{ p.message }}</span></p>}
            }
            <button type="button" class="btn primary" (click)="check()">{{ 'Check Settings' | tr }}</button>
          </section>
        }
        <section class="card">
          <div class="card-head"><h2>{{ 'A device with no adapter' | tr }}</h2></div>
          <p>{{ 'A device is supported when an adapter for its protocol exists. For any other device, an adapter is written against the adapter contract: describe itself, check its settings, connect, read values, and report failures in the common error form. The contract and a worked example are in the document "Adapter SDK" of this product.' | tr }}</p>
          <p class="muted mono">documentation/integration/adapter-sdk.md</p>
        </section>
      } @else {<section class="card"><app-state [loader]="catalogue" /></section>}
    </div>
  `,
  styles: [REGISTRY_STYLES, `tr.muted strong { color: var(--muted); font-weight: 500; }`],
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class Adapters {
  private readonly api = inject(ApiClient);
  readonly canManage = inject(AuthService).can('devices.manage');
  readonly mode = modeLabel;
  readonly catalogue = new Loader(() => this.api.get<AdapterCatalogueDto>('integration/adapters')).load();
  readonly included = computed(() => (this.catalogue.data()?.entries ?? []).filter((e) => e.adapter));
  readonly groups = computed(() => {
    const entries = this.catalogue.data()?.entries ?? [];
    return Object.entries(FAMILIES).map(([family, label]) => ({ family, label, entries: entries.filter((e: IntegrationEntryDto) => e.family === family) })).filter((g) => g.entries.length);
  });

  readonly key = signal('modbus-tcp');
  readonly settings = signal(JSON.stringify(ADAPTER_EXAMPLES['modbus-tcp'], null, 2));
  readonly error = signal('');
  readonly checked = signal<{ valid: boolean; problems: ConfigurationProblemDto[] } | null>(null);

  choose(key: string): void {
    this.key.set(key);
    this.settings.set(JSON.stringify(ADAPTER_EXAMPLES[key] ?? {}, null, 2));
    this.checked.set(null);
  }

  check(): void {
    let settings: unknown;
    try {
      settings = JSON.parse(this.settings());
    } catch {
      this.error.set('The settings are not valid JSON.');
      this.checked.set(null);
      return;
    }
    this.error.set('');
    this.api.post<{ valid: boolean; problems: ConfigurationProblemDto[] }>('integration/validate', { adapterKey: this.key(), settings }).subscribe({
      next: (r) => this.checked.set(r),
      error: (e: unknown) => this.error.set(errorMessage(e)),
    });
  }
}
