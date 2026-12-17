import { ChangeDetectionStrategy, Component, computed, effect, inject, input, linkedSignal, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { Router, RouterLink } from '@angular/router';
import { catchError, forkJoin, map, of, switchMap } from 'rxjs';
import { ApiClient, Page, errorMessage } from '../../core/api-client';
import { CampaignDto, DeviceGroupDto, ModelDto, ModelVersionDto, ValidationReportDto } from '../../core/api.models';
import { AsPipe, words } from '../../core/format';
import { Loader } from '../../core/loader';
import { TranslatePipe } from '../../core/preferences.service';
import { Feedback } from '../../shared/dialogs';
import { Icon } from '../../shared/icons';
import { Badge, Empty, PageHeader, State } from '../../shared/ui';
import { Stepper } from '../../shared/widgets';
import { Decisions } from './decisions';

const STEPS = ['Version', 'Devices', 'Rollout plan', 'Check and start'];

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
  { name: 'Cautious', text: '5% canary watched for 5 minutes; 2% errors allowed', canaryPercent: 5, healthWindowSeconds: 300, maxErrorPercent: 2, maxP95LatencyMs: 300, minInferenceSamples: 50 },
  { name: 'Standard', text: '10% canary watched for 1 minute; 5% errors allowed', canaryPercent: 10, healthWindowSeconds: 60, maxErrorPercent: 5, maxP95LatencyMs: 500, minInferenceSamples: 20 },
  { name: 'Demonstration', text: '10% canary watched for 20 seconds; 5% errors allowed', canaryPercent: 10, healthWindowSeconds: 20, maxErrorPercent: 5, maxP95LatencyMs: 500, minInferenceSamples: 10 },
];

/** Four steps: version, devices, plan, check. The campaign is saved as a draft at the check; nothing reaches a device before the start. */
@Component({
  selector: 'app-campaign-form',
  imports: [PageHeader, State, Empty, Badge, Stepper, Icon, FormsModule, RouterLink, AsPipe, TranslatePipe],
  template: `
    <app-page-header heading="New campaign" text="The version goes to the canary devices first. If they stay healthy, all others follow; if not, it is rolled back." />
    @if (versions.data(); as list) {
      @if (list.length) {
        <div class="split">
          <div class="card">
            <app-stepper [steps]="steps" [current]="step()" [locked]="!!draft()" (chosen)="step.set($event)" />
            @if (error()) {<div class="form-error" role="alert">{{ error() }}</div>}
            <fieldset [disabled]="!!draft()">
              @switch (step()) {
                @case (0) {
                  <h3>{{ 'Which version goes out?' | tr }}</h3>
                  <div class="choices">
                    @for (v of list; track v.id) {
                      <label class="choice" [class.on]="v.id === versionId()">
                        <input type="radio" name="version" [value]="v.id" [checked]="v.id === versionId()" (change)="versionId.set(v.id)" />
                        <span><strong>{{ v.modelName }} {{ v.version }}</strong><small>{{ v.format }} · {{ classes(v) }}</small><small>{{ 'Released' | tr }} {{ v.releasedAt | as: 'ago' }}</small></span>
                      </label>
                    }
                  </div>
                  <label class="field"><span>{{ 'Campaign name' | tr }}</span><input name="name" required maxlength="128" [(ngModel)]="name" /><small>{{ 'Shown in every list and in the audit log.' | tr }}</small></label>
                }
                @case (1) {
                  <h3>{{ 'Which devices receive it?' | tr }}</h3>
                  @if (groups.data(); as all) {
                    <div class="choices">
                      @for (g of all; track g.id) {
                        <label class="choice" [class.on]="groupIds().includes(g.id)">
                          <input type="checkbox" [checked]="groupIds().includes(g.id)" (change)="toggle(g.id)" />
                          <span><strong>{{ g.name }}</strong><small>{{ g.deviceCount }} {{ 'device(s)' | tr }}@if (g.description) {, {{ g.description }}}</small><small>{{ breakdown(g) }}</small></span>
                        </label>
                      } @empty {<app-empty heading="No device groups" text="Create a group under Device groups first."><a class="btn" routerLink="/devices/groups">{{ 'Device groups' | tr }}</a></app-empty>}
                    </div>
                    <p class="muted">{{ selectedDevices() }} {{ 'device(s) selected. Devices in maintenance are skipped; a device that cannot run the version is listed in the check.' | tr }}</p>
                  } @else {<app-state [loader]="groups" [lines]="3" />}
                }
                @case (2) {
                  <h3>{{ 'How carefully?' | tr }}</h3>
                  <div class="choices">
                    @for (p of presets; track p.name) {
                      <label class="choice" [class.on]="preset() === p.name"><input type="radio" name="preset" [checked]="preset() === p.name" (change)="apply(p)" /><span><strong>{{ p.name | tr }}</strong><small>{{ p.text | tr }}</small></span></label>
                    }
                    <label class="choice" [class.on]="preset() === 'Custom'"><input type="radio" name="preset" [checked]="preset() === 'Custom'" (change)="preset.set('Custom')" /><span><strong>{{ 'Custom' | tr }}</strong><small>{{ 'Your own figures below' | tr }}</small></span></label>
                  </div>
                  <div class="form-grid">
                    <label class="field"><span>{{ 'Canary share (%)' | tr }}</span><input type="number" name="canary" min="1" max="100" [(ngModel)]="canaryPercent" (input)="preset.set('Custom')" /><small>{{ 'At least one device' | tr }}</small></label>
                    <label class="field"><span>{{ 'Watch the canary for (s)' | tr }}</span><input type="number" name="window" min="10" max="86400" [(ngModel)]="healthWindowSeconds" (input)="preset.set('Custom')" /></label>
                    <label class="field"><span>{{ 'Highest error rate (%)' | tr }}</span><input type="number" name="errors" min="0" max="100" step="0.1" [(ngModel)]="maxErrorPercent" (input)="preset.set('Custom')" /></label>
                    <label class="field"><span>{{ 'Highest latency, 95th percentile (ms)' | tr }}</span><input type="number" name="latency" min="1" [(ngModel)]="maxP95LatencyMs" (input)="preset.set('Custom')" /></label>
                    <label class="field"><span>{{ 'Fewest requests to judge' | tr }}</span><input type="number" name="samples" min="0" [(ngModel)]="minInferenceSamples" (input)="preset.set('Custom')" /><small>{{ 'An idle device is never judged on no data' | tr }}</small></label>
                    <label class="field"><span>{{ 'Start at (optional)' | tr }}</span><input type="datetime-local" name="schedule" [(ngModel)]="scheduledAt" /><small>{{ 'Empty: at once after the check and the approval' | tr }}</small></label>
                  </div>
                  <label class="check"><input type="checkbox" name="auto" [(ngModel)]="autoRollback" /> {{ 'Roll back automatically when the canary fails' | tr }}</label>
                  @if (!autoRollback()) {<p class="hint">{{ 'Without automatic rollback a failed canary only stops the campaign; someone must roll back by hand.' | tr }}</p>}
                }
                @case (3) {
                  <h3>{{ 'Check before start' | tr }}</h3>
                  @if (report(); as r) {
                    <div class="kpis report">
                      <div class="kpi"><div class="kpi-body"><span class="label">{{ 'Devices' | tr }}</span><strong>{{ r.deviceCount }}</strong></div></div>
                      <div class="kpi good"><div class="kpi-body"><span class="label">{{ 'Canary' | tr }}</span><strong>{{ r.canaryCount }}</strong></div></div>
                      <div class="kpi" [class.critical]="r.incompatibleCount > 0"><div class="kpi-body"><span class="label">{{ 'Not compatible' | tr }}</span><strong>{{ r.incompatibleCount }}</strong></div></div>
                      <div class="kpi" [class.warning]="r.maintenanceCount > 0"><div class="kpi-body"><span class="label">{{ 'In maintenance' | tr }}</span><strong>{{ r.maintenanceCount }}</strong></div></div>
                      <div class="kpi" [class.warning]="r.offlineCount > 0"><div class="kpi-body"><span class="label">{{ 'Offline now' | tr }}</span><strong>{{ r.offlineCount }}</strong></div></div>
                    </div>
                    @for (d of rejected(); track d.deviceId) {<div class="check"><app-badge value="Failed" /> {{ d.deviceName }}: {{ d.reason }}</div>}
                    <p class="hint">{{ (!r.isValid ? 'The campaign cannot start. Change the groups or the version.' : draft()!.approvalRequired ? 'The devices are ready. A second person must approve before the start.' : 'The campaign can start.') | tr }}</p>
                    <div class="actions">
                      @if (r.isValid && draft()!.approvalRequired) {<button type="button" class="btn primary" [disabled]="busy()" (click)="decisions.ask(draft()!.id, open)">{{ 'Ask for approval' | tr }}</button>}
                      @else if (r.isValid && !scheduledAt()) {<button type="button" class="btn primary" [disabled]="busy()" (click)="start()">{{ 'Start rollout' | tr }}</button>}
                      <a class="btn" [routerLink]="['/deployments', draft()!.id]">{{ (scheduledAt() ? 'Open scheduled campaign' : 'Keep as draft') | tr }}</a>
                      @if (!r.isValid) {<button type="button" class="btn" (click)="reset()">{{ 'Change and check again' | tr }}</button>}
                    </div>
                  } @else {
                    <p class="muted">{{ 'The platform lists every device of the chosen groups and whether it can run the version: online, right device class, agent compatible. Nothing is sent yet.' | tr }}</p>
                  }
                }
              }
            </fieldset>
            @if (!draft()) {
              <div class="step-foot">
                <button type="button" class="btn" [disabled]="step() === 0" (click)="step.set(step() - 1)"><app-icon name="arrow-left" [size]="16" />{{ 'Back' | tr }}</button>
                @if (step() < 3) {<button type="button" class="btn primary" [disabled]="!stepReady()" (click)="step.set(step() + 1)">{{ 'Next' | tr }}<app-icon name="arrow-right" [size]="16" /></button>}
                @else {<button type="button" class="btn primary" [disabled]="busy() || !ready()" (click)="check()"><app-icon name="check-square" [size]="16" />{{ busy() ? 'Checking…' : ('Check devices' | tr) }}</button>}
              </div>
            }
          </div>
          <aside class="card summary" aria-live="polite">
            <h2>{{ 'Summary' | tr }}</h2>
            <dl class="facts">
              <dt>{{ 'Version' | tr }}</dt><dd>{{ chosen() ? chosen()!.modelName + ' ' + chosen()!.version : '–' }}</dd>
              <dt>{{ 'Name' | tr }}</dt><dd>{{ name() || '–' }}</dd>
              <dt>{{ 'Groups' | tr }}</dt><dd>{{ groupNames() || '–' }}</dd>
              <dt>{{ 'Devices' | tr }}</dt><dd>{{ selectedDevices() }}</dd>
              <dt>{{ 'Canary' | tr }}</dt><dd>{{ canaryPercent() }}%, {{ healthWindowSeconds() }} s</dd>
              <dt>{{ 'Limits' | tr }}</dt><dd>{{ maxErrorPercent() }}% {{ 'errors' | tr }}, p95 {{ maxP95LatencyMs() }} ms, {{ minInferenceSamples() }} {{ 'requests' | tr }}</dd>
              <dt>{{ 'Rollback' | tr }}</dt><dd>{{ (autoRollback() ? 'Automatic' : 'By hand') | tr }}</dd>
              <dt>{{ 'Start' | tr }}</dt><dd>{{ scheduledAt() ? (scheduledAt() | as: 'date') : ('After the check' | tr) }}</dd>
            </dl>
            <p class="muted foot">{{ 'Nothing reaches a device before the check and, where required, the approval by a second person.' | tr }}</p>
          </aside>
        </div>
      } @else {<div class="card"><app-empty heading="No released version" text="Sign, verify and release a model version first."><a class="btn primary" routerLink="/models">{{ 'Open the model registry' | tr }}</a></app-empty></div>}
    } @else {<div class="card"><app-state [loader]="versions" /></div>}
  `,
  styles: `
    h3 { margin-bottom: 12px; font-size: 15px; }
    .report { margin-bottom: 14px; grid-template-columns: repeat(auto-fill, minmax(120px, 1fr)); }
    .report .kpi { padding: 10px 12px; }
    .report strong { font-size: 20px; }
    .foot { margin: 14px 0 0; font-size: 13px; }
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class CampaignForm {
  readonly decisions = inject(Decisions);
  private readonly api = inject(ApiClient);
  private readonly router = inject(Router);
  private readonly feedback = inject(Feedback);
  /** Preselected version from the address. */
  readonly version = input<string>();
  readonly steps = STEPS;
  readonly presets = PRESETS;
  readonly step = signal(0);
  readonly versions = new Loader(() =>
    this.api.get<Page<ModelDto>>('models', { status: 'Active', pageSize: 200, sort: 'name:asc' }).pipe(
      switchMap((page) => (page.items.length ? forkJoin(page.items.map((m) => this.api.get<ModelVersionDto[]>(`models/${m.id}/versions`))) : of([]))),
      map((lists) => lists.flat().filter((v) => v.status === 'Released')),
    ),
  ).load();
  readonly groups = new Loader(() => this.api.get<DeviceGroupDto[]>('device-groups')).load();
  readonly versionId = linkedSignal(() => this.version() ?? this.versions.data()?.[0]?.id ?? '');
  readonly chosen = computed(() => this.versions.data()?.find((v) => v.id === this.versionId()) ?? null);
  readonly name = signal('');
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
  readonly groupNames = computed(() => this.selectedGroups().map((g) => g.name).join(', '));
  readonly selectedDevices = computed(() => this.selectedGroups().reduce((sum, g) => sum + g.deviceCount, 0));
  readonly planReady = computed(() => this.canaryPercent() >= 1 && this.canaryPercent() <= 100 && this.healthWindowSeconds() >= 10 && this.maxErrorPercent() >= 0 && this.maxErrorPercent() <= 100 && this.maxP95LatencyMs() >= 1 && this.minInferenceSamples() >= 0);
  readonly stepReady = computed(() => [this.name().trim() !== '' && this.versionId() !== '', this.groupIds().length > 0, this.planReady()][this.step()] ?? true);
  readonly ready = computed(() => this.name().trim() !== '' && this.versionId() !== '' && this.groupIds().length > 0 && this.planReady());
  readonly rejected = computed(() => (this.report()?.devices ?? []).filter((d) => !d.isCompatible).slice(0, 20));

  constructor() {
    effect(() => {
      const v = this.chosen();
      if (v && !this.name()) {
        this.name.set(`${v.modelName} ${v.version}`);
      }
    });
  }

  classes(v: ModelVersionDto): string {
    return v.targetDeviceClasses.map((c) => c.name).join(', ');
  }

  breakdown(g: DeviceGroupDto): string {
    return Object.entries(g.healthBreakdown ?? {})
      .filter(([, n]) => n > 0)
      .map(([k, n]) => `${n} ${words(k).toLowerCase()}`)
      .join(', ');
  }

  toggle(id: string): void {
    this.groupIds.update((g) => (g.includes(id) ? g.filter((x) => x !== id) : [...g, id]));
  }

  apply(p: Preset): void {
    this.preset.set(p.name);
    this.canaryPercent.set(p.canaryPercent);
    this.healthWindowSeconds.set(p.healthWindowSeconds);
    this.maxErrorPercent.set(p.maxErrorPercent);
    this.maxP95LatencyMs.set(p.maxP95LatencyMs);
    this.minInferenceSamples.set(p.minInferenceSamples);
  }

  /** Back to the first step for a new attempt; the draft that failed the check stays in the list. */
  reset(): void {
    this.draft.set(null);
    this.report.set(null);
    this.error.set('');
    this.step.set(0);
  }

  /** Saves the campaign as a draft and asks the platform to check every device. */
  check(): void {
    this.busy.set(true);
    this.error.set('');
    const body = {
      name: this.name().trim(), modelVersionId: this.versionId(), deviceGroupIds: this.groupIds(), canaryPercent: this.canaryPercent(), healthWindowSeconds: this.healthWindowSeconds(), maxErrorRate: this.maxErrorPercent() / 100,
      maxP95LatencyMs: this.maxP95LatencyMs(), minInferenceSamples: this.minInferenceSamples(), autoRollback: this.autoRollback(), scheduledAt: this.scheduledAt() ? new Date(this.scheduledAt()).toISOString() : null,
    };
    this.api.post<CampaignDto>('deployments', body).pipe(
      switchMap((c) => this.api.post<ValidationReportDto>(`deployments/${c.id}/validate`).pipe(
        map((report) => ({ c, report })),
        catchError((e) => { this.error.set(errorMessage(e)); return of({ c, report: null }); }),
      )),
    ).subscribe({
      next: ({ c, report }) => {
        this.draft.set(c);
        this.report.set(report);
        this.busy.set(false);
      },
      error: (e: unknown) => {
        this.error.set(errorMessage(e));
        this.busy.set(false);
      },
    });
  }

  async start(): Promise<void> {
    const r = this.report()!;
    if ((await this.feedback.confirm({ title: 'Start rollout', text: `${r.canaryCount} canary device(s) receive the version now, then the other ${r.deviceCount - r.canaryCount} if the canary stays healthy.`, confirm: 'Start rollout' })) === null) {
      return;
    }
    this.api.post(`deployments/${this.draft()!.id}/start`).subscribe({ next: this.open, error: (e) => this.feedback.failed(e) });
  }
}
