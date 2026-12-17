import { ChangeDetectionStrategy, Component, computed, effect, inject, input, signal, untracked } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { Router, RouterLink } from '@angular/router';
import { Observable } from 'rxjs';
import { ApiClient } from '../../core/api-client';
import { AgentConfiguration, DeviceDeploymentDto, DeviceDetailDto, DeviceTelemetryDto, SimulationSwitches } from '../../core/api.models';
import { AuthService } from '../../core/auth.service';
import { Features } from '../../core/features.service';
import { AsPipe, words } from '../../core/format';
import { Loader } from '../../core/loader';
import { TranslatePipe } from '../../core/preferences.service';
import { LineChart } from '../../shared/charts';
import { Dialog, Feedback } from '../../shared/dialogs';
import { Documents } from '../../shared/documents';
import { RANGES, asCount, asMs, asPercent, finished, latency, problems, since, times, volume } from '../../shared/telemetry';
import { Badge, Meter, Option, PageHeader, State, Tabs } from '../../shared/ui';
import { Crumbs } from '../../layout/crumbs.service';
import { DeployModel } from './deploy-model';

const HARDWARE: Record<string, string> = { cpuCount: 'Processor cores', cpuArch: 'Architecture', architecture: 'Architecture', cpuModel: 'Processor', memoryMb: 'Memory (MB)', memoryTotalMb: 'Memory (MB)', diskMb: 'Disk (MB)', diskTotalMb: 'Disk (MB)', osDescription: 'System' };

const NO_SIMULATION: SimulationSwitches = { disconnected: false, cpuSpike: false, inferenceErrorRate: 0, featureDrift: 0, anomalyRate: 0, disconnectSeconds: 120 };

@Component({
  selector: 'app-device-detail',
  imports: [PageHeader, State, Badge, Meter, Tabs, LineChart, Dialog, Documents, DeployModel, FormsModule, RouterLink, AsPipe, TranslatePipe],
  template: `
    @if (device.data(); as d) {
      <app-page-header [heading]="d.name" [text]="d.deviceCode + ', ' + d.deviceClassName">
        <app-badge [value]="d.status" /><app-badge [value]="d.health" />
        @if (auth.can('devices.manage')) {
          @if (auth.can('deployments.manage')) {<button type="button" class="btn primary" (click)="deploying.set(true)">Deploy model</button>}
          <button type="button" class="btn" (click)="rename(d)">Edit</button>
          <button type="button" class="btn" (click)="configure(d)">Configure</button>
          <button type="button" class="btn" (click)="maintenance(d)">{{ d.status === 'Maintenance' ? 'End maintenance' : 'Start maintenance' }}</button>
          <button type="button" class="btn danger" (click)="decommission(d)">Remove</button>
        }
      </app-page-header>
      <app-tabs look="line" [options]="tabs()" [(selected)]="tab" />
      <div class="stack">
        @if (tab() === 'overview') {
        <div class="grid thirds">
          <section class="card">
            <h2>Device</h2>
            <dl class="facts">
              <dt>Last seen</dt><dd>{{ d.lastSeenAt | as: 'ago' }}</dd>
              <dt>Model</dt><dd>{{ d.currentModelName ? d.currentModelName + ' ' + d.currentModelVersion : 'None' }}</dd>
              <dt>Groups</dt><dd>@for (g of d.groups; track g.id) {{{ g.name }}{{ $last ? '' : ', ' }}} @empty {None}</dd>
              <dt>Location</dt><dd>{{ d.location || '–' }}</dd>
              <dt>Agent</dt><dd>{{ d.agentVersion || '–' }}</dd>
              <dt>System</dt><dd>{{ d.osVersion || '–' }}</dd>
              <dt>Address</dt><dd>{{ d.ipAddress || '–' }}</dd>
              <dt>Hardware</dt><dd>@for (h of hardware(d); track h[0]) {<div>{{ h[0] }}: {{ h[1] }}</div>}</dd>
              <dt>Registered</dt><dd>{{ d.registeredAt | as: 'date' }}</dd>
            </dl>
          </section>
          <section class="card">
            <h2>Resources</h2>
            @if (d.lastTelemetry; as t) {
              <app-meter label="Processor" [value]="t.cpuPercent" />
              <app-meter label="Memory" [value]="(t.memoryUsedMb / t.memoryTotalMb) * 100" [text]="t.memoryUsedMb + ' of ' + t.memoryTotalMb + ' MB'" />
              <app-meter label="Disk" [value]="(t.diskUsedMb / t.diskTotalMb) * 100" [text]="((t.diskUsedMb / t.diskTotalMb) * 100).toFixed(0) + '%'" />
              <dl class="facts">
                <dt>Temperature</dt><dd>{{ t.temperatureC == null ? 'Not measured' : t.temperatureC.toFixed(1) + ' °C' }}</dd>
                <dt>Running for</dt><dd>{{ t.uptimeSeconds | as: 'duration' }}</dd>
                <dt>Waiting on device</dt><dd>{{ t.bufferedItems }} item(s)</dd>
                <dt>Measured</dt><dd>{{ t.collectedAt | as: 'ago' }}</dd>
              </dl>
            } @else {
              <p class="muted">The device has not sent measurements yet.</p>
            }
          </section>
          <section class="card">
            <h2>Certificate</h2>
            @if (d.certificate; as c) {
              <dl class="facts">
                <dt>Status</dt><dd><app-badge [value]="c.status" /></dd>
                <dt>Valid until</dt><dd>{{ c.notAfter | as: 'date' }}</dd>
                <dt>Serial number</dt><dd class="mono">{{ c.serialNumber }}</dd>
                <dt>Fingerprint</dt><dd class="mono">{{ c.thumbprintSha256 }}</dd>
              </dl>
              @if (c.status === 'Active' && auth.can('devices.manage')) {
                <p></p><button type="button" class="btn danger" (click)="revoke(d)">Revoke certificate</button>
              }
            } @else {<p class="muted">No certificate. The device must register again.</p>}
          </section>
        </div>
        @if (d.activeDeployment; as a) {
          <section class="card">
            <div class="card-head"><h2>Active deployment</h2><app-badge [value]="a.campaignStatus" /></div>
            <p><a [routerLink]="['/deployments', a.campaignId]">{{ a.campaignName }}</a>: {{ 'this device' | tr }} <app-badge [value]="a.targetStatus" />, {{ a.updatedAt | as: 'ago' }}</p>
          </section>
        }
        }
        @if (tab() === 'telemetry' && auth.can('telemetry.read')) {
          <div class="page-header"><h2>Telemetry</h2><app-tabs [options]="ranges" [(selected)]="range" (changed)="telemetry.load()" /></div>
          @if (telemetry.data(); as t) {
            <div class="grid">
              <section class="card"><app-line-chart heading="Inference latency" [times]="inferenceTimes()" [series]="latency()" [format]="ms" /></section>
              <section class="card"><app-line-chart heading="Inference requests per interval" [times]="inferenceTimes()" [series]="volume()" [format]="count" /></section>
              <section class="card"><app-line-chart heading="Errors and anomalies, share of requests" [times]="inferenceTimes()" [series]="problems()" [format]="percent" /></section>
              <section class="card"><app-line-chart heading="Processor, memory and disk" [times]="resourceTimes()" [series]="resources()" [format]="percent" /></section>
            </div>
            <p class="muted">{{ t.summary.inferences | as: 'count' }} requests; {{ t.summary.transferSavings.reductionPercent.toFixed(1) }}% less data sent than raw sensor data.</p>
          } @else {<div class="card"><app-state [loader]="telemetry" /></div>}
        }
        @if (tab() === 'deployments') {
        <section class="card">
          <h2>Deployment history</h2>
          @if (deployments.data(); as list) {
            @if (list.length) {
              <div class="table-wrap"><table>
                <thead><tr><th>Campaign</th><th>Version</th><th>Wave</th><th>Result</th><th>Changed</th></tr></thead>
                <tbody>@for (x of list; track x.campaignId) {<tr><td><a [routerLink]="['/deployments', x.campaignId]">{{ x.campaignName }}</a><small>{{ x.lastError }}</small></td><td>{{ x.modelName }} {{ x.version }}</td><td>{{ x.wave }}</td><td><app-badge [value]="x.status" /></td><td>{{ x.updatedAt | as: 'ago' }}</td></tr>}</tbody>
              </table></div>
            } @else {<p class="muted">Nothing was deployed to this device yet.</p>}
          } @else {<app-state [loader]="deployments" [lines]="3" />}
        </section>
        }
        @if (tab() === 'files' && features.on('documents')) {<app-documents entityType="Device" [entityId]="d.id" [manage]="auth.can('devices.manage')" />}
      </div>
    } @else {<div class="card"><app-state [loader]="device" [lines]="8" /></div>}

    @if (deploying() && device.data(); as d) {<app-deploy-model [device]="d" (closed)="deploying.set(false)" />}
    @if (editing(); as e) {
      <app-dialog heading="Edit device" (closed)="editing.set(null)">
        <form (ngSubmit)="saveName()">
          <label class="field"><span>Name</span><input name="name" required maxlength="128" [(ngModel)]="e.name" /></label>
          <label class="field"><span>Location</span><input name="location" maxlength="256" [(ngModel)]="e.location" /></label>
          <footer><button type="button" class="btn" (click)="editing.set(null)">Cancel</button><button class="btn primary">Save device</button></footer>
        </form>
      </app-dialog>
    }
    @if (config(); as c) {
      <app-dialog heading="Configure device" [wide]="true" (closed)="config.set(null)">
        <form (ngSubmit)="saveConfig(c)">
          <div class="form-grid">
            <label class="field"><span>Measuring window (s)</span><input type="number" name="w" min="1" max="3600" [(ngModel)]="c.windowSeconds" /></label>
            <label class="field"><span>Upload every (s)</span><input type="number" name="u" min="1" max="3600" [(ngModel)]="c.uploadIntervalSeconds" /></label>
            <label class="field"><span>Heartbeat every (s)</span><input type="number" name="h" min="5" max="3600" [(ngModel)]="c.heartbeatIntervalSeconds" /></label>
            <label class="field"><span>Resource sample every (s)</span><input type="number" name="r" min="5" max="3600" [(ngModel)]="c.resourceSampleIntervalSeconds" /></label>
            <label class="field"><span>Offline buffer (MB)</span><input type="number" name="b" min="1" [(ngModel)]="c.bufferMaxMb" /></label>
            <label class="field"><span>Anomaly threshold</span><input type="number" name="a" step="any" min="0" [(ngModel)]="c.anomalyThreshold" /></label>
            <label class="field"><span>Sensor source</span><select name="s" [(ngModel)]="c.sensorSource"><option value="system">System (real metrics of the device)</option><option value="simulated">Simulated</option><option value="mqtt">MQTT</option></select></label>
            <label class="field"><span>Sensor rate (Hz)</span><input type="number" name="f" step="any" min="0.1" [(ngModel)]="c.sensorRateHz" /></label>
          </div>
          <h3>Test faults (simulated sensor data)</h3>
          <div class="form-grid">
            <label class="check"><input type="checkbox" name="d" [(ngModel)]="simulation.disconnected" /> Disconnect from the network</label>
            <label class="field"><span>Disconnected for (s)</span><input type="number" name="ds" min="5" max="3600" [(ngModel)]="simulation.disconnectSeconds" /></label>
            <label class="field"><span>Input drift (0 to 1)</span><input type="number" name="fd" step="0.05" min="0" max="1" [(ngModel)]="simulation.featureDrift" /></label>
            <label class="field"><span>Error rate (0 to 1)</span><input type="number" name="er" step="0.05" min="0" max="1" [(ngModel)]="simulation.inferenceErrorRate" /></label>
            <label class="field"><span>Anomaly rate (0 to 1)</span><input type="number" name="ar" step="0.05" min="0" max="1" [(ngModel)]="simulation.anomalyRate" /></label>
            <label class="check"><input type="checkbox" name="cpu" [(ngModel)]="simulation.cpuSpike" /> Load the processor</label>
          </div>
          <footer><button type="button" class="btn" (click)="config.set(null)">Cancel</button><button class="btn primary">Send to device</button></footer>
        </form>
      </app-dialog>
    }
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class DeviceDetail {
  readonly auth = inject(AuthService);
  readonly features = inject(Features);
  private readonly api = inject(ApiClient);
  private readonly router = inject(Router);
  private readonly feedback = inject(Feedback);
  private readonly crumbs = inject(Crumbs);
  readonly id = input.required<string>();
  readonly ranges = RANGES;
  readonly range = signal('1h');
  readonly tab = signal('overview');
  readonly tabs = computed<Option[]>(() => [
    { value: 'overview', label: 'Overview' },
    ...(this.auth.can('telemetry.read') ? [{ value: 'telemetry', label: 'Telemetry' }] : []),
    { value: 'deployments', label: 'Deployments' },
    ...(this.features.on('documents') ? [{ value: 'files', label: 'Files' }] : []),
  ]);
  readonly device = new Loader(() => this.api.get<DeviceDetailDto>(`devices/${this.id()}`)).every(10);
  readonly telemetry = new Loader(() => this.api.get<DeviceTelemetryDto>(`telemetry/devices/${this.id()}`, since(this.range()))).every(15);
  readonly deployments = new Loader(() => this.api.get<DeviceDeploymentDto[]>(`devices/${this.id()}/deployments`)).every(15);
  private readonly inference = computed(() => finished(this.telemetry.data()?.inference ?? []));
  readonly inferenceTimes = computed(() => times(this.inference()));
  readonly latency = computed(() => latency(this.inference()));
  readonly volume = computed(() => volume(this.inference()));
  readonly problems = computed(() => problems(this.inference()));
  readonly resourceTimes = computed(() => times(this.telemetry.data()?.resources ?? []));
  readonly resources = computed(() => {
    const points = this.telemetry.data()?.resources ?? [];
    return [
      { name: 'Processor', values: points.map((p) => p.cpuPercent) },
      { name: 'Memory', values: points.map((p) => p.memoryPercent) },
      { name: 'Disk', values: points.map((p) => p.diskPercent) },
    ];
  });
  readonly deploying = signal(false);
  readonly editing = signal<{ name: string; location: string } | null>(null);
  readonly config = signal<AgentConfiguration | null>(null);
  simulation = { ...NO_SIMULATION };
  readonly ms = asMs;
  readonly count = asCount;
  readonly percent = asPercent;

  constructor() {
    effect(() => this.crumbs.set(this.device.data()?.name));
    effect(() => {
      this.id();
      untracked(() => {
        this.device.load();
        this.deployments.load();
        if (this.auth.can('telemetry.read')) {
          this.telemetry.load();
        }
      });
    });
  }

  hardware(d: DeviceDetailDto): [string, string][] {
    return Object.entries((d.hardwareInfo ?? {}) as Record<string, unknown>).filter(([, v]) => v !== null).map(([k, v]) => [HARDWARE[k] ?? words(k), String(v)]);
  }

  rename(d: DeviceDetailDto): void {
    this.editing.set({ name: d.name, location: d.location ?? '' });
  }

  saveName(): void {
    const e = this.editing()!;
    this.run(this.api.put(`devices/${this.id()}`, { name: e.name.trim(), location: e.location.trim() || null }), 'Device saved', () => this.editing.set(null));
  }

  configure(d: DeviceDetailDto): void {
    this.simulation = { ...NO_SIMULATION, ...d.configuration.simulation };
    this.config.set({ ...d.configuration });
  }

  saveConfig(c: AgentConfiguration): void {
    this.run(this.api.put(`devices/${this.id()}/configuration`, { ...c, simulation: this.simulation }), 'Configuration sent to the device', () => this.config.set(null));
  }

  async maintenance(d: DeviceDetailDto): Promise<void> {
    if (d.status === 'Maintenance') {
      this.run(this.api.put(`devices/${d.id}/status`, { maintenance: false, reason: null }), 'Maintenance ended');
      return;
    }
    const reason = await this.feedback.confirm({ title: `Maintenance of ${d.name}`, text: 'Campaigns skip the device until maintenance ends.', confirm: 'Start maintenance', reason: 'Reason' });
    if (reason !== null) {
      this.run(this.api.put(`devices/${d.id}/status`, { maintenance: true, reason }), 'Maintenance started');
    }
  }

  async revoke(d: DeviceDetailDto): Promise<void> {
    const reason = await this.feedback.confirm({ title: 'Revoke certificate', text: `${d.name} loses access at once and must register again.`, confirm: 'Revoke certificate', danger: true, reason: 'Reason' });
    if (reason !== null) {
      this.run(this.api.post(`devices/${d.id}/certificates/revoke`, { reason }), 'Certificate revoked');
    }
  }

  async decommission(d: DeviceDetailDto): Promise<void> {
    if ((await this.feedback.confirm({ title: `Remove ${d.name}`, text: 'The device is removed from the inventory and its certificate is revoked. This cannot be undone.', confirm: 'Remove device', danger: true, type: d.deviceCode })) !== null) {
      this.api.delete(`devices/${d.id}`).subscribe({ next: () => { this.feedback.done('Device removed'); void this.router.navigate(['/devices']); }, error: (e) => this.feedback.failed(e) });
    }
  }

  private run(request: Observable<unknown>, message: string, then: () => void = () => undefined): void {
    request.subscribe({
      next: () => {
        then();
        this.feedback.done(message);
        this.device.load();
      },
      error: (e) => this.feedback.failed(e),
    });
  }
}
