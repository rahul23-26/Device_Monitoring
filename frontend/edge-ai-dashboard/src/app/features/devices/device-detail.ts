import { ChangeDetectionStrategy, Component, computed, effect, inject, input, signal, untracked } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { Router, RouterLink } from '@angular/router';
import { Observable } from 'rxjs';
import { ApiClient, Page } from '../../core/api-client';
import { AgentConfiguration, DeviceDeploymentDto, DeviceDetailDto, DeviceTelemetryDto, SimulationSwitches } from '../../core/api.models';
import { PlatformErrorDto } from '../../core/registry.models';
import { AuthService } from '../../core/auth.service';
import { shortClass } from '../../core/device-classes.service';
import { Features } from '../../core/features.service';
import { AsPipe, dateTime, words } from '../../core/format';
import { Loader } from '../../core/loader';
import { TranslatePipe } from '../../core/preferences.service';
import { LineChart } from '../../shared/charts';
import { Dialog, Feedback } from '../../shared/dialogs';
import { Documents } from '../../shared/documents';
import { Icon } from '../../shared/icons';
import { Source, sourceView } from '../../shared/source';
import { LinkState, RANGES, asCount, asMs, asPercent, connectivity, finished, latency, problems, since, times, volume } from '../../shared/telemetry';
import { Hint, Tip } from '../../shared/tip';
import { Badge, Empty, Kpi, Meter, Option, PageHeader, State, Tabs } from '../../shared/ui';
import { Crumbs } from '../../layout/crumbs.service';
import { EnvironmentState } from '../../layout/environment';
import { DeployModel } from './deploy-model';

const HARDWARE: Record<string, string> = { cpuCount: 'Processor cores', cpuArch: 'Architecture', architecture: 'Architecture', cpuModel: 'Processor', memoryMb: 'Memory (MB)', memoryTotalMb: 'Memory (MB)', diskMb: 'Disk (MB)', diskTotalMb: 'Disk (MB)', osDescription: 'System' };
const LINK: Record<LinkState, string> = { live: 'Connected', later: 'Offline, data sent later', none: 'No data' };

export const NO_SIMULATION: SimulationSwitches = { disconnected: false, cpuSpike: false, inferenceErrorRate: 0, featureDrift: 0, anomalyRate: 0, disconnectSeconds: 120 };

@Component({
  selector: 'app-device-detail',
  imports: [PageHeader, State, Empty, Badge, Kpi, Meter, Tabs, LineChart, Dialog, Documents, DeployModel, Source, Icon, Tip, Hint, FormsModule, RouterLink, AsPipe, TranslatePipe],
  template: `
    @if (device.data(); as d) {
      <app-page-header [heading]="d.name" [text]="typeOf(d) + (d.location ? ' · ' + d.location : '')">
        <app-badge beside [value]="d.status" /><app-badge beside [value]="d.health" /><app-source beside [source]="d.dataSource" [faults]="d.testFaults ?? false" />
        @if (auth.can('devices.manage')) {
          @if (auth.can('deployments.manage')) {<button type="button" class="btn primary" (click)="deploying.set(true)"><app-icon name="rocket" [size]="15" />{{ 'Deploy Model' | tr }}</button>}
          <button type="button" class="btn" (click)="rename(d)"><app-icon name="pencil" [size]="15" />{{ 'Edit' | tr }}</button>
          <button type="button" class="btn" (click)="configure(d)"><app-icon name="sliders" [size]="15" />{{ 'Configure' | tr }}</button>
          <button type="button" class="btn" (click)="maintenance(d)"><app-icon name="wrench" [size]="15" />{{ (d.status === 'Maintenance' ? 'End Maintenance' : 'Start Maintenance') | tr }}</button>
        }
      </app-page-header>
      @if (d.status === 'Offline') {
        <section class="banner warning" role="status"><span class="banner-icon"><app-icon name="wifi-off" [size]="20" /></span><div><h2>{{ 'This device is offline' | tr }}</h2><p>{{ 'Last contact' | tr }} {{ d.lastSeenAt | as: 'ago' }}. {{ 'It keeps running its model and stores the results. Everything is sent as soon as the connection returns.' | tr }}</p></div></section>
      }
      @if (d.status === 'Maintenance') {
        <section class="banner info" role="status"><span class="banner-icon"><app-icon name="wrench" [size]="20" /></span><div><h2>{{ 'In maintenance' | tr }}</h2><p>{{ 'Deployments skip this device until maintenance ends.' | tr }}</p></div></section>
      }
      <app-tabs look="line" [options]="tabs()" [(selected)]="tab" />
      <div class="stack">
        @switch (tab()) {
          @case ('overview') {
            <div class="kpis">
              <app-kpi label="Installed Model" icon="box" [value]="d.currentModelVersion || 'None'" [note]="d.currentModelName || 'Nothing deployed yet'" />
              @if (telemetry.data(); as t) {
                <app-kpi label="Inferences" icon="zap" [value]="t.summary.inferences | as: 'count'" note="In the last hour" [trend]="activity()" />
                <app-kpi label="Average Latency" icon="gauge" [value]="split(t.summary.latencyAvgMs)" unit="ms" note="Time for one inference" />
                <app-kpi label="Inference Error Rate" icon="percent" [value]="t.summary.errorRate | as: 'percent'" [tone]="t.summary.errorRate > 0.05 ? 'critical' : 'good'" [note]="t.summary.errorRate > 0.05 ? 'Above the usual limit of 5%' : 'Within the usual limit of 5%'" />
              }
              <app-kpi label="Last Seen" icon="clock" [value]="d.lastSeenAt | as: 'ago'" [note]="d.status === 'Offline' ? 'Not connected' : 'Connected'" [tone]="d.status === 'Offline' ? 'critical' : 'good'" />
            </div>
            @if (d.activeDeployment; as a) {
              <section class="card update"><app-icon name="rocket" /><span><strong>{{ 'Update in progress' | tr }}:</strong> <a [routerLink]="['/deployments', a.campaignId]">{{ a.campaignName }}</a></span><app-badge [value]="a.targetStatus" /></section>
            }
            @if (auth.can('telemetry.read')) {
              <section class="card">
                <div class="card-head"><h2>{{ 'Connectivity History' | tr }} <app-hint text="Without a connection the device keeps working. Its data is stored on the device and sent afterwards." /></h2><app-tabs [options]="ranges" [(selected)]="range" (changed)="telemetry.load()" /></div>
                @if (telemetry.data()) {
                  <div class="links" role="img" [attr.aria-label]="linkSummary() | tr">@for (p of links(); track p.at) {<span [class]="p.state" [appTip]="moment(p.at) + ' · ' + (linkText[p.state] | tr)"></span>}</div>
                  <div class="links-foot"><span>{{ links()[0]?.at | as: 'ago' }}</span><span class="keys"><i class="live"></i>{{ 'Connected' | tr }}<i class="later"></i>{{ 'Offline, data sent later' | tr }}<i class="none"></i>{{ 'No data' | tr }}</span><span>{{ 'Now' | tr }}</span></div>
                } @else {<app-state [loader]="telemetry" [lines]="2" />}
              </section>
            }
            <div class="grid">
              <section class="card">
                <h2>{{ 'Hardware Utilization' | tr }}</h2>
                @if (d.lastTelemetry; as t) {
                  <app-meter label="Processor" [value]="t.cpuPercent" />
                  <app-meter label="Memory" [value]="(t.memoryUsedMb / t.memoryTotalMb) * 100" [text]="gb(t.memoryUsedMb) + ' of ' + gb(t.memoryTotalMb) + ' GB'" />
                  <app-meter label="Disk" [value]="(t.diskUsedMb / t.diskTotalMb) * 100" [text]="gb(t.diskUsedMb) + ' of ' + gb(t.diskTotalMb) + ' GB'" />
                  <dl class="facts inline">
                    <dt>{{ 'Temperature' | tr }}</dt><dd>{{ t.temperatureC == null ? ('Not measured' | tr) : t.temperatureC.toFixed(1) + ' °C' }}</dd>
                    <dt>{{ 'Running for' | tr }}</dt><dd>{{ t.uptimeSeconds | as: 'duration' }}</dd>
                    <dt>{{ 'Waiting to be sent' | tr }} <app-hint text="Results stored on the device until the next upload." /></dt><dd>{{ t.bufferedItems }}</dd>
                  </dl>
                  <p class="support measured">{{ 'Measured' | tr }} {{ t.collectedAt | as: 'ago' }}</p>
                } @else {<app-empty icon="gauge" heading="No measurements yet" text="The first values arrive about a minute after the device connects." />}
              </section>
              @if (auth.can('telemetry.read')) {
                <section class="card"><app-line-chart heading="Recent Inference Activity" [times]="inferenceTimes()" [series]="volume()" [format]="count" empties="No activity in this period." /></section>
              }
            </div>
          }
          @case ('telemetry') {
            <div class="bar"><p class="muted">@if (telemetry.data(); as t) {{{ t.summary.inferences | as: 'count' }} {{ 'inferences' | tr }}. {{ t.summary.transferSavings.reductionPercent.toFixed(0) }}% {{ 'less data sent than raw sensor data.' | tr }}}</p><app-tabs [options]="ranges" [(selected)]="range" (changed)="telemetry.load()" /></div>
            @if (telemetry.data()) {
              <div class="grid">
                <section class="card"><app-line-chart heading="Inference Latency" [times]="inferenceTimes()" [series]="latency()" [format]="ms" /></section>
                <section class="card"><app-line-chart heading="Inference Activity" [times]="inferenceTimes()" [series]="volume()" [format]="count" /></section>
                <section class="card"><app-line-chart heading="Errors and Anomalies" hint="Share of all inferences in each interval." [times]="inferenceTimes()" [series]="problems()" [format]="percent" /></section>
                <section class="card"><app-line-chart heading="Processor, Memory and Disk" [times]="resourceTimes()" [series]="resources()" [format]="percent" /></section>
              </div>
            } @else {<div class="card"><app-state [loader]="telemetry" /></div>}
          }
          @case ('deployments') {
            <section class="card">
              <h2>{{ 'Deployment History' | tr }}</h2>
              @if (deployments.data(); as list) {
                @if (list.length) {
                  <div class="table-wrap"><table>
                    <thead><tr><th>{{ 'Deployment' | tr }}</th><th>{{ 'Model' | tr }}</th><th>{{ 'Stage' | tr }}</th><th>{{ 'Result' | tr }}</th><th>{{ 'Updated' | tr }}</th></tr></thead>
                    <tbody>@for (x of list; track x.campaignId) {<tr><td><a [routerLink]="['/deployments', x.campaignId]">{{ x.campaignName }}</a>@if (x.lastError) {<small>{{ x.lastError | as: 'plain' }}</small>}</td><td>{{ x.modelName }} <span class="ver">{{ x.version }}</span></td><td>{{ (x.wave === 'Canary' ? 'Canary' : 'Full rollout') | tr }}</td><td><app-badge [value]="x.status" /></td><td class="nowrap">{{ x.updatedAt | as: 'ago' }}</td></tr>}</tbody>
                  </table></div>
                } @else {<app-empty icon="rocket" heading="Nothing deployed yet" text="Deployments to this device appear here." />}
              } @else {<app-state [loader]="deployments" [lines]="3" />}
            </section>
          }
          @case ('connection') {
            <div class="grid">
              <section class="card">
                <div class="card-head"><h2>{{ 'Device Connection' | tr }}</h2><app-badge [value]="connected(d) ? 'Online' : 'Offline'" [text]="connected(d) ? 'Device Connected' : 'Not Connected'" /></div>
                <dl class="facts">
                  <dt>{{ 'Device code' | tr }}</dt><dd class="mono">{{ d.deviceCode }}</dd>
                  <dt>{{ 'Last heartbeat' | tr }} <app-hint text="Sent by the agent at a fixed interval. It also says where the device's data comes from." /></dt><dd>@if (d.lastHeartbeatAt) {{{ d.lastHeartbeatAt | as: 'ago' }} · {{ d.lastHeartbeatAt | as: 'date' }}} @else {{{ 'None received yet' | tr }}}</dd>
                  <dt>{{ 'Last contact' | tr }} <app-hint text="Any message of the device: heartbeat, results, or a question for commands." /></dt><dd>@if (d.lastSeenAt) {{{ d.lastSeenAt | as: 'ago' }} · {{ d.lastSeenAt | as: 'date' }}} @else {{{ 'Never' | tr }}}</dd>
                  <dt>{{ 'Heartbeat interval' | tr }}</dt><dd>{{ d.configuration.heartbeatIntervalSeconds }} s</dd>
                  <dt>{{ 'IP Address' | tr }}</dt><dd class="mono">{{ d.ipAddress || '–' }}</dd>
                  <dt>{{ 'Agent version' | tr }}</dt><dd class="mono">{{ d.agentVersion || '–' }}</dd>
                  <dt>{{ 'Identity' | tr }}</dt><dd>@if (d.certificate; as c) {{{ 'Certificate' | tr }} <app-badge [value]="c.status" /> {{ 'valid until' | tr }} {{ c.notAfter | as: 'date' }}} @else {{{ 'No certificate' | tr }}}</dd>
                </dl>
              </section>
              <section class="card">
                <div class="card-head"><h2>{{ 'Data Source' | tr }}</h2><app-source [source]="d.dataSource" [faults]="d.testFaults ?? false" /></div>
                <p class="muted">{{ sourceOf(d).tip | tr }}</p>
                <dl class="facts">
                  <dt>{{ 'Reported by the device' | tr }}</dt><dd>{{ sourceName(d.dataSource) | tr }}</dd>
                  <dt>{{ 'Configured source' | tr }}</dt><dd>{{ sourceName(d.configuration.sensorSource) | tr }}</dd>
                  <dt>{{ 'Fault switches' | tr }}</dt><dd>{{ (d.testFaults ? 'On: results count as simulated' : 'Off') | tr }}</dd>
                </dl>
                @if (environment.data(); as e) {
                  <h3 class="sub">{{ 'Platform Side' | tr }}</h3>
                  <dl class="facts">
                    <dt>{{ 'Database' | tr }}</dt><dd>{{ (e.database.connected ? 'Connected' : 'Not reachable') | tr }}@if (e.database.connected) { · {{ e.database.server }}}</dd>
                    <dt>{{ 'Message Broker (MQTT)' | tr }}</dt><dd>{{ (!e.broker.enabled ? 'Not used. Devices report over HTTPS.' : e.broker.connected ? 'Connected' : 'Not connected. Devices report over HTTPS meanwhile.') | tr }}</dd>
                  </dl>
                }
              </section>
            </div>
          }
          @case ('technical') {
            <div class="grid">
              <section class="card">
                <h2>{{ 'Device Information' | tr }}</h2>
                <dl class="facts">
                  <dt>{{ 'Device code' | tr }}</dt><dd class="mono">{{ d.deviceCode }}</dd>
                  <dt>{{ 'Device type' | tr }}</dt><dd>{{ d.deviceClassName }}</dd>
                  <dt>{{ 'Device groups' | tr }}</dt><dd>@for (g of d.groups; track g.id) {{{ g.name }}{{ $last ? '' : ', ' }}} @empty {{{ 'None' | tr }}}</dd>
                  <dt>{{ 'Agent version' | tr }} <app-hint text="The agent is the program on the device that runs the models and talks to the platform." /></dt><dd class="mono">{{ d.agentVersion || '–' }}</dd>
                  <dt>{{ 'Operating system' | tr }}</dt><dd>{{ d.osVersion || '–' }}</dd>
                  <dt>{{ 'Network address' | tr }}</dt><dd class="mono">{{ d.ipAddress || '–' }}</dd>
                  @for (h of hardware(d); track h[0]) {<dt>{{ h[0] | tr }}</dt><dd>{{ h[1] }}</dd>}
                  <dt>{{ 'Registered' | tr }}</dt><dd>{{ d.registeredAt | as: 'date' }}</dd>
                </dl>
              </section>
              <section class="card">
                <div class="card-head"><h2>{{ 'Security Certificate' | tr }} <app-hint text="Proves the identity of the device on every connection." /></h2>@if (d.certificate; as c) {<app-badge [value]="c.status" />}</div>
                @if (d.certificate; as c) {
                  <dl class="facts">
                    <dt>{{ 'Valid until' | tr }}</dt><dd>{{ c.notAfter | as: 'date' }}</dd>
                    <dt>{{ 'Serial number' | tr }}</dt><dd class="mono">{{ c.serialNumber }}</dd>
                    <dt>{{ 'Fingerprint' | tr }}</dt><dd class="mono">{{ c.thumbprintSha256 }}</dd>
                  </dl>
                  @if (c.status === 'Active' && auth.can('devices.manage')) {<p class="danger-row"><button type="button" class="btn small danger-quiet" (click)="revoke(d)">{{ 'Revoke Certificate' | tr }}</button></p>}
                } @else {<app-empty icon="key" heading="No certificate" text="The device must be registered again before it can connect." />}
              </section>
            </div>
            @if (auth.can('devices.manage')) {
              <section class="card remove"><div><h2>{{ 'Remove This Device' | tr }}</h2><p class="muted">{{ 'It disappears from the fleet and loses its access. This cannot be undone.' | tr }}</p></div><button type="button" class="btn danger-quiet" (click)="decommission(d)"><app-icon name="trash" [size]="15" />{{ 'Remove Device' | tr }}</button></section>
            }
          }
          @case ('errors') {
            <section class="card">
              <div class="card-head"><h2>{{ 'Error Log' | tr }} <app-hint text="Problems the agent on this device reports: its own failures, errors Windows records, a full disk, overload. What it repaired by itself is marked as fixed automatically." /></h2><a class="btn small" routerLink="/errors" [queryParams]="{ deviceId: d.id }">{{ 'Open in Error Center' | tr }}</a></div>
              @if (errors.data(); as page) {
                @if (page.items.length) {
                  <div class="table-wrap"><table>
                    <thead><tr><th>{{ 'Severity' | tr }}</th><th>{{ 'What happened' | tr }}</th><th class="num">{{ 'Times' | tr }}</th><th>{{ 'Last time' | tr }}</th><th>{{ 'State' | tr }}</th></tr></thead>
                    <tbody>@for (e of page.items; track e.id) {<tr>
                      <td><app-badge [value]="severityState[e.severity] ?? 'Deprecated'" [text]="e.severity" /></td>
                      <td class="what"><strong>{{ e.message }}</strong><small class="mono">{{ e.errorCode }}</small>@if (e.originalError && e.originalError !== e.message) {<details><summary>{{ 'Details' | tr }}</summary><pre class="log">{{ e.originalError }}</pre></details>}</td>
                      <td class="num">{{ e.occurrences }}</td>
                      <td class="nowrap">{{ e.lastOccurredAt | as: 'ago' }}</td>
                      <td><app-badge [value]="resolutionState[e.resolution] ?? 'Deprecated'" [text]="e.fixedAutomatically ? 'Fixed automatically' : e.resolution" /></td>
                    </tr>}</tbody>
                  </table></div>
                } @else {<app-empty icon="check-circle" heading="No problems reported" text="Problems the agent finds on this device, and what it repaired by itself, appear here." />}
              } @else {<app-state [loader]="errors" [lines]="3" />}
            </section>
          }
          @case ('files') {<app-documents entityType="Device" [entityId]="d.id" [manage]="auth.can('devices.manage')" />}
        }
      </div>
    } @else {<div class="card"><app-state [loader]="device" [lines]="8" /></div>}

    @if (deploying() && device.data(); as d) {<app-deploy-model [device]="d" (closed)="deploying.set(false)" />}
    @if (editing(); as e) {
      <app-dialog heading="Edit Device" (closed)="editing.set(null)">
        <form (ngSubmit)="saveName()">
          <label class="field"><span>{{ 'Name' | tr }}</span><input name="name" required maxlength="128" [(ngModel)]="e.name" /></label>
          <label class="field"><span>{{ 'Location' | tr }}</span><input name="location" maxlength="256" [placeholder]="'Pump hall, line 2' | tr" [(ngModel)]="e.location" /></label>
          <footer><button type="button" class="btn" (click)="editing.set(null)">{{ 'Cancel' | tr }}</button><button class="btn primary">{{ 'Save Device' | tr }}</button></footer>
        </form>
      </app-dialog>
    }
    @if (config(); as c) {
      <app-dialog heading="Configure Device" [wide]="true" (closed)="config.set(null)">
        <form (ngSubmit)="saveConfig(c)">
          <h3>{{ 'Data Collection' | tr }}</h3>
          <div class="form-grid">
            <label class="field"><span>{{ 'Measuring window (seconds)' | tr }}</span><input type="number" name="w" min="1" max="3600" [(ngModel)]="c.windowSeconds" /></label>
            <label class="field"><span>{{ 'Send results every (seconds)' | tr }}</span><input type="number" name="u" min="1" max="3600" [(ngModel)]="c.uploadIntervalSeconds" /></label>
            <label class="field"><span>{{ 'Report presence every (seconds)' | tr }}</span><input type="number" name="h" min="5" max="3600" [(ngModel)]="c.heartbeatIntervalSeconds" /></label>
            <label class="field"><span>{{ 'Measure hardware every (seconds)' | tr }}</span><input type="number" name="r" min="5" max="3600" [(ngModel)]="c.resourceSampleIntervalSeconds" /></label>
            <label class="field"><span>{{ 'Storage while offline (MB)' | tr }}</span><input type="number" name="b" min="1" [(ngModel)]="c.bufferMaxMb" /></label>
            <label class="field"><span>{{ 'Anomaly threshold' | tr }}</span><input type="number" name="a" step="any" min="0" [(ngModel)]="c.anomalyThreshold" /></label>
            <label class="field"><span>{{ 'Sensor source' | tr }}</span><select name="s" [(ngModel)]="c.sensorSource"><option value="system">{{ 'System (real metrics of the device)' | tr }}</option><option value="simulated">{{ 'Simulated' | tr }}</option><option value="mqtt">MQTT</option></select></label>
            <label class="field"><span>{{ 'Sensor rate (per second)' | tr }}</span><input type="number" name="f" step="any" min="0.1" [(ngModel)]="c.sensorRateHz" /></label>
          </div>
          <details>
            <summary>{{ 'Simulate faults (for tests and demonstrations)' | tr }}</summary>
            <div class="form-grid sim">
              <label class="check"><input type="checkbox" name="d" [(ngModel)]="simulation.disconnected" /> {{ 'Disconnect from the network' | tr }}</label>
              <label class="field"><span>{{ 'Disconnected for (seconds)' | tr }}</span><input type="number" name="ds" min="5" max="3600" [(ngModel)]="simulation.disconnectSeconds" /></label>
              <label class="field"><span>{{ 'Input drift (0 to 1)' | tr }}</span><input type="number" name="fd" step="0.05" min="0" max="1" [(ngModel)]="simulation.featureDrift" /></label>
              <label class="field"><span>{{ 'Error rate (0 to 1)' | tr }}</span><input type="number" name="er" step="0.05" min="0" max="1" [(ngModel)]="simulation.inferenceErrorRate" /></label>
              <label class="field"><span>{{ 'Anomaly rate (0 to 1)' | tr }}</span><input type="number" name="ar" step="0.05" min="0" max="1" [(ngModel)]="simulation.anomalyRate" /></label>
              <label class="check"><input type="checkbox" name="cpu" [(ngModel)]="simulation.cpuSpike" /> {{ 'Load the processor' | tr }}</label>
            </div>
          </details>
          <footer><button type="button" class="btn" (click)="config.set(null)">{{ 'Cancel' | tr }}</button><button class="btn primary">{{ 'Send to Device' | tr }}</button></footer>
        </form>
      </app-dialog>
    }
  `,
  styles: `
    .banner { margin-bottom: 18px; }
    h3.sub { margin: 18px 0 10px; font-size: 13px; color: var(--muted); font-weight: 600; }
    .update { display: flex; align-items: center; gap: 12px; padding: 13px 18px; }
    .update app-icon { color: var(--indigo); }
    .links { display: flex; gap: 2px; height: 34px; }
    .links span { flex: 1; border-radius: 3px; background: var(--fill-good); min-width: 1px; transition: opacity .12s; }
    .links span:hover { opacity: .7; }
    .links .later, .keys .later { background: var(--fill-warning); }
    .links .none, .keys .none { background: var(--line-strong); }
    .links-foot { display: flex; justify-content: space-between; gap: 12px; margin-top: 9px; color: var(--muted); font-size: 12.5px; flex-wrap: wrap; }
    .keys { display: flex; align-items: center; gap: 6px; }
    .keys i { width: 8px; height: 8px; border-radius: 3px; background: var(--fill-good); }
    .keys i:not(:first-child) { margin-left: 12px; }
    .inline { margin-top: 18px; padding-top: 16px; border-top: 1px solid var(--line); }
    .measured { margin: 12px 0 0; }
    .bar { display: flex; justify-content: space-between; align-items: center; gap: 12px; flex-wrap: wrap; }
    .bar p { margin: 0; }
    .danger-row { margin: 16px 0 0; }
    .remove { display: flex; justify-content: space-between; align-items: center; gap: 16px; flex-wrap: wrap; }
    .remove h2 { margin: 0 0 2px; }
    .remove p { margin: 0; }
    .sim { align-items: end; padding-top: 8px; }
    td.what { min-width: 260px; max-width: 560px; }
    td.what small { display: block; }
    pre.log { white-space: pre-wrap; word-break: break-word; max-height: 260px; overflow: auto; margin: 6px 0 4px; padding: 8px 10px; border: 1px solid var(--line); border-radius: 6px; font-size: 12px; }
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
  readonly environment = inject(EnvironmentState);
  /** Connected: the platform hears from the device. A device in the Error state is connected, it reports the error itself. */
  readonly connected = (d: DeviceDetailDto) => d.status === 'Online' || d.status === 'Error';
  readonly sourceOf = (d: DeviceDetailDto) => sourceView(d.dataSource, d.testFaults ?? false);
  readonly sourceName = (source?: string | null): string =>
    ({ system: 'Real: metrics of the device itself', mqtt: 'Real: sensors connected to the device', simulated: 'Simulated: generated on the device' })[(source ?? '').toLowerCase()] ?? 'Not reported yet';
  readonly tab = signal('overview');
  readonly tabs = computed<Option[]>(() => [
    { value: 'overview', label: 'Overview' },
    ...(this.auth.can('telemetry.read') ? [{ value: 'telemetry', label: 'Performance' }] : []),
    { value: 'deployments', label: 'Deployment History' },
    { value: 'connection', label: 'Connection' },
    { value: 'technical', label: 'Technical Details' },
    ...(this.auth.can('telemetry.read') ? [{ value: 'errors', label: 'Error Log', count: this.openErrors() || undefined }] : []),
    ...(this.features.on('documents') ? [{ value: 'files', label: 'Documents' }] : []),
  ]);
  /** What the agent reported about this device, newest first: open problems and what it repaired by itself. */
  readonly errors = new Loader(() => this.api.get<Page<PlatformErrorDto>>('errors', { deviceId: this.id(), kind: 'device', pageSize: 50 })).every(30);
  readonly openErrors = computed(() => (this.errors.data()?.items ?? []).filter((e) => e.resolution === 'Open').length);
  readonly severityState: Partial<Record<string, string>> = { Critical: 'Critical', Error: 'Error', Warning: 'Warning', Info: 'Notified' };
  readonly resolutionState: Partial<Record<string, string>> = { Open: 'Open', Acknowledged: 'Notified', Resolved: 'Success' };
  readonly device = new Loader(() => this.api.get<DeviceDetailDto>(`devices/${this.id()}`)).every(10);
  readonly telemetry = new Loader(() => this.api.get<DeviceTelemetryDto>(`telemetry/devices/${this.id()}`, since(this.range()))).every(15);
  readonly deployments = new Loader(() => this.api.get<DeviceDeploymentDto[]>(`devices/${this.id()}/deployments`)).every(15);
  private readonly inference = computed(() => finished(this.telemetry.data()?.inference ?? []));
  readonly activity = computed(() => this.inference().map((p) => p.inferences));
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
  readonly links = computed(() => {
    const t = this.telemetry.data();
    const d = this.device.data();
    return t && d ? connectivity(t.resources, t.from, t.to, t.bucketSeconds, d.registeredAt) : [];
  });
  readonly linkSummary = computed(() => `${this.links().filter((p) => p.state === 'live').length} of ${this.links().length} intervals connected`);
  readonly linkText = LINK;
  readonly moment = dateTime;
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
          this.errors.load();
        }
      });
    });
  }

  typeOf = (d: DeviceDetailDto): string => shortClass(d.deviceClassName);
  gb = (mb: number): string => (mb / 1024).toFixed(mb < 10_240 ? 1 : 0);
  split = (ms: number): string => asMs(ms).replace(' ms', '');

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
    const reason = await this.feedback.confirm({ title: 'Start Maintenance', text: `Deployments skip ${d.name} until maintenance ends.`, confirm: 'Start Maintenance', reason: 'Reason' });
    if (reason !== null) {
      this.run(this.api.put(`devices/${d.id}/status`, { maintenance: true, reason }), 'Maintenance started');
    }
  }

  async revoke(d: DeviceDetailDto): Promise<void> {
    const reason = await this.feedback.confirm({ title: 'Revoke Certificate', text: `${d.name} loses access at once and must register again.`, confirm: 'Revoke Certificate', danger: true, reason: 'Reason' });
    if (reason !== null) {
      this.run(this.api.post(`devices/${d.id}/certificates/revoke`, { reason }), 'Certificate revoked');
    }
  }

  async decommission(d: DeviceDetailDto): Promise<void> {
    if ((await this.feedback.confirm({ title: `Remove ${d.name}`, text: 'The device is removed from the fleet and its certificate is revoked. This cannot be undone.', confirm: 'Remove Device', danger: true, type: d.deviceCode })) !== null) {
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
