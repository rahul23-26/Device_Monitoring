import { ChangeDetectionStrategy, Component, computed, effect, inject, input, signal, untracked } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { RouterLink } from '@angular/router';
import { Observable } from 'rxjs';
import { ApiClient, Page, errorMessage } from '../../core/api-client';
import { DeviceGroupDto, ModelDto, ModelVersionDto } from '../../core/api.models';
import { Loader } from '../../core/loader';
import { CompatibilityCheckDto, CompatibilityResult, DeviceCompatibilityDto, ProjectDto, RESULTS, RegistryDeviceDto, modeLabel } from '../../core/registry.models';
import { Kpi, LIST_UI } from '../../shared/ui';
import { REGISTRY_STYLES } from './registry-styles';

/** Badge state that carries the right colour and symbol for each result. */
const RESULT_STATE: Record<CompatibilityResult, string> = { DIRECT_EXECUTION_SUPPORTED: 'Pass', GATEWAY_EXECUTION_REQUIRED: 'Notified', COMPATIBLE_WITH_WARNING: 'Warning', INCOMPATIBLE: 'Fail', COMPATIBILITY_UNKNOWN: 'Deprecated' };
const OUTCOME_STATE: Partial<Record<string, string>> = { Pass: 'Pass', Warning: 'Warning', Fail: 'Fail', Unknown: 'Deprecated' };
const ORDER: CompatibilityResult[] = ['DIRECT_EXECUTION_SUPPORTED', 'GATEWAY_EXECUTION_REQUIRED', 'COMPATIBLE_WITH_WARNING', 'COMPATIBILITY_UNKNOWN', 'INCOMPATIBLE'];

/** Names of the checks in words. A check without an entry is shown by its own name. */
const CHECKS: Record<string, string> = {
  execution: 'Where the model would run', gateway_execution: 'Running on the gateway', runtime: 'Model runtime', architecture: 'Processor architecture', operating_system: 'Operating system', memory: 'Memory', storage: 'Storage',
  operator_set: 'Operator set of the model', operator_set_basis: 'Basis of the operator set check', operators: 'Operators of the model', execution_provider: 'Execution provider', external_data: 'Files beside the model',
  model_file: 'Model file', model_validation: 'Inspection of the model', input_data: 'Data for the model input', data_source_connectivity: 'Reading the source device', capability_source: 'Origin of the facts used',
};

/** Checks one model version against one device, a group, a project or the first 200 devices, and shows every reason. */
@Component({
  selector: 'app-compatibility',
  imports: [LIST_UI, Kpi, FormsModule, RouterLink],
  template: `
    <app-page-header heading="Compatibility Checker" text="Can this model run for this device, and where? Every answer comes with its reasons. A fact that is not known gives the answer unknown, never compatible." />
    <div class="stack">
      <section class="card">
        <div class="form-grid">
          <label class="field"><span>{{ 'Model' | tr }}</span><select name="model" [ngModel]="modelId()" (ngModelChange)="chooseModel($event)"><option value="">{{ 'Choose a model' | tr }}</option>@for (m of models.data()?.items ?? []; track m.id) {<option [value]="m.id">{{ m.name }}</option>}</select></label>
          <label class="field"><span>{{ 'Version' | tr }}</span><select name="version" [disabled]="!modelId()" [ngModel]="versionId()" (ngModelChange)="chooseVersion($event)"><option value="">{{ 'Choose a version' | tr }}</option>@for (v of versions.data() ?? []; track v.id) {<option [value]="v.id">{{ v.version }} · {{ v.status | tr }}</option>}</select></label>
          <label class="field"><span>{{ 'Check against' | tr }}</span><select name="scope" [ngModel]="scope()" (ngModelChange)="scope.set($event)"><option value="device">{{ 'One device' | tr }}</option><option value="project">{{ 'The devices of a project' | tr }}</option><option value="group">{{ 'A device group' | tr }}</option><option value="all">{{ 'All devices (first 200)' | tr }}</option></select></label>
          @switch (scope()) {
            @case ('device') {<label class="field"><span>{{ 'Device' | tr }}</span><select name="device" [ngModel]="device()" (ngModelChange)="device.set($event)"><option value="">{{ 'Choose a device' | tr }}</option>@for (d of devices.data()?.items ?? []; track d.id) {<option [value]="d.id">{{ d.name }} ({{ d.deviceCode }})</option>}</select></label>}
            @case ('project') {<label class="field"><span>{{ 'Project' | tr }}</span><select name="project" [ngModel]="projectId()" (ngModelChange)="projectId.set($event)"><option value="">{{ 'Choose a project' | tr }}</option>@for (p of projects.data() ?? []; track p.id) {<option [value]="p.id">{{ p.name }}</option>}</select></label>}
            @case ('group') {<label class="field"><span>{{ 'Device group' | tr }}</span><select name="group" [ngModel]="groupId()" (ngModelChange)="groupId.set($event)"><option value="">{{ 'Choose a group' | tr }}</option>@for (g of groups.data() ?? []; track g.id) {<option [value]="g.id">{{ g.name }}</option>}</select></label>}
          }
        </div>
        @if (error()) {<div class="form-error" role="alert">{{ error() }}</div>}
        <div class="actions"><button type="button" class="btn primary" [disabled]="!ready() || busy()" (click)="run()">@if (busy()) {<app-icon name="loader" [spin]="true" [size]="15" />} @else {<app-icon name="check-square" [size]="15" />}{{ 'Check Compatibility' | tr }}</button>
          @if (versionId()) {<a class="btn" [routerLink]="['/models', modelId()]"><app-icon name="box" [size]="15" />{{ 'Model Inspection' | tr }}</a>}</div>
      </section>

      @if (results(); as rows) {
        @if (rows.length) {
          <div class="kpis">
            @for (r of order; track r) {<app-kpi [label]="words[r].label" [value]="count(rows, r)" [tone]="$any(words[r].tone)" [note]="words[r].text" />}
          </div>
          <section class="card">
            <div class="card-head"><h2>{{ fresh() ? ('Result of this check' | tr) : ('Results of earlier checks' | tr) }}</h2><span class="muted">{{ rows.length }} {{ (rows.length === 1 ? 'device' : 'devices') | tr }}</span></div>
            @for (r of rows; track r.deviceId) {
              <details class="result" [open]="rows.length === 1">
                <summary>
                  <span class="who"><strong>{{ r.deviceName }}</strong><small class="mono">{{ r.deviceCode }} · {{ mode(r.integrationMode) | tr }}</small></span>
                  <app-badge [value]="state[r.result]" [text]="words[r.result].label" />
                  <span class="where">@switch (r.executionPath) {
                    @case ('Direct') {{{ 'Runs on the device itself' | tr }}}
                    @case ('Gateway') {{{ 'Runs on the gateway' | tr }} <strong>{{ r.executionDeviceName }}</strong>}
                    @default {<span class="muted">{{ 'No place to run' | tr }}</span>}
                  }</span>
                  <span class="muted nowrap">{{ r.evaluatedAt | as: 'ago' }}</span>
                </summary>
                <p class="muted">{{ words[r.result].text | tr }} <a [routerLink]="['/registry', r.deviceId]">{{ 'Open the device' | tr }}</a></p>
                <div class="table-wrap"><table><thead><tr><th>{{ 'Check' | tr }}</th><th>{{ 'Outcome' | tr }}</th><th>{{ 'Reason' | tr }}</th></tr></thead><tbody>
                  @for (c of sorted(r.checks); track c.check + c.reason) {<tr><td>{{ checkName(c.check) | tr }}<small class="mono">{{ c.check }}</small></td><td><app-badge [value]="outcome[c.outcome] ?? 'Deprecated'" [text]="c.outcome === 'Unknown' ? 'Not known' : c.outcome" /></td><td>{{ c.reason }}</td></tr>}
                </tbody></table></div>
              </details>
            }
          </section>
        } @else if (fresh()) {
          <section class="card"><app-empty icon="cpu" heading="No device to check" text="The project or group you chose has no device." /></section>
        }
      }
      @if (!versionId()) {
        <section class="card">
          <div class="card-head"><h2>{{ 'The five answers' | tr }}</h2></div>
          <div class="table-wrap"><table><tbody>
            @for (r of order; track r) {<tr><td><app-badge [value]="state[r]" [text]="words[r].label" /></td><td>{{ words[r].text | tr }}</td></tr>}
          </tbody></table></div>
        </section>
      }
    </div>
  `,
  styles: [REGISTRY_STYLES, `
    details.result { border-top: 1px solid var(--line); padding: 4px 0; }
    details.result > summary { width: 100%; color: var(--text); display: grid; grid-template-columns: auto minmax(160px, 1.2fr) auto minmax(0, 1.4fr) auto; gap: 14px; align-items: center; padding: 10px 0; font-weight: 400; font-size: 13.5px; }
    .who small { display: block; color: var(--muted); }
    @media (max-width: 900px) { details.result > summary { grid-template-columns: auto 1fr; } }
  `],
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class Compatibility {
  private readonly api = inject(ApiClient);
  /** From the address: a device page or a model page links here with its own id. */
  readonly deviceId = input<string>();
  readonly version = input<string>();
  readonly model = input<string>();

  readonly words = RESULTS;
  readonly state = RESULT_STATE;
  readonly outcome = OUTCOME_STATE;
  readonly order = ORDER;
  readonly mode = modeLabel;

  readonly modelId = signal('');
  readonly versionId = signal('');
  readonly scope = signal<'device' | 'project' | 'group' | 'all'>('device');
  readonly device = signal('');
  readonly projectId = signal('');
  readonly groupId = signal('');
  readonly busy = signal(false);
  readonly error = signal('');
  readonly fresh = signal(false);
  readonly results = signal<DeviceCompatibilityDto[] | null>(null);

  readonly models = new Loader(() => this.api.get<Page<ModelDto>>('models', { pageSize: 200, sort: 'name:asc' })).load();
  readonly versions = new Loader(() => this.api.get<ModelVersionDto[]>(`models/${this.modelId()}/versions`));
  readonly devices = new Loader(() => this.api.get<Page<RegistryDeviceDto>>('registry/devices', { pageSize: 200 })).load();
  readonly projects = new Loader(() => this.api.get<ProjectDto[]>('projects')).load();
  readonly groups = new Loader(() => this.api.get<DeviceGroupDto[]>('device-groups')).load();

  readonly ready = computed(() => {
    if (!this.versionId()) return false;
    switch (this.scope()) {
      case 'device': return !!this.device();
      case 'project': return !!this.projectId();
      case 'group': return !!this.groupId();
      default: return (this.devices.data()?.items.length ?? 0) > 0;
    }
  });

  constructor() {
    effect(() => {
      const wanted = { device: this.deviceId(), model: this.model(), version: this.version() };
      untracked(() => {
        if (wanted.device) this.device.set(wanted.device);
        if (wanted.model) {
          this.chooseModel(wanted.model);
          if (wanted.version) this.chooseVersion(wanted.version);
        }
      });
    });
  }

  chooseModel(id: string): void {
    this.modelId.set(id);
    this.versionId.set('');
    this.results.set(null);
    this.versions.data.set(undefined);
    if (id) this.versions.load();
  }

  /** Choosing a version shows what earlier checks of it found, until a new check is run. */
  chooseVersion(id: string): void {
    this.versionId.set(id);
    this.results.set(null);
    this.fresh.set(false);
    if (!id) return;
    this.api.get<DeviceCompatibilityDto[]>('compatibility', { versionId: id, deviceId: this.scope() === 'device' ? this.device() : '' }).subscribe({
      next: (rows) => {
        if (this.versionId() === id && !this.fresh()) this.results.set(rows);
      },
      error: () => undefined,
    });
  }

  run(): void {
    const version = this.versionId();
    const scope = this.scope();
    this.busy.set(true);
    this.error.set('');
    const request: Observable<DeviceCompatibilityDto | DeviceCompatibilityDto[]> = scope === 'device'
      ? this.api.post<DeviceCompatibilityDto>(`compatibility/${version}/devices/${this.device()}`)
      : this.api.post<DeviceCompatibilityDto[]>(`compatibility/${version}`, {
          deviceIds: scope === 'all' ? (this.devices.data()?.items ?? []).map((d) => d.id) : null, groupId: scope === 'group' ? this.groupId() : null, projectId: scope === 'project' ? this.projectId() : null,
        });
    request.subscribe({
      next: (answer) => {
        this.busy.set(false);
        this.fresh.set(true);
        this.results.set(Array.isArray(answer) ? answer : [answer]);
      },
      error: (e: unknown) => {
        this.busy.set(false);
        this.error.set(errorMessage(e));
      },
    });
  }

  count = (rows: DeviceCompatibilityDto[], result: CompatibilityResult): number => rows.filter((r) => r.result === result).length;
  checkName = (check: string): string => CHECKS[check] ?? check.replace(/_/g, ' ').replace(/^./, (c) => c.toUpperCase());

  /** What stops or questions the answer comes first. */
  sorted(checks: CompatibilityCheckDto[]): CompatibilityCheckDto[] {
    const rank: Record<string, number> = { Fail: 0, Unknown: 1, Warning: 2, Pass: 3 };
    return [...checks].sort((a, b) => (rank[a.outcome] ?? 4) - (rank[b.outcome] ?? 4));
  }
}
