import { ChangeDetectionStrategy, Component, DestroyRef, computed, inject, linkedSignal, signal } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { FormsModule } from '@angular/forms';
import { Router, RouterLink } from '@angular/router';
import { EMPTY, catchError, exhaustMap, filter, of, switchMap, take, throwError, timer } from 'rxjs';
import { ApiClient, errorMessage } from '../../core/api-client';
import { CampaignDto, DeviceClassDto, DeviceSummaryDto, EnrollmentTokenCreatedDto } from '../../core/api.models';
import { AuthService } from '../../core/auth.service';
import { save } from '../../core/download';
import { AsPipe } from '../../core/format';
import { Loader } from '../../core/loader';
import { TranslatePipe } from '../../core/preferences.service';
import { Badge, PageHeader, State } from '../../shared/ui';
import { Stepper } from '../../shared/widgets';
import { Decisions } from '../deployments/decisions';
import { releasedVersions } from '../deployments/released-versions';
import { AgentDownloads, Onboarding, SensorSource, System, isDeviceAddress, platformAddress, sensorSourceFor, startFile, suggestedCode } from './onboarding';

const STEPS = ['Device and model', 'Start on the device', 'Model rollout'];
const POLL_MS = 5000;

/** Adds one device and its first model. The device registers itself: this page creates the start file, waits for the registration and then prepares the rollout. */
@Component({
  selector: 'app-add-device',
  imports: [PageHeader, State, Badge, Stepper, FormsModule, RouterLink, AsPipe, TranslatePipe],
  template: `
    <app-page-header heading="Add device" text="Enter the device and its model, then run the start file on the device. It registers by itself." />
    @if (classes.data(); as all) {
      <div class="card">
        <app-stepper [steps]="steps" [current]="step()" [locked]="true" />
        @if (error()) {<div class="form-error" role="alert">{{ error() }}</div>}
        @switch (step()) {
          @case (0) {
            <form (ngSubmit)="create()">
              <div class="form-grid">
                <label class="field"><span>IP address or host name</span><input name="address" required maxlength="60" placeholder="172.20.1.40" autocomplete="off" [(ngModel)]="address" /></label>
                <label class="field"><span>Device name</span><input name="name" required maxlength="128" [(ngModel)]="name" /></label>
                <label class="field"><span>Device code</span><input name="code" required maxlength="64" [(ngModel)]="code" /><small>Permanent. Letters, digits, dot, dash and underscore.</small></label>
                <label class="field"><span>Operating system</span><select name="system" [(ngModel)]="system"><option value="windows">Windows</option><option value="linux">Linux</option></select></label>
                <label class="field"><span>Device class</span><select name="class" [(ngModel)]="classId">@for (c of all; track c.id) {<option [value]="c.id">{{ c.name }}</option>}</select></label>
              </div>
              @if (canDeploy()) {
                <h3>Model</h3>
                <div class="form-grid">
                  <label class="field"><span>Model for this device</span>
                    <select name="version" [(ngModel)]="versionId"><option value="">No model yet</option>@for (v of versions(); track v.id) {<option [value]="v.id">{{ v.modelName }} {{ v.version }}</option>}</select>
                    @if (released.error()) {<small>{{ released.error() }}</small>}
                  </label>
                  <label class="field"><span>Sensor data</span><select name="source" [(ngModel)]="source"><option value="system">Real metrics of this machine</option><option value="simulated">Simulated</option></select><small>Chosen to match the model</small></label>
                  <label class="field"><span>Anomaly threshold</span><input type="number" name="threshold" step="any" min="0.0001" [(ngModel)]="threshold" /><small>Use the value suggested by the training report</small></label>
                </div>
                @if (mismatch()) {<p class="hint">This model was not trained on this kind of sensor data. Its scores will have no meaning.</p>}
                @else if (version() && source() === 'system') {<p class="hint">Choose this model only if it was trained on this machine. Every machine has its own normal values; a model from another one reports nearly everything as an anomaly and is rolled back. For a new machine choose "No model yet": the agent records its values, and a model trained on them follows with Deploy model on the page of the device.</p>}
              }
              <h3>Connection</h3>
              <label class="field"><span>Platform address for the device</span><input name="platform" required placeholder="https://172.20.10.42:7443" [(ngModel)]="platformUrl" /><small>As seen from the device, so not localhost.</small></label>
              <div class="actions"><button class="btn primary" [disabled]="busy() || !ready()">{{ busy() ? 'Creating…' : 'Create start file' }}</button><a class="btn" routerLink="/devices">{{ 'Cancel' | tr }}</a></div>
            </form>
          }
          @case (1) {
            <h3>On {{ address() }}</h3>
            <ol>
              <li>
                @if (packageUrl(); as url) {Download the <a [href]="url" download>agent package</a> and extract it, for example to {{ folder() }}. On the device itself, open <span class="mono">{{ url }}</span>.}
                @else {Copy the agent package to the device, for example to {{ folder() }}. Your platform administrator has it.}
              </li>
              <li><button type="button" class="btn small" (click)="download()">Download {{ file()!.name }}</button> and put it into that folder, next to the folder <span class="mono">bin</span>. It contains a token for one registration, valid until {{ created()!.expiresAt | as: 'date' }}. Do not share it.</li>
              <li>Run {{ file()!.name }} on the device and leave the window open.</li>
            </ol>
            <p class="hint" role="status">Waiting for {{ code() }} to register. This page continues by itself; keep it open.</p>
            <p class="muted">Nothing happens? The window on the device shows the reason. If it cannot connect, the firewall of the platform must allow incoming connections to {{ platformUrl() }}.</p>
          }
          @case (2) {
            <p><app-badge value="Online" /> <a [routerLink]="['/devices', device()!.id]">{{ device()!.name }}</a> has registered.</p>
            @if (campaign(); as c) {
              <p>The rollout of {{ c.modelName }} {{ c.version }} to this device is prepared. {{ c.approvalRequired ? 'A second person must approve it before the start.' : '' }}</p>
              <div class="actions">
                @if (c.approvalRequired) {<button type="button" class="btn primary" (click)="decisions.ask(c.id, open)">{{ 'Ask for approval' | tr }}</button>}
                <a class="btn" [class.primary]="!c.approvalRequired" [routerLink]="['/deployments', c.id]">Open rollout</a>
              </div>
            } @else if (busy()) {<p class="muted">Preparing the model…</p>}
            @else {
              @if (!version() && source() === 'system') {<p class="hint">The agent now records the values of this machine in <span class="mono">data/samples.csv</span>. After about 15 minutes of normal work, train a model on that file, release it and choose Deploy model on the page of the device.</p>}
              <div class="actions">
                @if (error()) {<button type="button" class="btn primary" (click)="prepare()">{{ 'Try again' | tr }}</button>}
                <a class="btn" [routerLink]="['/devices', device()!.id]">Open device</a>
              </div>
            }
          }
        }
      </div>
    } @else {<div class="card"><app-state [loader]="classes" /></div>}
  `,
  styles: `
    h3 { margin: 6px 0 12px; font-size: 15px; }
    ol { margin: 0 0 16px; padding-left: 20px; display: grid; gap: 12px; }
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class AddDevice {
  readonly decisions = inject(Decisions);
  private readonly auth = inject(AuthService);
  private readonly api = inject(ApiClient);
  private readonly router = inject(Router);
  private readonly onboarding = inject(Onboarding);
  private readonly destroyRef = inject(DestroyRef);
  readonly steps = STEPS;
  readonly step = signal(0);
  readonly busy = signal(false);
  readonly error = signal('');
  readonly canDeploy = computed(() => this.auth.can('deployments.manage') && this.auth.can('models.read'));

  readonly classes = new Loader(() => this.api.get<DeviceClassDto[]>('device-classes')).load();
  readonly released = new Loader(() => (this.canDeploy() ? releasedVersions(this.api) : of([]))).load();
  private readonly downloads = signal<AgentDownloads>({});

  readonly address = signal('');
  readonly name = linkedSignal(() => (this.address().trim() ? `Device ${this.address().trim()}` : ''));
  readonly code = linkedSignal(() => suggestedCode(this.address()));
  readonly system = signal<System>('windows');
  readonly classId = linkedSignal(() => (this.classes.data()?.find((c) => c.architecture === 'x64') ?? this.classes.data()?.[0])?.id ?? '');
  readonly versions = computed(() => (this.released.data() ?? []).filter((v) => v.targetDeviceClasses.some((c) => c.id === this.classId())));
  readonly versionId = signal('');
  readonly version = computed(() => this.versions().find((v) => v.id === this.versionId()) ?? null);
  readonly source = linkedSignal<SensorSource>(() => sensorSourceFor(this.version()));
  readonly threshold = signal(1);
  readonly platformUrl = linkedSignal(() => this.downloads().platformUrl ?? platformAddress(location));
  readonly mismatch = computed(() => !!this.version() && this.source() !== sensorSourceFor(this.version()));
  readonly ready = computed(() =>
    /^[A-Za-z0-9][A-Za-z0-9.-]*$/.test(this.address().trim()) && this.name().trim() !== '' && /^[A-Za-z0-9][A-Za-z0-9._-]*$/.test(this.code().trim()) && this.classId() !== '' && this.threshold() > 0 && isDeviceAddress(this.platformUrl().trim()));

  readonly created = signal<EnrollmentTokenCreatedDto | null>(null);
  readonly file = computed(() => {
    const c = this.created();
    return c && startFile({ system: this.system(), platformUrl: this.platformUrl().trim(), code: this.code().trim(), name: this.name().trim(), classCode: c.details.deviceClassCode, token: c.token, sensorSource: this.source() });
  });
  readonly folder = computed(() => (this.system() === 'windows' ? 'C:\\edgeai-agent' : '/opt/edgeai-agent'));
  /** The console answers at the same host as the platform, on its own port. */
  readonly packageUrl = computed(() => {
    const name = this.downloads()[this.system()];
    return name ? new URL(`/downloads/${encodeURIComponent(name)}`, `https://${new URL(this.platformUrl().trim()).hostname}${location.port ? `:${location.port}` : ''}`).href : null;
  });
  readonly device = signal<DeviceSummaryDto | null>(null);
  readonly campaign = signal<CampaignDto | null>(null);
  readonly open = () => void this.router.navigate(['/deployments', this.campaign()!.id]);

  constructor() {
    void this.onboarding.downloads().then((d) => this.downloads.set(d));
  }

  create(): void {
    if (!this.ready()) {
      return;
    }
    this.busy.set(true);
    this.error.set('');
    const code = this.code().trim();
    this.onboarding.find(code).pipe(
      switchMap((existing) => (existing
        ? throwError(() => new Error(`The device code ${code} is already in use by ${existing.name}. Choose another code.`))
        : this.api.post<EnrollmentTokenCreatedDto>('devices/enrollment-tokens', { deviceClassId: this.classId(), deviceGroupId: null, description: `${this.name().trim()} (${this.address().trim()})`.slice(0, 256), ttlHours: 24 }))),
    ).subscribe({
      next: (token) => {
        this.created.set(token);
        this.busy.set(false);
        this.step.set(1);
        this.wait(code);
      },
      error: (e: unknown) => this.fail(e),
    });
  }

  download(): void {
    const file = this.file()!;
    save(new Blob([file.text], { type: 'application/octet-stream' }), file.name);
  }

  /** Sets the sensor data and the threshold, then prepares the rollout of the chosen model. */
  prepare(): void {
    const device = this.device()!;
    const version = this.version();
    this.busy.set(true);
    this.error.set('');
    this.onboarding.configure(device.id, this.source(), this.threshold()).pipe(switchMap(() => (version ? this.onboarding.prepareRollout(device, version) : of(null)))).subscribe({
      next: (campaign) => {
        this.campaign.set(campaign);
        this.busy.set(false);
      },
      error: (e: unknown) => this.fail(e),
    });
  }

  private wait(code: string): void {
    timer(POLL_MS, POLL_MS).pipe(
      // A lost connection must not end the waiting.
      exhaustMap(() => this.onboarding.find(code).pipe(catchError(() => EMPTY))),
      filter((d): d is DeviceSummaryDto => d !== null),
      take(1),
      takeUntilDestroyed(this.destroyRef),
    ).subscribe((d) => {
      this.device.set(d);
      this.step.set(2);
      this.prepare();
    });
  }

  private fail(e: unknown): void {
    this.error.set(errorMessage(e));
    this.busy.set(false);
  }
}
