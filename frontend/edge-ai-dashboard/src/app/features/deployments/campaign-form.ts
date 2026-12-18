import { ChangeDetectionStrategy, Component, computed, effect, inject, input, linkedSignal, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { Router, RouterLink } from '@angular/router';
import { forkJoin, switchMap, tap } from 'rxjs';
import { ApiClient, Page, errorMessage } from '../../core/api-client';
import { CampaignDto, CompatibilityDto, DeviceGroupDto, DeviceSummaryDto, DeviceValidationDto, ModelVersionDto, ValidationReportDto } from '../../core/api.models';
import { DeviceClasses, shortClass } from '../../core/device-classes.service';
import { AsPipe, duration } from '../../core/format';
import { Loader } from '../../core/loader';
import { TranslatePipe } from '../../core/preferences.service';
import { Feedback } from '../../shared/dialogs';
import { Icon } from '../../shared/icons';
import { Hint } from '../../shared/tip';
import { Badge, Empty, PageHeader, State } from '../../shared/ui';
import { Cell, Cells, Pipeline, Segment, SplitBar, Stage, Stepper } from '../../shared/widgets';
import { Decisions } from './decisions';
import { releasedVersions } from './released-versions';

const STEPS = ['Choose Model', 'Select Devices', 'Check Compatibility', 'Review Deployment', 'Start Deployment'];
const CHECK = 2;
const REVIEW = 3;

interface Preset {
  name: string;
  text: string;
  canaryPercent: number;
  healthWindowSeconds: number;
  maxErrorPercent: number;
  maxP95LatencyMs: number;
  minInferenceSamples: number;
}

const PRESETS: Preset[] = [
  { name: 'Cautious', text: '5% of the devices first, watched for 5 minutes', canaryPercent: 5, healthWindowSeconds: 300, maxErrorPercent: 2, maxP95LatencyMs: 300, minInferenceSamples: 50 },
  { name: 'Standard', text: '10% of the devices first, watched for 1 minute', canaryPercent: 10, healthWindowSeconds: 60, maxErrorPercent: 5, maxP95LatencyMs: 500, minInferenceSamples: 20 },
  { name: 'Demonstration', text: '10% of the devices first, watched for 20 seconds', canaryPercent: 10, healthWindowSeconds: 20, maxErrorPercent: 5, maxP95LatencyMs: 500, minInferenceSamples: 10 },
];

/** The platform saves a deployment only when every device fits. This compares them first, so that the misfits can be shown. */
export function compare(version: string, fit: CompatibilityDto, found: DeviceSummaryDto[]): ValidationReportDto {
  const types = new Map(fit.deviceClasses.map((c) => [c.code, c]));
  const devices = [...new Map(found.map((d) => [d.id, d])).values()].map<DeviceValidationDto>((d) => {
    const type = types.get(d.deviceClassCode);
    const isCompatible = !!type?.isCompatible && type.isTargeted;
    return { deviceId: d.id, deviceCode: d.deviceCode, deviceName: d.name, deviceClassCode: d.deviceClassCode, status: d.status, isCompatible, reason: isCompatible ? null : (type?.reason ?? 'The model was not prepared for this device type.') };
  });
  const count = (test: (d: DeviceValidationDto) => boolean) => devices.filter(test).length;
  const incompatibleCount = count((d) => !d.isCompatible);
  return { modelVersionId: version, isValid: devices.length > 0 && incompatibleCount === 0, deviceCount: devices.length, incompatibleCount, maintenanceCount: count((d) => d.status === 'Maintenance'), offlineCount: count((d) => d.status === 'Offline'), canaryCount: 0, devices };
}

/**
 * Five steps from a model to running devices. The third step saves the deployment as a draft, because the platform checks
 * every device of a saved deployment; later steps change the same draft. Nothing reaches a device before the last step.
 */
@Component({
  selector: 'app-campaign-form',
  imports: [PageHeader, State, Empty, Badge, Stepper, Pipeline, Cells, SplitBar, Icon, Hint, FormsModule, RouterLink, AsPipe, TranslatePipe],
  template: `
    <app-page-header heading="Create Deployment" text="The model goes to a few devices first. If they stay healthy, the rest follow. If not, the previous version is restored." />
    @if (versions.data(); as list) {
      @if (list.length) {
        <div class="split">
          <div class="card">
            <app-stepper [steps]="steps" [current]="step()" [locked]="busy()" (chosen)="step.set($event)" />
            @if (error()) {<div class="form-error" role="alert"><app-icon name="alert-circle" />{{ error() }}</div>}
            <fieldset [disabled]="busy()">
              @switch (step()) {
                @case (0) {
                  <h2>{{ 'Which model do you want to deploy?' | tr }}</h2>
                  <p class="muted">{{ 'Only signed and released versions are listed.' | tr }}</p>
                  <div class="choices">
                    @for (v of list; track v.id) {
                      <label class="choice" [class.on]="v.id === versionId()">
                        <input type="radio" name="version" [value]="v.id" [checked]="v.id === versionId()" (change)="pick(v)" />
                        <span><strong>{{ v.modelName }}</strong><span class="chips"><span class="ver">{{ v.version }}</span><span class="signed"><app-icon name="shield" [size]="13" />{{ 'Signed' | tr }}</span></span><small>{{ classNames(v) }}</small><small>{{ 'Released' | tr }} {{ v.releasedAt | as: 'ago' }}</small></span>
                      </label>
                    }
                  </div>
                  <label class="field name"><span>{{ 'Deployment Name' | tr }}</span><input name="name" required maxlength="128" [(ngModel)]="name" (input)="named.set(true)" /><small>{{ 'Shown in every list and in the audit logs.' | tr }}</small></label>
                }
                @case (1) {
                  <h2>{{ 'Which devices should receive it?' | tr }}</h2>
                  <p class="muted">{{ 'Choose one or more device groups.' | tr }}</p>
                  @if (groups.data(); as all) {
                    <div class="choices">
                      @for (g of all; track g.id) {
                        <label class="choice" [class.on]="groupIds().includes(g.id)">
                          <input type="checkbox" [checked]="groupIds().includes(g.id)" (change)="toggle(g.id)" />
                          <span class="wide"><strong>{{ g.name }}</strong><small>{{ g.description || ('No description' | tr) }}</small><app-split-bar [segments]="breakdown(g)" [legend]="false" /><small>{{ g.deviceCount }} {{ (g.deviceCount === 1 ? 'device' : 'devices') | tr }}, {{ online(g) }} {{ 'online' | tr }}</small></span>
                        </label>
                      } @empty {<app-empty icon="layers" heading="No device groups yet" text="Put your devices into a group first. Deployments always go to groups."><a class="btn primary" routerLink="/devices/groups">{{ 'Create Device Group' | tr }}</a></app-empty>}
                    </div>
                    @if (groupIds().length) {<p class="picked"><app-icon name="cpu" [size]="17" /><strong>{{ selectedDevices() }} {{ (selectedDevices() === 1 ? 'device' : 'devices') | tr }}</strong> {{ 'selected' | tr }}</p>}
                  } @else {<app-state [loader]="groups" [lines]="3" />}
                }
                @case (2) {
                  @if (report(); as r) {
                    <div class="banner" [class]="r.isValid ? 'good' : 'critical'"><span class="banner-icon"><app-icon [name]="r.isValid ? 'check-circle' : 'alert-circle'" [size]="20" /></span>
                      <div><h2>{{ (r.isValid ? 'Compatibility Check Passed' : 'Some Devices Cannot Run This Model') | tr }}</h2><p>{{ verdict(r) }}</p></div></div>
                    <app-split-bar [segments]="reportParts()" />
                    <app-cells [cells]="reportCells()" [more]="r.deviceCount - reportCells().length" />
                    @if (rejected().length) {
                      <ul class="rejected">@for (d of rejected(); track d.deviceId) {<li><app-badge value="Failed" text="Not compatible" /><span><strong>{{ d.deviceName }}</strong><small>{{ d.reason }}</small></span></li>}</ul>
                    }
                  } @else if (busy()) {
                    <div class="state"><span class="state-icon"><app-icon name="scan" [size]="24" /></span><strong>{{ 'Checking every device…' | tr }}</strong><p>{{ 'Device type, available memory and agent version are compared with the model.' | tr }}</p></div>
                  } @else {
                    <app-empty icon="scan" heading="Compatibility not checked" text="The platform compares every device with the model. Nothing is sent yet." />
                  }
                }
                @case (3) {
                  <h2>{{ 'How carefully should it go out?' | tr }}</h2>
                  <p class="muted">{{ 'Every deployment starts small. Choose how long the first devices are watched.' | tr }}</p>
                  <div class="choices">
                    @for (p of presets; track p.name) {
                      <label class="choice" [class.on]="preset() === p.name"><input type="radio" name="preset" [checked]="preset() === p.name" (change)="apply(p)" /><span><strong>{{ p.name | tr }}</strong><small>{{ p.text | tr }}</small></span></label>
                    }
                    <label class="choice" [class.on]="preset() === 'Custom'"><input type="radio" name="preset" [checked]="preset() === 'Custom'" (change)="preset.set('Custom')" /><span><strong>{{ 'Custom' | tr }}</strong><small>{{ 'Set your own limits' | tr }}</small></span></label>
                  </div>
                  @if (preset() === 'Custom') {
                    <div class="form-grid custom">
                      <label class="field"><span>{{ 'First devices (%)' | tr }} <app-hint text="The canary: a small share of the fleet that receives the model before all others. At least one device." /></span><input type="number" name="canary" min="1" max="100" [(ngModel)]="canaryPercent" /></label>
                      <label class="field"><span>{{ 'Watch them for (seconds)' | tr }}</span><input type="number" name="window" min="10" max="86400" [(ngModel)]="healthWindowSeconds" /></label>
                      <label class="field"><span>{{ 'Highest error rate (%)' | tr }}</span><input type="number" name="errors" min="0" max="100" step="0.1" [(ngModel)]="maxErrorPercent" /></label>
                      <label class="field"><span>{{ 'Slowest response (ms)' | tr }} <app-hint text="95% of all inferences must be faster than this." /></span><input type="number" name="latency" min="1" [(ngModel)]="maxP95LatencyMs" /></label>
                      <label class="field"><span>{{ 'Inferences needed' | tr }} <app-hint text="The health check waits for this many inferences, so an idle device is never judged on no data." /></span><input type="number" name="samples" min="0" [(ngModel)]="minInferenceSamples" /></label>
                    </div>
                  }
                  <div class="form-grid more">
                    <label class="switch"><input type="checkbox" name="auto" [(ngModel)]="autoRollback" /><span><strong>{{ 'Automatic Rollback' | tr }}</strong><small>{{ (autoRollback() ? 'If the health check fails, the previous version is restored at once.' : 'If the health check fails, the deployment stops and a person must roll back.') | tr }}</small></span></label>
                    <label class="field"><span>{{ 'Start Later (optional)' | tr }}</span><input type="datetime-local" name="schedule" [(ngModel)]="scheduledAt" /></label>
                  </div>
                }
                @case (4) {
                  <h2>{{ (draft()?.approvalRequired ? 'Ready for approval' : scheduledAt() ? 'Ready and scheduled' : 'Ready to start') | tr }}</h2>
                  <p class="muted">{{ (draft()?.approvalRequired ? 'A second person must confirm this deployment before any device receives it.' : 'Devices receive the model as soon as you start.') | tr }}</p>
                  <div class="plan"><app-pipeline [stages]="plan()" /></div>
                  <ul class="promise">
                    <li><app-icon name="check" [size]="16" />{{ canaryCount() }} {{ (canaryCount() === 1 ? 'device receives' : 'devices receive') | tr }} {{ chosen()?.modelName }} {{ chosen()?.version }} {{ 'first' | tr }}</li>
                    <li><app-icon name="check" [size]="16" />{{ 'The platform watches errors and response time for' | tr }} {{ span(healthWindowSeconds()) }}</li>
                    <li><app-icon name="check" [size]="16" />{{ 'If all is well, the other devices follow:' | tr }} {{ taking() - canaryCount() }}</li>
                    <li><app-icon name="check" [size]="16" />{{ (autoRollback() ? 'If not, the previous version is restored automatically' : 'If not, the deployment stops and waits for you') | tr }}</li>
                  </ul>
                }
              }
            </fieldset>
            <div class="step-foot">
              <button type="button" class="btn" [disabled]="step() === 0 || busy()" (click)="back()"><app-icon name="arrow-left" [size]="16" />{{ 'Back' | tr }}</button>
              <div class="actions">
                @if (step() === 2 && report() && !report()!.isValid) {<button type="button" class="btn" [disabled]="busy()" (click)="check()">{{ 'Check Again' | tr }}</button>}
                @if (step() < 4) {
                  <button type="button" class="btn primary next" [disabled]="busy() || !stepReady()" (click)="next()">@if (busy()) {<app-icon name="loader" [spin]="true" [size]="16" />}{{ nextLabel() | tr }}@if (!busy()) {<app-icon name="arrow-right" [size]="16" />}</button>
                } @else {
                  <a class="btn" [routerLink]="['/deployments', draft()!.id]">{{ (scheduledAt() ? 'Open Scheduled Deployment' : 'Keep as Draft') | tr }}</a>
                  @if (draft()!.approvalRequired) {<button type="button" class="btn primary large" [disabled]="busy()" (click)="decisions.ask(draft()!.id, open)"><app-icon name="check-square" [size]="17" />{{ 'Ask for Approval' | tr }}</button>}
                  @else if (!scheduledAt()) {<button type="button" class="btn primary large" [disabled]="busy()" (click)="start()"><app-icon name="rocket" [size]="17" />{{ 'Start Deployment' | tr }}</button>}
                }
              </div>
            </div>
          </div>
          <aside class="card summary-card" aria-live="polite">
            <h2>{{ 'Your Deployment' | tr }}</h2>
            <dl class="facts">
              <dt>{{ 'Model' | tr }}</dt><dd>@if (chosen(); as v) {{{ v.modelName }} <span class="ver">{{ v.version }}</span>} @else {–}</dd>
              <dt>{{ 'Devices' | tr }}</dt><dd>{{ groupIds().length ? selectedDevices() + ' · ' + selectedNames() : '–' }}</dd>
              @if (step() >= 3) {
                <dt>{{ 'First devices' | tr }}</dt><dd>{{ canaryCount() }} ({{ canaryPercent() }}%)</dd>
                <dt>{{ 'Watched for' | tr }}</dt><dd>{{ span(healthWindowSeconds()) }}</dd>
                <dt>{{ 'Error limit' | tr }}</dt><dd>{{ maxErrorPercent() }}%</dd>
                <dt>{{ 'Latency limit' | tr }}</dt><dd>{{ maxP95LatencyMs() }} ms</dd>
                <dt>{{ 'If it fails' | tr }}</dt><dd>{{ (autoRollback() ? 'Automatic rollback' : 'Stop and wait') | tr }}</dd>
                <dt>{{ 'Start' | tr }}</dt><dd>{{ scheduledAt() ? (scheduledAt() | as: 'date') : ('When you confirm' | tr) }}</dd>
              }
            </dl>
            <p class="support foot"><app-icon name="shield" [size]="15" />{{ (draft() ? 'Saved as a draft. Nothing has been sent to a device.' : 'Nothing is sent to a device before the last step.') | tr }}</p>
          </aside>
        </div>
      } @else {<div class="card"><app-empty icon="box" heading="No model is ready to deploy" text="Upload a model, or release a signed version in the Model Registry."><div class="actions"><a class="btn" routerLink="/models">{{ 'Open Model Registry' | tr }}</a><a class="btn primary" routerLink="/models/upload">{{ 'Upload Model' | tr }}</a></div></app-empty></div>}
    } @else {<div class="card"><app-state [loader]="versions" /></div>}
  `,
  styles: `
    fieldset { min-height: 250px; }
    fieldset h2 { font-size: 18px; }
    fieldset > .muted { margin: 3px 0 16px; }
    .choice .chips { margin: 3px 0; align-items: center; }
    .choice .wide { flex: 1; gap: 6px; }
    .signed { display: inline-flex; gap: 4px; align-items: center; color: var(--good); font-size: 12px; font-weight: 500; }
    .name { max-width: 460px; }
    .picked { display: flex; gap: 7px; align-items: center; margin: 0; }
    .picked app-icon { color: var(--accent); }
    .banner { margin-bottom: 20px; }
    app-cells { display: block; margin-top: 18px; }
    .rejected { list-style: none; padding: 0; margin: 18px 0 0; display: grid; gap: 8px; }
    .rejected li { display: flex; gap: 12px; align-items: baseline; }
    .rejected small { display: block; color: var(--muted); }
    .state app-icon { animation: breathe-icon 1.2s ease-in-out infinite; }
    @keyframes breathe-icon { 50% { opacity: .45; transform: scale(.9); } }
    .custom { background: var(--sunken); border-radius: 10px; padding: 16px 18px 2px; margin-bottom: 18px; }
    .more { align-items: start; }
    .switch { display: flex; gap: 11px; align-items: flex-start; cursor: pointer; }
    .switch input { margin-top: 3px; }
    .switch small { display: block; color: var(--muted); }
    .plan { background: var(--sunken); border-radius: 12px; padding: 22px 12px 16px; margin: 18px 0; }
    .promise { list-style: none; margin: 0; padding: 0; display: grid; gap: 9px; }
    .promise li { display: flex; gap: 10px; align-items: center; }
    .promise app-icon { color: var(--good); }
    .foot { display: flex; gap: 8px; margin: 18px 0 0; padding-top: 14px; border-top: 1px solid var(--line); }
    .foot app-icon { margin-top: 2px; }
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class CampaignForm {
  readonly decisions = inject(Decisions);
  private readonly api = inject(ApiClient);
  private readonly router = inject(Router);
  private readonly feedback = inject(Feedback);
  private readonly deviceClasses = inject(DeviceClasses).load();
  /** Preselected version from the address. */
  readonly version = input<string>();
  readonly steps = STEPS;
  readonly presets = PRESETS;
  readonly span = duration;
  readonly step = signal(0);
  readonly versions = new Loader(() => releasedVersions(this.api)).load();
  readonly groups = new Loader(() => this.api.get<DeviceGroupDto[]>('device-groups')).load();
  readonly versionId = linkedSignal(() => this.version() ?? this.versions.data()?.[0]?.id ?? '');
  readonly chosen = computed(() => this.versions.data()?.find((v) => v.id === this.versionId()) ?? null);
  readonly name = signal('');
  /** The user wrote the name; it no longer follows the chosen model. */
  readonly named = signal(false);
  readonly groupIds = signal<string[]>([]);
  readonly preset = signal('Standard');
  readonly canaryPercent = signal(10);
  readonly healthWindowSeconds = signal(60);
  readonly maxErrorPercent = signal(5);
  readonly maxP95LatencyMs = signal(500);
  readonly minInferenceSamples = signal(20);
  readonly autoRollback = signal(true);
  readonly scheduledAt = signal('');
  readonly draft = signal<CampaignDto | null>(null);
  readonly report = signal<ValidationReportDto | null>(null);
  readonly busy = signal(false);
  readonly open = () => void this.router.navigate(['/deployments', this.draft()!.id]);
  readonly error = signal('');
  readonly selectedGroups = computed(() => (this.groups.data() ?? []).filter((g) => this.groupIds().includes(g.id)));
  readonly selectedNames = computed(() => this.selectedGroups().map((g) => g.name).join(', '));
  readonly selectedDevices = computed(() => this.selectedGroups().reduce((sum, g) => sum + g.deviceCount, 0));
  /** Devices that take part: those in maintenance are skipped. */
  readonly taking = computed(() => (this.report() ? this.report()!.deviceCount - this.report()!.maintenanceCount : this.selectedDevices()));
  readonly canaryCount = computed(() => Math.max(1, Math.ceil((this.taking() * this.canaryPercent()) / 100)));
  readonly planReady = computed(() => this.canaryPercent() >= 1 && this.canaryPercent() <= 100 && this.healthWindowSeconds() >= 10 && this.maxErrorPercent() >= 0 && this.maxErrorPercent() <= 100 && this.maxP95LatencyMs() >= 1 && this.minInferenceSamples() >= 0);
  readonly stepReady = computed(() => [this.name().trim() !== '' && this.versionId() !== '', this.groupIds().length > 0 && this.selectedDevices() > 0, this.report()?.isValid ?? false, this.planReady()][this.step()] ?? true);
  readonly nextLabel = computed(() => (this.busy() ? (this.step() === CHECK ? 'Checking…' : 'Saving…') : this.step() === 1 ? 'Check Compatibility' : 'Continue'));
  readonly rejected = computed(() => (this.report()?.devices ?? []).filter((d) => !d.isCompatible).slice(0, 20));
  readonly reportCells = computed(() => (this.report()?.devices ?? []).slice(0, 200).map((d) => this.cell(d)));
  readonly reportParts = computed<Segment[]>(() => {
    const r = this.report();
    if (!r) return [];
    const count = (tone: string) => r.devices.filter((d) => this.cell(d).tone === tone).length;
    const parts: Segment[] = [{ name: 'Ready', value: count('good'), tone: 'good' }];
    if (r.offlineCount) parts.push({ name: 'Offline, updated when they return', value: r.offlineCount, tone: 'warning' });
    if (r.maintenanceCount) parts.push({ name: 'In maintenance, skipped', value: r.maintenanceCount, tone: 'neutral' });
    if (r.incompatibleCount) parts.push({ name: 'Not compatible', value: r.incompatibleCount, tone: 'critical' });
    return parts;
  });
  readonly plan = computed<Stage[]>(() => {
    const rest = Math.max(0, this.taking() - this.canaryCount());
    return [
      { name: `${this.canaryPercent()}% Canary Deployment`, state: 'waiting', note: `${this.canaryCount()} device${this.canaryCount() === 1 ? '' : 's'} first` },
      { name: 'Health Check', state: 'waiting', note: `Watched for ${duration(this.healthWindowSeconds())}` },
      { name: '100% Rollout', state: 'waiting', note: `${rest} more device${rest === 1 ? '' : 's'}` },
    ];
  });

  constructor() {
    effect(() => {
      const v = this.chosen();
      if (v && !this.named()) {
        this.name.set(`${v.modelName} ${v.version}`);
      }
    });
  }

  classNames(v: ModelVersionDto): string {
    return v.targetDeviceClasses.map((c) => shortClass(c.name)).join(', ');
  }

  online = (g: DeviceGroupDto): number => Object.entries(g.statusBreakdown ?? {}).reduce((sum, [k, n]) => sum + (k === 'Online' || k === 'DeploymentInProgress' ? n : 0), 0);
  breakdown = (g: DeviceGroupDto): Segment[] => [{ name: 'Online', value: this.online(g), tone: 'good' }, { name: 'Offline or in maintenance', value: g.deviceCount - this.online(g), tone: 'neutral' }];

  verdict(r: ValidationReportDto): string {
    if (!r.isValid) return r.incompatibleCount > 0 ? `${r.incompatibleCount} of ${r.deviceCount} devices cannot run this version. Go back and choose another device group or model.` : 'No device of this group can be updated now. Go back and choose another device group.';
    return r.deviceCount === 1 ? 'The device can run this model.' : `All ${r.deviceCount} devices can run this model.`;
  }

  private cell(d: DeviceValidationDto): Cell {
    const type = this.deviceClasses.name(d.deviceClassCode);
    const link = `/devices/${d.deviceId}`;
    if (!d.isCompatible) return { id: d.deviceId, name: d.deviceName, tone: 'critical', note: d.reason ?? 'Not compatible', link };
    if (d.status === 'Maintenance') return { id: d.deviceId, name: d.deviceName, tone: 'neutral', icon: 'wrench', note: 'In maintenance, skipped', link };
    if (d.status === 'Offline') return { id: d.deviceId, name: d.deviceName, tone: 'warning', icon: 'wifi-off', note: 'Offline, updated when it returns', link };
    return { id: d.deviceId, name: d.deviceName, tone: 'good', note: `${type}, ready`, link };
  }

  pick(v: ModelVersionDto): void {
    this.versionId.set(v.id);
    this.report.set(null);
  }

  toggle(id: string): void {
    this.groupIds.update((g) => (g.includes(id) ? g.filter((x) => x !== id) : [...g, id]));
    this.report.set(null);
  }

  apply(p: Preset): void {
    this.preset.set(p.name);
    this.canaryPercent.set(p.canaryPercent);
    this.healthWindowSeconds.set(p.healthWindowSeconds);
    this.maxErrorPercent.set(p.maxErrorPercent);
    this.maxP95LatencyMs.set(p.maxP95LatencyMs);
    this.minInferenceSamples.set(p.minInferenceSamples);
  }

  back(): void {
    this.error.set('');
    this.step.update((s) => s - 1);
  }

  next(): void {
    this.error.set('');
    if (this.step() === 1) {
      this.step.set(CHECK);
      this.check();
    } else if (this.step() === REVIEW) {
      this.save(() => this.step.set(REVIEW + 1));
    } else {
      this.step.update((s) => s + 1);
    }
  }

  check(): void {
    const v = this.chosen()!;
    this.report.set(null);
    this.error.set('');
    this.busy.set(true);
    forkJoin({
      fit: this.api.get<CompatibilityDto>(`models/${v.modelId}/versions/${v.id}/compatibility`),
      pages: forkJoin(this.groupIds().map((groupId) => this.api.get<Page<DeviceSummaryDto>>('devices', { groupId, pageSize: 200 }))),
    }).subscribe({
      next: ({ fit, pages }) => {
        const report = compare(v.id, fit, pages.flatMap((p) => p.items));
        if (report.isValid) {
          this.save();
        } else {
          this.report.set(report);
          this.busy.set(false);
        }
      },
      error: (e: unknown) => {
        this.error.set(errorMessage(e));
        this.busy.set(false);
      },
    });
  }

  async start(): Promise<void> {
    this.busy.set(true);
    this.api.post(`deployments/${this.draft()!.id}/start`).subscribe({
      next: () => {
        this.feedback.done('Deployment started');
        this.open();
      },
      error: (e) => {
        this.busy.set(false);
        this.feedback.failed(e);
      },
    });
  }

  /** Saves the draft (the first time it is created) and lets the platform check every device. */
  private save(done?: () => void): void {
    this.busy.set(true);
    const body = {
      name: this.name().trim(), description: null, modelVersionId: this.versionId(), deviceGroupIds: this.groupIds(), canaryPercent: this.canaryPercent(), healthWindowSeconds: this.healthWindowSeconds(), maxErrorRate: this.maxErrorPercent() / 100,
      maxP95LatencyMs: this.maxP95LatencyMs(), minInferenceSamples: this.minInferenceSamples(), autoRollback: this.autoRollback(), offlineGraceMinutes: this.draft()?.offlineGraceMinutes, scheduledAt: this.scheduledAt() ? new Date(this.scheduledAt()).toISOString() : null,
    };
    const draft = this.draft();
    (draft ? this.api.put<CampaignDto>(`deployments/${draft.id}`, body) : this.api.post<CampaignDto>('deployments', body))
      .pipe(
        tap((c) => this.draft.set(c)),
        switchMap((c) => this.api.post<ValidationReportDto>(`deployments/${c.id}/validate`)),
      )
      .subscribe({
        next: (report) => {
          this.report.set(report);
          this.busy.set(false);
          done?.();
        },
        error: (e: unknown) => {
          this.error.set(errorMessage(e));
          this.busy.set(false);
        },
      });
  }
}
