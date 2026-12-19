import { ChangeDetectionStrategy, Component, DestroyRef, computed, inject, linkedSignal, signal } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { FormsModule } from '@angular/forms';
import { Router, RouterLink } from '@angular/router';
import { EMPTY, catchError, exhaustMap, filter, of, switchMap, take, throwError, timer } from 'rxjs';
import { ApiClient, errorMessage } from '../../core/api-client';
import { CampaignDto, DeviceClassDto, DeviceSummaryDto, EnrollmentTokenCreatedDto } from '../../core/api.models';
import { AuthService } from '../../core/auth.service';
import { shortClass } from '../../core/device-classes.service';
import { save } from '../../core/download';
import { AsPipe } from '../../core/format';
import { Loader } from '../../core/loader';
import { TranslatePipe } from '../../core/preferences.service';
import { Icon } from '../../shared/icons';
import { PageHeader, State } from '../../shared/ui';
import { Stepper } from '../../shared/widgets';
import { Decisions } from '../deployments/decisions';
import { releasedVersions } from '../deployments/released-versions';
import { AgentDownloads, Onboarding, SensorSource, System, isDeviceAddress, packageFor, packageLink, platformAddress, sensorSourceFor, startFile, suggestedCode } from './onboarding';

const STEPS = ['Describe the Device', 'Start the Agent', 'Deploy the First Model'];
const POLL_MS = 5000;

/** Adds one device and its first model. The device registers itself: this page creates the start file, waits for the registration and then prepares the deployment. */
@Component({
  selector: 'app-add-device',
  imports: [PageHeader, State, Icon, Stepper, FormsModule, RouterLink, AsPipe, TranslatePipe],
  template: `
    <app-page-header heading="Add Device" text="Connect one edge device and choose its first model. The device registers itself with a start file.">
      <a class="btn" routerLink="/devices/enrolment"><app-icon name="key" [size]="15" />{{ 'Access Keys' | tr }}</a>
    </app-page-header>
    @if (classes.data(); as all) {
      <div class="split">
        <div class="card">
          <app-stepper [steps]="steps" [current]="step()" [locked]="true" />
          @if (error()) {<div class="form-error" role="alert"><app-icon name="alert-circle" />{{ error() | tr }}</div>}
          @switch (step()) {
            @case (0) {
              <form (ngSubmit)="create()">
                <section class="part">
                  <h2>{{ 'Which device do you want to connect?' | tr }}</h2>
                  <div class="form-grid pair">
                    <label class="field"><span>{{ 'IP address or host name' | tr }}</span><input name="address" required maxlength="60" placeholder="172.20.1.40" autocomplete="off" [(ngModel)]="address" /></label>
                    <label class="field"><span>{{ 'Device name' | tr }}</span><input name="name" required maxlength="128" [(ngModel)]="name" /></label>
                    <label class="field"><span>{{ 'Operating system' | tr }}</span><select name="system" [(ngModel)]="system"><option value="windows">Windows</option><option value="linux">Linux</option></select></label>
                    <label class="field"><span>{{ 'Device type' | tr }}</span><select name="class" [(ngModel)]="classId">@for (c of all; track c.id) {<option [value]="c.id">{{ c.name }}</option>}</select></label>
                  </div>
                </section>
                @if (canDeploy()) {
                  <section class="part">
                    <h2>{{ 'Which model should it run?' | tr }}</h2>
                    <div class="form-grid">
                      <label class="field"><span>{{ 'First model' | tr }}</span>
                        <select name="version" [(ngModel)]="versionId"><option value="">{{ 'No model yet' | tr }}</option>@for (v of versions(); track v.id) {<option [value]="v.id">{{ v.modelName }} {{ v.version }}</option>}</select>
                        @if (released.error()) {<small>{{ released.error() }}</small>}
                      </label>
                      <label class="field"><span>{{ 'Sensor data' | tr }}</span><select name="source" [(ngModel)]="source"><option value="system">{{ 'Real readings of this machine' | tr }}</option><option value="simulated">{{ 'Simulated' | tr }}</option></select><small>{{ 'Chosen to match the model' | tr }}</small></label>
                    </div>
                    @if (mismatch()) {<p class="tipbox warning"><app-icon name="warning" [size]="17" /><span>{{ 'This model was not trained on this kind of sensor data. Its results will have no meaning.' | tr }}</span></p>}
                    @else if (version() && source() === 'system') {<p class="tipbox warning"><app-icon name="warning" [size]="17" /><span>{{ 'Choose this model only if it was trained on this machine. Every machine has its own normal values: a model from another machine reports nearly everything as an anomaly and is rolled back. For a new machine, choose "No model yet". The agent records its values, and you deploy a model trained on them later.' | tr }}</span></p>}
                  </section>
                }
                <section class="part">
                  <h2>{{ 'How does it reach the platform?' | tr }}</h2>
                  <label class="field platform"><span>{{ 'Platform address' | tr }}</span><input name="platform" required placeholder="https://172.20.10.42:7443" [(ngModel)]="platformUrl" /><small>{{ 'As seen from the device, so not localhost.' | tr }}</small></label>
                  <details>
                    <summary>{{ 'Advanced: device code and anomaly threshold' | tr }}</summary>
                    <div class="form-grid advanced">
                      <label class="field"><span>{{ 'Device code' | tr }}</span><input name="code" class="mono" required maxlength="64" [(ngModel)]="code" /><small>{{ 'Permanent. Letters, digits, dot, dash and underscore.' | tr }}</small></label>
                      @if (canDeploy()) {<label class="field"><span>{{ 'Anomaly threshold' | tr }}</span><input type="number" name="threshold" step="any" min="0.0001" [(ngModel)]="threshold" /><small>{{ 'Use the value from the training report.' | tr }}</small></label>}
                    </div>
                  </details>
                </section>
                <div class="step-foot"><a class="btn" routerLink="/devices">{{ 'Cancel' | tr }}</a><div class="actions"><span class="support">{{ missing() | tr }}</span><button class="btn primary" [disabled]="busy() || !ready()">@if (busy()) {<app-icon name="loader" [spin]="true" [size]="16" />}{{ (busy() ? 'Creating…' : 'Create Start File') | tr }}</button></div></div>
              </form>
            }
            @case (1) {
              <h2>{{ 'Do this on the device' | tr }} <span class="muted mono">{{ address() }}</span></h2>
              <ol class="todo">
                <li><span class="n">1</span><div><strong>{{ 'Copy the agent package to the device' | tr }}</strong>
                  <p>{{ 'Extract it there, for example to' | tr }} <span class="mono">{{ folder() }}</span>. @if (!packageUrl()) {{{ 'Your platform administrator has the package.' | tr }}}</p>
                  @if (packageUrl(); as url) {<a class="btn small" [href]="url" download><app-icon name="download" [size]="14" />{{ 'Download Agent Package' | tr }}</a><small>{{ 'Or open this address on the device:' | tr }} <span class="mono">{{ url }}</span></small>}</div></li>
                <li><span class="n">2</span><div><strong>{{ 'Add the start file' | tr }}</strong>
                  <p>{{ 'Put it into the same folder, next to the folder "bin".' | tr }}</p>
                  <button type="button" class="btn small" (click)="download()"><app-icon name="download" [size]="14" />{{ 'Download Start File' | tr }}</button><small>{{ 'It contains a key for one registration. Do not share it. Valid until' | tr }} {{ created()!.expiresAt | as: 'date' }}.</small></div></li>
                <li><span class="n">3</span><div><strong>{{ 'Start the agent' | tr }}</strong>@if (system() === 'windows') {<p>{{ 'Run the start file once on the device:' | tr }} <span class="mono">{{ file()!.name }}</span>. {{ 'From then on the agent runs in the background, starts by itself whenever the device is switched on and somebody signs in, and stops when the device shuts down. Its window may be closed.' | tr }} {{ 'Run it as administrator for a server: the agent then becomes a Windows service that runs from the start of Windows, also when nobody signs in.' | tr }}</p>} @else {<p>{{ 'Run the start file once on the device, best with sudo:' | tr }} <span class="mono">sudo sh {{ folder() }}/{{ file()!.name }}</span>. {{ 'With sudo the agent becomes a systemd service: it starts with the machine and is started again after a crash. Without sudo it runs in the background and starts with the machine through the crontab of the user.' | tr }}</p>}</div></li>
              </ol>
              <div class="waiting" role="status"><app-icon name="loader" [spin]="true" [size]="20" /><div><strong>{{ 'Waiting for the device to register' | tr }}</strong><small>{{ 'This page continues by itself. Keep it open.' | tr }}</small></div></div>
              <details><summary>{{ 'Nothing happens?' | tr }}</summary><p class="muted">{{ (system() === 'windows' ? 'The log of the agent in its folder data/logs shows the reason; start-agent.cmd /status shows its last lines. If it cannot connect, the firewall of the platform must allow connections to' : 'The log of the agent in its folder data/logs shows the reason; sh start-agent.sh status says whether it runs. If it cannot connect, the firewall of the platform must allow connections to') | tr }} <span class="mono">{{ platformUrl() }}</span>.</p></details>
            }
            @case (2) {
              <div class="finish">
                <span class="seal"><app-icon name="check" [size]="32" /></span>
                <h2>{{ 'Your Device Is Connected' | tr }}</h2>
                <p class="muted"><strong>{{ device()!.name }}</strong> {{ 'has registered and received its own certificate.' | tr }}</p>
                @if (campaign(); as c) {
                  <p>{{ (c.approvalRequired ? 'The first deployment is prepared. A second person must approve it before it starts.' : 'The first deployment is prepared. Nothing is sent before you start it.') | tr }}</p>
                  <div class="actions">
                    @if (c.approvalRequired) {<button type="button" class="btn primary large" (click)="decisions.ask(c.id, open)"><app-icon name="check-square" [size]="17" />{{ 'Ask for Approval' | tr }}</button>}
                    <a class="btn large" [class.primary]="!c.approvalRequired" [routerLink]="['/deployments', c.id]">{{ 'View Deployment' | tr }}</a>
                  </div>
                } @else if (busy()) {<p class="muted"><app-icon name="loader" [spin]="true" [size]="16" /> {{ 'Preparing the first deployment…' | tr }}</p>}
                @else {
                  @if (!version() && source() === 'system') {<p class="tipbox"><app-icon name="info" [size]="17" /><span>{{ 'The agent now records the values of this machine in data/samples.csv. After about 15 minutes of normal work, train a model on this file, release it, and choose "Deploy Model" on the page of the device.' | tr }}</span></p>}
                  <div class="actions">
                    @if (error()) {<button type="button" class="btn primary large" (click)="prepare()"><app-icon name="refresh" [size]="16" />{{ 'Try Again' | tr }}</button>}
                    <a class="btn large" [class.primary]="!error()" [routerLink]="['/devices', device()!.id]">{{ 'View Device' | tr }}</a>
                  </div>
                }
              </div>
            }
          }
        </div>
        <aside class="card summary-card">
          <h2>{{ 'Your Device' | tr }}</h2>
          <dl class="facts">
            <dt>{{ 'Name' | tr }}</dt><dd>{{ name() || '–' }}</dd>
            <dt>{{ 'Device code' | tr }}</dt><dd class="mono">{{ code() || '–' }}</dd>
            <dt>{{ 'Device type' | tr }}</dt><dd>{{ typeName() }}</dd>
            <dt>{{ 'First model' | tr }}</dt><dd>@if (version(); as v) {{{ v.modelName }} <span class="ver">{{ v.version }}</span>} @else {{{ 'No model yet' | tr }}}</dd>
            <dt>{{ 'Sensor data' | tr }}</dt><dd>{{ (source() === 'system' ? 'Real readings' : 'Simulated') | tr }}</dd>
          </dl>
          <p class="support foot"><app-icon name="shield" [size]="15" />{{ 'The start file works once and only for this device. The device then uses its own certificate.' | tr }}</p>
        </aside>
      </div>
    } @else {<div class="card"><app-state [loader]="classes" /></div>}
  
`,
  styles: `
    h2 { font-size: 17px; margin-bottom: 14px; }
    .part { padding-bottom: 8px; margin-bottom: 18px; border-bottom: 1px solid var(--line); }
    .part:last-of-type { border: 0; margin: 0; }
    .pair { grid-template-columns: repeat(auto-fit, minmax(min(100%, 250px), 1fr)); }
    .platform { max-width: 460px; }
    .advanced { padding-top: 10px; }
    .todo { list-style: none; margin: 0 0 20px; padding: 0; display: grid; gap: 20px; }
    .todo li { display: flex; gap: 14px; }
    .todo p { margin: 2px 0 8px; color: var(--muted); }
    .todo small { display: block; margin-top: 6px; color: var(--muted); overflow-wrap: anywhere; }
    .n { display: inline-grid; place-items: center; width: 26px; height: 26px; border-radius: 50%; background: var(--accent-soft); color: var(--accent); font-size: 13px; font-weight: 600; flex: none; }
    .waiting { display: flex; gap: 14px; align-items: center; padding: 16px 18px; margin-bottom: 16px; background: var(--accent-soft); border-radius: 12px; color: var(--accent); }
    .waiting strong { display: block; color: var(--text); }
    .waiting small { color: var(--muted); }
    .tipbox { display: flex; gap: 10px; align-items: flex-start; margin: 0 0 14px; padding: 12px 14px; border-radius: 10px; background: var(--sunken); font-size: 13.5px; text-align: left; max-width: 80ch; }
    .tipbox app-icon { margin-top: 2px; color: var(--accent); }
    .tipbox.warning { background: var(--warning-soft); }
    .tipbox.warning app-icon { color: var(--warning); }
    .finish { display: grid; justify-items: center; text-align: center; padding: 18px 0 8px; }
    .finish h2 { font-size: 22px; margin: 0; }
    .finish p { max-width: 64ch; margin: 8px 0 14px; }
    .seal { display: grid; place-items: center; width: 68px; height: 68px; border-radius: 50%; color: #fff; background: var(--fill-good); margin-bottom: 16px; box-shadow: 0 0 0 9px color-mix(in srgb, var(--fill-good) 14%, transparent); }
    .foot { display: flex; gap: 8px; margin: 18px 0 0; padding-top: 14px; border-top: 1px solid var(--line); }
    .foot app-icon { margin-top: 2px; }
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
  readonly packageUrl = computed(() => packageLink(packageFor(this.downloads(), this.system(), this.classes.data()?.find((c) => c.id === this.classId())?.architecture), this.platformUrl(), location.port));
  readonly device = signal<DeviceSummaryDto | null>(null);
  readonly campaign = signal<CampaignDto | null>(null);
  readonly typeName = computed(() => shortClass(this.classes.data()?.find((c) => c.id === this.classId())?.name ?? '–'));
  /** What is still needed before the start file can be created. */
  readonly missing = computed(() => (this.ready() || this.busy() ? '' : !this.address().trim() ? 'Enter the address of the device' : !isDeviceAddress(this.platformUrl().trim()) ? 'Enter the platform address as the device sees it' : 'Check the marked fields'));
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
