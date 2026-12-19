import { ChangeDetectionStrategy, Component, computed, effect, inject, input, signal, untracked } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { RouterLink } from '@angular/router';
import { ApiClient, Page, errorMessage } from '../../core/api-client';
import { ModelDto } from '../../core/api.models';
import { AuthService } from '../../core/auth.service';
import { Loader } from '../../core/loader';
import {
  AdapterCatalogueDto, AdapterConfigurationDto, CapabilityDto, ConfigurationProblemDto, ConnectionTestDto, DeviceCategoryDto, DeviceHealthViewDto, DiscoveryResultDto, InputFieldDto, InputMappingDto,
  ADAPTER_EXAMPLES, KNOWN_CAPABILITIES, ManufacturerDto, ProjectDto, RegistryDeviceDetailDto, RegistryDeviceDto, dataLabel, executionLabel, modeLabel, parseFields, readingValue,
} from '../../core/registry.models';
import { Crumbs } from '../../layout/crumbs.service';
import { Dialog, Feedback } from '../../shared/dialogs';
import { LIST_UI, Tabs } from '../../shared/ui';
import { REGISTRY_STYLES } from './registry-styles';


const VIEWS = [
  { value: 'overview', label: 'Overview' }, { value: 'health', label: 'Health' }, { value: 'capabilities', label: 'Capabilities' },
  { value: 'relations', label: 'Gateway & Parts' }, { value: 'adapter', label: 'Connection' }, { value: 'mappings', label: 'Model Inputs' },
];

interface Profile { deviceTypeId: string; manufacturerId: string; modelNumber: string; serialNumber: string; firmwareVersion: string; connectionType: string; protocols: string }

@Component({
  selector: 'app-registry-detail',
  imports: [LIST_UI, Tabs, Dialog, FormsModule, RouterLink],
  template: `
    @if (detail.data(); as x) {
      <app-page-header [heading]="x.device.name" [text]="(x.device.deviceType ?? 'Not classified') + ' · ' + x.device.deviceCode">
        <span beside class="chip">{{ mode(x.device.integrationMode) | tr }}</span>
        @if (x.device.integrationMode === 'NATIVE_EDGE_AGENT') {<a class="btn" [routerLink]="['/devices', x.device.id]"><app-icon name="cpu" [size]="15" />{{ 'Agent, Model and Telemetry' | tr }}</a>}
        <a class="btn" routerLink="/compatibility" [queryParams]="{ deviceId: x.device.id }"><app-icon name="check-square" [size]="15" />{{ 'Check a Model' | tr }}</a>
      </app-page-header>
      <app-tabs look="line" [options]="views(x.device)" [(selected)]="view" />
      @if (error()) {<div class="form-error" role="alert">{{ error() }}</div>}
      <div class="stack">
        @switch (view()) {
          @case ('overview') {
            <div class="grid">
              <section class="card">
                <div class="card-head"><h2>{{ 'Device' | tr }}</h2>@if (canManage) {<button type="button" class="btn small" (click)="editProfile(x)">{{ 'Edit' | tr }}</button>}</div>
                <dl class="facts">
                  <dt>{{ 'Category' | tr }}</dt><dd>{{ x.device.category ?? ('Not classified' | tr) }}</dd>
                  <dt>{{ 'Device Type' | tr }}</dt><dd>{{ x.device.deviceType ?? ('Not classified' | tr) }}</dd>
                  <dt>{{ 'Manufacturer' | tr }}</dt><dd>{{ x.device.manufacturer ?? ('Not entered' | tr) }}</dd>
                  <dt>{{ 'Model number' | tr }}</dt><dd class="mono">{{ x.device.modelNumber ?? ('Not entered' | tr) }}</dd>
                  <dt>{{ 'Serial number' | tr }}</dt><dd class="mono">{{ x.device.serialNumber ?? ('Not entered' | tr) }}</dd>
                  <dt>{{ 'Firmware' | tr }}</dt><dd class="mono">{{ x.device.firmwareVersion ?? ('Not entered' | tr) }}</dd>
                  <dt>{{ 'Operating system' | tr }}</dt><dd>{{ x.device.operatingSystem ?? ('Not reported' | tr) }}</dd>
                  <dt>{{ 'Location' | tr }}</dt><dd>{{ x.device.location ?? ('Not entered' | tr) }}</dd>
                  <dt>{{ 'Registered' | tr }}</dt><dd>{{ x.device.registeredAt | as: 'date' }}</dd>
                </dl>
              </section>
              <section class="card">
                <div class="card-head"><h2>{{ 'How it is reached' | tr }}</h2></div>
                <dl class="facts">
                  <dt>{{ 'Connection' | tr }}</dt><dd>{{ mode(x.device.integrationMode) | tr }}</dd>
                  <dt>{{ 'Model runs' | tr }}</dt><dd>{{ execution(x.device) | tr }}@if (x.device.gatewayName) { · <a [routerLink]="['/registry', x.device.gatewayId]">{{ x.device.gatewayName }}</a>}</dd>
                  <dt>{{ 'Connection type' | tr }}</dt><dd>{{ x.device.connectionType ?? ('Not entered' | tr) }}</dd>
                  <dt>{{ 'Protocols' | tr }}</dt><dd>{{ x.protocols.length ? x.protocols.join(', ') : ('None entered' | tr) }}</dd>
                  <dt>{{ 'Status' | tr }}</dt><dd><app-badge [value]="x.device.status" /></dd>
                  <dt>{{ 'Health' | tr }}</dt><dd>@if (x.device.health === 'Unknown') {<span class="muted">{{ 'Not known' | tr }}</span>} @else {<app-badge [value]="x.device.health" />}</dd>
                  <dt>{{ 'Data' | tr }}</dt><dd>{{ data(x.device) | tr }}</dd>
                  <dt>{{ 'Last communication' | tr }}</dt><dd>@if (x.device.lastCommunicationAt) {{{ x.device.lastCommunicationAt | as: 'ago' }}} @else {{{ 'Never' | tr }}}</dd>
                </dl>
              </section>
            </div>
            <section class="card">
              <div class="card-head"><h2>{{ 'Projects' | tr }}</h2>@if (canManage) {<button type="button" class="btn small" (click)="pickProject()"><app-icon name="plus" [size]="14" />{{ 'Add to Project' | tr }}</button>}</div>
              @if (x.projects.length) {
                <div class="table-wrap"><table><thead><tr><th>{{ 'Project' | tr }}</th><th>{{ 'Site' | tr }}</th><th>{{ 'Location' | tr }}</th><th></th></tr></thead><tbody>
                  @for (p of x.projects; track p.projectId) {<tr><td><strong>{{ p.projectName }}</strong><small class="mono">{{ p.projectCode }}</small></td><td>{{ p.site ?? '–' }}</td><td>{{ p.location ?? '–' }}</td>
                    <td>@if (canManage) {<button type="button" class="btn small" (click)="act(api.delete('projects/' + p.projectId + '/devices/' + x.device.id), 'Removed from the project')">{{ 'Remove' | tr }}</button>}</td></tr>}
                </tbody></table></div>
              } @else {<p class="muted">{{ 'This device is in no project.' | tr }}</p>}
            </section>
          }
          @case ('health') {
            @if (health.data(); as h) {
              <section class="card">
                <div class="card-head"><h2>{{ 'What this device reports' | tr }}</h2><span class="muted">{{ mode(h.integrationMode) | tr }}</span></div>
                @if (h.metrics.length) {
                  <div class="table-wrap"><table><thead><tr><th>{{ 'Measurement' | tr }}</th><th class="num">{{ 'Value' | tr }}</th><th>{{ 'From' | tr }}</th><th>{{ 'Measured' | tr }}</th></tr></thead><tbody>
                    @for (m of h.metrics; track m.name) {<tr><td>{{ label(m.name) | tr }}</td><td class="num">@if (m.value !== null && m.value !== undefined) {{{ m.value }}{{ m.unit ? ' ' + m.unit : '' }}} @else if (m.text) {<app-badge [value]="m.text" />} @else {<span class="muted">{{ 'Not available' | tr }}</span>}</td><td>{{ (m.source === 'agent' ? 'Agent on the device' : 'Adapter that reads it') | tr }}</td><td class="nowrap">{{ m.at | as: 'ago' }}</td></tr>}
                  </tbody></table></div>
                }
                @for (n of h.notAvailable; track n) {<p class="tipbox"><app-icon name="minus" [size]="16" /><span><strong>{{ 'Not available' | tr }}:</strong> {{ n | tr }}</span></p>}
              </section>
              @if (h.integrationMode !== 'NATIVE_EDGE_AGENT') {
                <section class="card">
                  <div class="card-head"><h2>{{ 'Latest readings' | tr }}</h2><span class="muted">{{ 'One line per metric, as the device delivered it' | tr }}</span></div>
                  @if (h.latestReadings.length) {
                    <div class="table-wrap"><table><thead><tr><th>{{ 'Metric' | tr }}</th><th class="num">{{ 'Value' | tr }}</th><th>{{ 'Quality' | tr }}</th><th>{{ 'Protocol' | tr }}</th><th>{{ 'Measured' | tr }}</th></tr></thead><tbody>
                      @for (r of h.latestReadings; track r.metric) {<tr><td class="mono">{{ r.metric }}</td><td class="num">@if (r.quality === 'Bad') {<span class="muted">{{ 'No value' | tr }}</span>} @else {{{ value(r) }}}</td><td><app-badge [value]="r.quality === 'Good' ? 'Valid' : r.quality === 'Bad' ? 'Failed' : 'Warning'" [text]="r.quality === 'Good' ? 'Good' : r.quality === 'Bad' ? 'Read failed' : 'Uncertain'" />@if (r.detail) {<small>{{ r.detail }}</small>}</td><td>{{ r.protocol }}</td><td class="nowrap">{{ r.timestamp | as: 'ago' }}</td></tr>}
                    </tbody></table></div>
                  } @else {<app-empty icon="inbox" heading="No readings yet" text="Nothing has been read from this device. Set up its connection and switch it on." />}
                </section>
              }
              @if (h.gateway; as g) {
                <section class="card">
                  <div class="card-head"><h2>{{ 'As a gateway' | tr }}</h2><span class="muted">{{ g.connectedDevices }} {{ (g.connectedDevices === 1 ? 'device behind it' : 'devices behind it') | tr }}</span></div>
                  <div class="table-wrap"><table><thead><tr><th>{{ 'Device' | tr }}</th><th>{{ 'Connection' | tr }}</th><th>{{ 'Last reading' | tr }}</th></tr></thead><tbody>
                    @for (c of g.devices; track c.deviceId) {<tr><td><a [routerLink]="['/registry', c.deviceId]">{{ c.name }}</a><small class="mono">{{ c.deviceCode }}</small></td><td>@if (c.connectionState) {<app-badge [value]="c.connectionState === 'Connected' ? 'Online' : c.connectionState === 'Faulted' ? 'Failed' : 'Offline'" [text]="c.connectionState" />} @else {<span class="muted">{{ 'Never read' | tr }}</span>}</td><td class="nowrap">@if (c.lastReadingAt) {{{ c.lastReadingAt | as: 'ago' }}} @else {<span class="muted">{{ 'Never' | tr }}</span>}</td></tr>}
                  </tbody></table></div>
                </section>
              }
              @if (h.history.length) {
                <section class="card">
                  <div class="card-head"><h2>{{ 'Health history' | tr }}</h2></div>
                  <div class="table-wrap"><table><thead><tr><th>{{ 'When' | tr }}</th><th>{{ 'Health' | tr }}</th><th>{{ 'Detail' | tr }}</th></tr></thead><tbody>
                    @for (e of h.history; track e.recordedAt) {<tr><td class="nowrap">{{ e.recordedAt | as: 'date' }}</td><td>@if (e.health === 'Unknown') {<span class="muted">{{ 'Not known' | tr }}</span>} @else {<app-badge [value]="e.health" />}</td><td class="mono">{{ e.detail ?? '' }}</td></tr>}
                  </tbody></table></div>
                </section>
              }
            } @else {<section class="card"><app-state [loader]="health" /></section>}
          }
          @case ('capabilities') {
            <section class="card">
              <div class="card-head"><h2>{{ 'What is known about this device' | tr }}</h2>
                @if (canManage) {<div class="actions"><button type="button" class="btn small" [disabled]="busy()" (click)="discover(x.device)">@if (busy()) {<app-icon name="loader" [spin]="true" [size]="14" />} @else {<app-icon name="search" [size]="14" />}{{ 'Run Discovery' | tr }}</button><button type="button" class="btn small" (click)="capability.set({ name: '', value: '', source: 'Administrator' })"><app-icon name="plus" [size]="14" />{{ 'Enter a Value' | tr }}</button></div>}
              </div>
              <p class="muted">{{ 'Each value says where it comes from. A model check uses discovered and administrator values, names manufacturer values, and leaves unverified ones out.' | tr }}</p>
              @for (n of notes(); track n) {<p class="tipbox"><app-icon name="alert-circle" [size]="16" /><span>{{ n }}</span></p>}
              <div class="table-wrap"><table><thead><tr><th>{{ 'Capability' | tr }}</th><th>{{ 'Value' | tr }}</th><th>{{ 'Origin' | tr }}</th><th>{{ 'Recorded' | tr }}</th><th></th></tr></thead><tbody>
                @for (k of known; track k.name) {
                  @if (find(x.capabilities, k.name); as c) {<tr><td>{{ k.label | tr }}<small class="mono">{{ c.name }}</small></td><td class="mono">{{ c.value }}</td><td><app-badge [value]="tone(c.source)" [text]="c.source" /></td><td class="nowrap">{{ c.recordedAt | as: 'ago' }}</td><td>@if (canManage) {<button type="button" class="btn small" (click)="capability.set({ name: c.name, value: c.value, source: c.source === 'Discovered' ? 'Administrator' : c.source })">{{ 'Edit' | tr }}</button>}</td></tr>}
                  @else {<tr><td>{{ k.label | tr }}<small class="mono">{{ k.name }}</small></td><td colspan="3"><span class="chip">{{ 'Capability unknown' | tr }}</span></td><td>@if (canManage) {<button type="button" class="btn small" (click)="capability.set({ name: k.name, value: '', source: 'Administrator' })">{{ 'Enter' | tr }}</button>}</td></tr>}
                }
                @for (c of others(x.capabilities); track c.name) {<tr><td class="mono">{{ c.name }}</td><td class="mono">{{ c.value }}</td><td><app-badge [value]="tone(c.source)" [text]="c.source" /></td><td class="nowrap">{{ c.recordedAt | as: 'ago' }}</td><td>@if (canManage) {<button type="button" class="btn small" (click)="act(api.delete('registry/devices/' + x.device.id + '/capabilities/' + c.name), 'Capability removed')">{{ 'Remove' | tr }}</button>}</td></tr>}
              </tbody></table></div>
            </section>
          }
          @case ('relations') {
            <section class="card">
              <div class="card-head"><h2>{{ 'Gateway and parent devices' | tr }}</h2>@if (canManage) {<button type="button" class="btn small" (click)="pickParent()"><app-icon name="plus" [size]="14" />{{ 'Link to a Device' | tr }}</button>}</div>
              <p class="muted">{{ 'A gateway collects the data of this device and runs models for it. It stays a device of its own: results belong to this device, not to the gateway.' | tr }}</p>
              @if (x.parents.length) {
                <div class="table-wrap"><table><thead><tr><th>{{ 'Device' | tr }}</th><th>{{ 'Relationship' | tr }}</th><th>{{ 'Connection' | tr }}</th><th>{{ 'Status' | tr }}</th><th></th></tr></thead><tbody>
                  @for (r of x.parents; track r.relationshipId) {<tr><td><a [routerLink]="['/registry', r.deviceId]">{{ r.name }}</a><small class="mono">{{ r.deviceCode }}</small></td><td>{{ (r.type === 'Gateway' ? 'Gateway of this device' : 'This device is a part of it') | tr }}</td><td>{{ mode(r.integrationMode) | tr }}</td><td><app-badge [value]="r.status" /></td>
                    <td>@if (canManage) {<button type="button" class="btn small" (click)="act(api.delete('registry/devices/' + x.device.id + '/relationships/' + r.relationshipId), 'Link removed')">{{ 'Remove' | tr }}</button>}</td></tr>}
                </tbody></table></div>
              } @else {<p class="muted">{{ (x.device.integrationMode === 'NATIVE_EDGE_AGENT' ? 'This device runs models itself and needs no gateway.' : 'No gateway. A model for this device has nowhere to run until one is linked.') | tr }}</p>}
            </section>
            <section class="card">
              <div class="card-head"><h2>{{ 'Devices behind this one' | tr }}</h2></div>
              @if (x.children.length) {
                <div class="table-wrap"><table><thead><tr><th>{{ 'Device' | tr }}</th><th>{{ 'Relationship' | tr }}</th><th>{{ 'Connection' | tr }}</th><th>{{ 'Status' | tr }}</th></tr></thead><tbody>
                  @for (r of x.children; track r.relationshipId) {<tr><td><a [routerLink]="['/registry', r.deviceId]">{{ r.name }}</a><small class="mono">{{ r.deviceCode }}</small></td><td>{{ (r.type === 'Gateway' ? 'Served by this gateway' : 'Part of this device') | tr }}</td><td>{{ mode(r.integrationMode) | tr }}</td><td><app-badge [value]="r.status" /></td></tr>}
                </tbody></table></div>
              } @else {<p class="muted">{{ 'No device is linked below this one.' | tr }}</p>}
            </section>
          }
          @case ('adapter') {
            <section class="card">
              <div class="card-head"><h2>{{ 'Adapter' | tr }}</h2>@if (x.connection; as c) {<app-badge [value]="c.state === 'Connected' ? 'Online' : c.state === 'Faulted' ? 'Failed' : 'Offline'" [text]="c.state" />}</div>
              <p class="muted">{{ 'The adapter reads this device over its protocol. Passwords and keys are never typed here: the settings name a secret, and the value is given to the platform where it runs.' | tr }}</p>
              <form (ngSubmit)="saveAdapter(x.device)">
                <div class="form-grid">
                  <label class="field"><span>{{ 'Adapter' | tr }}</span><select name="adapterKey" [disabled]="!canManage" [ngModel]="adapterKey()" (ngModelChange)="chooseAdapter($event)">@for (a of included(); track a.key) {<option [value]="a.key">{{ a.name }}</option>}</select><small>{{ adapterText() }}</small></label>
                  <label class="field"><span>{{ 'Read every (seconds)' | tr }}</span><input type="number" name="poll" min="1" max="86400" [disabled]="!canManage" [ngModel]="poll()" (ngModelChange)="poll.set($event)" /></label>
                </div>
                <label class="field"><span>{{ 'Settings (JSON)' | tr }}</span><textarea name="settings" class="mono" rows="12" spellcheck="false" [disabled]="!canManage" [ngModel]="settings()" (ngModelChange)="settings.set($event)"></textarea></label>
                @for (p of problems(); track p.field + p.message) {<p class="tipbox warning"><app-icon name="warning" [size]="16" /><span><strong class="mono">{{ p.field }}</strong> {{ p.message }}</span></p>}
                <label class="check"><input type="checkbox" name="enabled" [disabled]="!canManage" [ngModel]="enabled()" (ngModelChange)="enabled.set($event)" /> {{ 'Read this device continuously' | tr }}</label>
                <label class="check"><input type="checkbox" name="keep" [disabled]="!canManage" [ngModel]="keepPayload()" (ngModelChange)="keepPayload.set($event)" /> {{ 'Keep the original message of each read' | tr }}</label>
                @if (canManage) {<div class="step-foot"><div class="actions"><button type="button" class="btn" [disabled]="busy()" (click)="check()">{{ 'Check Settings' | tr }}</button><button type="button" class="btn" [disabled]="busy()" (click)="test(x.device)">@if (busy()) {<app-icon name="loader" [spin]="true" [size]="14" />}{{ 'Test Connection' | tr }}</button></div><button class="btn primary" [disabled]="busy()">{{ 'Save Connection' | tr }}</button></div>}
              </form>
            </section>
            @if (tested(); as t) {
              <section class="card">
                <div class="card-head"><h2>{{ 'Result of the test' | tr }}</h2><app-badge [value]="t.connected ? 'Success' : 'Failed'" [text]="t.connected ? 'Connected' : 'Not connected'" /></div>
                <p class="muted">{{ 'One read, in' | tr }} {{ t.elapsedMs }} ms. {{ 'Nothing of a test is stored.' | tr }}</p>
                @if (t.error; as e) {<p class="tipbox warning"><app-icon name="warning" [size]="16" /><span><strong>{{ e.message }}</strong> <span class="mono">{{ e.code }}</span><br />{{ 'In the words of the device' | tr }}: <span class="mono">{{ e.originalError }}</span></span></p>}
                @if (t.identity; as i) {<dl class="facts"><dt>{{ 'Manufacturer' | tr }}</dt><dd>{{ i.manufacturer ?? ('Not reported' | tr) }}</dd><dt>{{ 'Model number' | tr }}</dt><dd>{{ i.model ?? ('Not reported' | tr) }}</dd><dt>{{ 'Serial number' | tr }}</dt><dd>{{ i.serialNumber ?? ('Not reported' | tr) }}</dd><dt>{{ 'Firmware' | tr }}</dt><dd>{{ i.firmwareVersion ?? ('Not reported' | tr) }}</dd></dl>}
                @if (t.readings.length) {
                  <div class="table-wrap"><table><thead><tr><th>{{ 'Metric' | tr }}</th><th class="num">{{ 'Value' | tr }}</th><th>{{ 'Quality' | tr }}</th></tr></thead><tbody>
                    @for (r of t.readings; track r.metric) {<tr><td class="mono">{{ r.metric }}</td><td class="num">@if (r.quality === 'Bad') {<span class="muted">{{ 'No value' | tr }}</span>} @else {{{ value(r) }}}</td><td>{{ r.quality }}@if (r.detail) {<small>{{ r.detail }}</small>}</td></tr>}
                  </tbody></table></div>
                } @else if (t.connected) {<p class="muted">{{ 'Connected, but the device delivered no value during the test.' | tr }}</p>}
              </section>
            }
            @if (x.connection; as c) {
              <section class="card">
                <div class="card-head"><h2>{{ 'Connection since it was switched on' | tr }}</h2></div>
                <dl class="facts">
                  <dt>{{ 'Read by' | tr }}</dt><dd>{{ (c.gatewayDeviceId ? 'Its gateway' : 'The platform itself') | tr }}</dd>
                  <dt>{{ 'Connected since' | tr }}</dt><dd>{{ c.connectedSince ? (c.connectedSince | as: 'date') : ('Not connected' | tr) }}</dd>
                  <dt>{{ 'Last reading' | tr }}</dt><dd>{{ c.lastReadingAt ? (c.lastReadingAt | as: 'ago') : ('None yet' | tr) }}</dd>
                  <dt>{{ 'Readings stored' | tr }}</dt><dd>{{ c.readingsPublished }}</dd><dt>{{ 'Failed reads' | tr }}</dt><dd>{{ c.badReadings }}</dd>
                  <dt>{{ 'Reconnects' | tr }}</dt><dd>{{ c.reconnects }}</dd><dt>{{ 'Timeouts' | tr }}</dt><dd>{{ c.timeouts }}</dd><dt>{{ 'Missed readings' | tr }}</dt><dd>{{ c.samplingGaps }}</dd>
                  <dt>{{ 'Last error' | tr }}</dt><dd class="mono">{{ c.lastErrorCode ?? '–' }}</dd>
                </dl>
                <a class="btn small" routerLink="/errors" [queryParams]="{ deviceId: x.device.id }">{{ 'Errors of This Device' | tr }}</a>
              </section>
            }
          }
          @case ('mappings') {
            <section class="card">
              <div class="card-head"><h2>{{ 'From metrics to model inputs' | tr }}</h2>@if (canManage) {<button type="button" class="btn small" (click)="newMapping()"><app-icon name="plus" [size]="14" />{{ 'New Mapping' | tr }}</button>}</div>
              <p class="muted">{{ 'A model takes numbers in a fixed order. A mapping says which metric of this device fills which place, with scaling, unit and limits. Nothing is assumed: without a mapping the model gets no data.' | tr }}</p>
              @if (mappings.data(); as rows) {
                @for (m of rows; track m.id) {
                  <div class="mapping">
                    <div class="mapping-head"><strong>{{ m.modelName }}</strong><span class="mono">{{ m.modelInput }}</span><span class="muted">{{ m.fields.length }} {{ 'values' | tr }} · {{ 'not older than' | tr }} {{ m.maxAgeSeconds }} s</span>
                      @if (canManage) {<div class="actions"><button type="button" class="btn small" (click)="editMapping(m)">{{ 'Edit' | tr }}</button><button type="button" class="btn small" (click)="act(api.delete('registry/devices/' + x.device.id + '/mappings/' + m.id), 'Mapping removed')">{{ 'Remove' | tr }}</button></div>}</div>
                    @for (p of m.problems; track p) {<p class="tipbox warning"><app-icon name="warning" [size]="16" /><span>{{ p }}</span></p>}
                    <div class="chips">@for (f of m.fields; track $index) {<span class="chip mono">{{ $index }}: {{ f.metric }}@if (f.scale !== 1 || f.offset !== 0) { × {{ f.scale }} + {{ f.offset }}}@if (f.unit) { [{{ f.unit }}]}</span>}</div>
                  </div>
                } @empty {<app-empty icon="layers" heading="No mapping" text="A model on a gateway cannot be fed from this device until its metrics are mapped to the model input." />}
              } @else {<app-state [loader]="mappings" />}
            </section>
          }
        }
      </div>

      @if (profile(); as f) {
        <app-dialog heading="Edit Device" (closed)="profile.set(null)">
          <form (ngSubmit)="saveProfile(x.device, f)">
            <label class="field"><span>{{ 'Device Type' | tr }}</span><select name="type" [(ngModel)]="f.deviceTypeId"><option value="">{{ 'Not classified' | tr }}</option>@for (c of categories.data() ?? []; track c.id) {<optgroup [label]="c.name">@for (t of c.types; track t.id) {<option [value]="t.id">{{ t.name }}</option>}</optgroup>}</select></label>
            <label class="field"><span>{{ 'Manufacturer' | tr }}</span><select name="maker" [(ngModel)]="f.manufacturerId"><option value="">{{ 'Not entered' | tr }}</option>@for (m of manufacturers.data() ?? []; track m.id) {<option [value]="m.id">{{ m.name }}</option>}</select></label>
            <div class="form-grid">
              <label class="field"><span>{{ 'Model number' | tr }}</span><input name="model" maxlength="128" [(ngModel)]="f.modelNumber" /></label>
              <label class="field"><span>{{ 'Serial number' | tr }}</span><input name="serial" maxlength="128" [(ngModel)]="f.serialNumber" /></label>
              <label class="field"><span>{{ 'Firmware' | tr }}</span><input name="firmware" maxlength="64" [(ngModel)]="f.firmwareVersion" /></label>
              <label class="field"><span>{{ 'Connection type' | tr }}</span><input name="connection" maxlength="48" placeholder="Ethernet" [(ngModel)]="f.connectionType" /></label>
            </div>
            <label class="field"><span>{{ 'Protocols' | tr }}</span><input name="protocols" placeholder="Modbus TCP, MQTT" [(ngModel)]="f.protocols" /><small>{{ 'Separated by commas.' | tr }}</small></label>
            <footer><button type="button" class="btn" (click)="profile.set(null)">{{ 'Cancel' | tr }}</button><button class="btn primary">{{ 'Save Device' | tr }}</button></footer>
          </form>
        </app-dialog>
      }
      @if (capability(); as c) {
        <app-dialog heading="Enter a Capability" (closed)="capability.set(null)">
          <form (ngSubmit)="act(api.put('registry/devices/' + x.device.id + '/capabilities', c), 'Capability saved')">
            <label class="field"><span>{{ 'Capability' | tr }}</span><input name="name" class="mono" required maxlength="64" list="capability-names" [(ngModel)]="c.name" /><datalist id="capability-names">@for (k of known; track k.name) {<option [value]="k.name">{{ k.label }}</option>}</datalist></label>
            <label class="field"><span>{{ 'Value' | tr }}</span><input name="value" required maxlength="1024" [(ngModel)]="c.value" /></label>
            <label class="field"><span>{{ 'Origin' | tr }}</span><select name="source" [(ngModel)]="c.source"><option value="Administrator">{{ 'Administrator: I have checked it' | tr }}</option><option value="Manufacturer">{{ 'Manufacturer: from the data sheet' | tr }}</option><option value="Unverified">{{ 'Unverified: not checked by anyone' | tr }}</option></select><small>{{ 'Discovered values are written by discovery only.' | tr }}</small></label>
            <footer><button type="button" class="btn" (click)="capability.set(null)">{{ 'Cancel' | tr }}</button><button class="btn primary" [disabled]="!c.name || !c.value">{{ 'Save Capability' | tr }}</button></footer>
          </form>
        </app-dialog>
      }
      @if (parent(); as p) {
        <app-dialog heading="Link to a Device" (closed)="parent.set(null)">
          <form (ngSubmit)="act(api.post('registry/devices/' + x.device.id + '/relationships', { parentDeviceId: p.parentDeviceId, type: p.type, notes: null }), 'Devices linked')">
            <label class="field"><span>{{ 'Relationship' | tr }}</span><select name="type" [(ngModel)]="p.type"><option value="Gateway">{{ 'Gateway: it reads this device and runs models for it' | tr }}</option><option value="PartOf">{{ 'Part of: this device is a part of the other' | tr }}</option></select></label>
            <label class="field"><span>{{ 'Device' | tr }}</span><select name="parent" required [(ngModel)]="p.parentDeviceId"><option value="">{{ 'Choose a device' | tr }}</option>@for (d of candidates(p.type, x.device.id); track d.id) {<option [value]="d.id">{{ d.name }} ({{ d.deviceCode }})</option>}</select>@if (p.type === 'Gateway') {<small>{{ 'Only devices that run the agent can be a gateway.' | tr }}</small>}</label>
            <footer><button type="button" class="btn" (click)="parent.set(null)">{{ 'Cancel' | tr }}</button><button class="btn primary" [disabled]="!p.parentDeviceId">{{ 'Link Devices' | tr }}</button></footer>
          </form>
        </app-dialog>
      }
      @if (membership(); as m) {
        <app-dialog heading="Add to Project" (closed)="membership.set(null)">
          <form (ngSubmit)="act(api.post('projects/' + m.projectId + '/devices', { deviceId: x.device.id, site: m.site || null, location: m.location || null }), 'Added to the project')">
            <label class="field"><span>{{ 'Project' | tr }}</span><select name="project" required [(ngModel)]="m.projectId"><option value="">{{ 'Choose a project' | tr }}</option>@for (p of projects.data() ?? []; track p.id) {<option [value]="p.id">{{ p.name }}</option>}</select></label>
            <div class="form-grid"><label class="field"><span>{{ 'Site' | tr }}</span><input name="site" maxlength="128" [(ngModel)]="m.site" /></label><label class="field"><span>{{ 'Location' | tr }}</span><input name="location" maxlength="256" [(ngModel)]="m.location" /></label></div>
            <footer><button type="button" class="btn" (click)="membership.set(null)">{{ 'Cancel' | tr }}</button><button class="btn primary" [disabled]="!m.projectId">{{ 'Add to Project' | tr }}</button></footer>
          </form>
        </app-dialog>
      }
      @if (mapping(); as m) {
        <app-dialog heading="Mapping to a Model Input" [wide]="true" (closed)="mapping.set(null)">
          <form (ngSubmit)="saveMapping(x.device, m)">
            <div class="form-grid">
              <label class="field"><span>{{ 'Model' | tr }}</span><select name="model" required [(ngModel)]="m.modelId"><option value="">{{ 'Choose a model' | tr }}</option>@for (o of models.data()?.items ?? []; track o.id) {<option [value]="o.id">{{ o.name }}</option>}</select></label>
              <label class="field"><span>{{ 'Model input' | tr }}</span><input name="input" class="mono" required maxlength="128" placeholder="input" [(ngModel)]="m.modelInput" /><small>{{ 'The name of the input, as the model inspection shows it.' | tr }}</small></label>
            </div>
            <label class="field"><span>{{ 'Values, in the order of the model input' | tr }}</span><textarea name="fields" class="mono" rows="9" spellcheck="false" [(ngModel)]="m.fields"></textarea><small>{{ 'One line per value: metric, scale, offset, unit. Example: temperature, 0.1, 0, C' | tr }}</small></label>
            @if (metricNames(x.capabilities); as names) {<p class="muted">{{ 'Metrics this device delivered at the last discovery' | tr }}: <span class="mono">{{ names }}</span></p>}
            <label class="field"><span>{{ 'Do not use a value older than (seconds)' | tr }}</span><input type="number" name="age" min="1" max="86400" [(ngModel)]="m.maxAgeSeconds" /></label>
            <footer><button type="button" class="btn" (click)="mapping.set(null)">{{ 'Cancel' | tr }}</button><button class="btn primary" [disabled]="!m.modelId || !m.modelInput || !m.fields.trim()">{{ 'Save Mapping' | tr }}</button></footer>
          </form>
        </app-dialog>
      }
    } @else {
      <section class="card"><app-state [loader]="detail" /></section>
    }
  `,
  styles: [REGISTRY_STYLES, `
    .mapping { margin-top: 14px; padding-top: 14px; border-top: 1px solid var(--line); display: grid; gap: 10px; }
    .mapping-head { display: flex; flex-wrap: wrap; align-items: center; gap: 10px; }
    .mapping-head .actions { margin-left: auto; }
  `],
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class RegistryDetail {
  readonly id = input.required<string>();
  /** Tab to open, from the address: the registration sends people straight to the connection. */
  readonly tab = input<string>();
  readonly auth = inject(AuthService);
  readonly api = inject(ApiClient);
  private readonly feedback = inject(Feedback);
  private readonly crumbs = inject(Crumbs);
  readonly canManage = this.auth.can('devices.manage');
  readonly known = KNOWN_CAPABILITIES;
  readonly view = signal('overview');
  readonly error = signal('');
  readonly busy = signal(false);
  readonly notes = signal<string[]>([]);

  readonly detail = new Loader(() => this.api.get<RegistryDeviceDetailDto>(`registry/devices/${this.id()}`));
  readonly health = new Loader(() => this.api.get<DeviceHealthViewDto>(`registry/devices/${this.id()}/health`));
  readonly mappings = new Loader(() => this.api.get<InputMappingDto[]>(`registry/devices/${this.id()}/mappings`));
  readonly catalogue = new Loader(() => this.api.get<AdapterCatalogueDto>('integration/adapters')).load();
  readonly categories = new Loader(() => this.api.get<DeviceCategoryDto[]>('registry/categories'));
  readonly manufacturers = new Loader(() => this.api.get<ManufacturerDto[]>('registry/manufacturers'));
  readonly projects = new Loader(() => this.api.get<ProjectDto[]>('projects'));
  readonly devices = new Loader(() => this.api.get<Page<RegistryDeviceDto>>('registry/devices', { pageSize: 200 }));
  readonly models = new Loader(() => this.api.get<Page<ModelDto>>('models', { pageSize: 200 }));

  readonly profile = signal<Profile | null>(null);
  readonly capability = signal<{ name: string; value: string; source: string } | null>(null);
  readonly parent = signal<{ parentDeviceId: string; type: 'Gateway' | 'PartOf' } | null>(null);
  readonly membership = signal<{ projectId: string; site: string; location: string } | null>(null);
  readonly mapping = signal<{ modelId: string; modelInput: string; fields: string; maxAgeSeconds: number } | null>(null);

  // adapter form
  readonly adapterKey = signal('modbus-tcp');
  readonly problems = signal<ConfigurationProblemDto[]>([]);
  readonly tested = signal<ConnectionTestDto | null>(null);
  readonly settings = signal('');
  readonly poll = signal(10);
  readonly enabled = signal(false);
  readonly keepPayload = signal(false);
  readonly included = computed(() => (this.catalogue.data()?.entries ?? []).filter((e) => e.adapter).map((e) => e.adapter!));
  readonly adapterText = computed(() => this.included().find((a) => a.key === this.adapterKey())?.description ?? '');

  mode = modeLabel;
  execution = executionLabel;
  data = dataLabel;
  value = readingValue;

  constructor() {
    effect(() => this.crumbs.set(this.detail.data()?.device.name));
    effect(() => {
      this.id();
      untracked(() => {
        this.view.set(VIEWS.some((v) => v.value === this.tab()) ? this.tab()! : 'overview');
        this.tested.set(null);
        this.notes.set([]);
        this.detail.data.set(undefined);
        this.detail.load();
        this.loadAdapter();
      });
    });
    effect(() => {
      const view = this.view();
      untracked(() => {
        if (view === 'health') this.health.load();
        if (view === 'mappings') this.mappings.load();
      });
    });
  }

  /** A device with the agent reports itself: it has no adapter and no mapping. */
  views(d: RegistryDeviceDto) {
    return d.integrationMode === 'NATIVE_EDGE_AGENT' ? VIEWS.filter((v) => v.value !== 'adapter' && v.value !== 'mappings') : VIEWS;
  }

  label = (name: string): string => name.replace(/_/g, ' ').replace(/^./, (c) => c.toUpperCase());
  find = (all: CapabilityDto[], name: string): CapabilityDto | undefined => all.find((c) => c.name === name);
  others = (all: CapabilityDto[]): CapabilityDto[] => all.filter((c) => !KNOWN_CAPABILITIES.some((k) => k.name === c.name));
  tone = (source: string): string => ({ Discovered: 'Verified', Administrator: 'Approved', Manufacturer: 'Warning', Unverified: 'Deprecated' })[source] ?? 'Deprecated';
  metricNames = (all: CapabilityDto[]): string => all.find((c) => c.name === 'metrics')?.value.replace(/,/g, ', ') ?? '';

  candidates(type: string, self: string): RegistryDeviceDto[] {
    return (this.devices.data()?.items ?? []).filter((d) => d.id !== self && (type !== 'Gateway' || d.integrationMode === 'NATIVE_EDGE_AGENT'));
  }

  editProfile(x: RegistryDeviceDetailDto): void {
    this.categories.load();
    this.manufacturers.load();
    const d = x.device;
    this.profile.set({ deviceTypeId: d.deviceTypeId ?? '', manufacturerId: d.manufacturerId ?? '', modelNumber: d.modelNumber ?? '', serialNumber: d.serialNumber ?? '', firmwareVersion: d.firmwareVersion ?? '', connectionType: d.connectionType ?? '', protocols: x.protocols.join(', ') });
  }

  saveProfile(d: RegistryDeviceDto, f: Profile): void {
    this.act(this.api.put(`registry/devices/${d.id}/profile`, {
      deviceTypeId: f.deviceTypeId || null, manufacturerId: f.manufacturerId || null, modelNumber: f.modelNumber || null, serialNumber: f.serialNumber || null, firmwareVersion: f.firmwareVersion || null,
      connectionType: f.connectionType || null, protocols: f.protocols.split(',').map((p) => p.trim()).filter(Boolean),
    }), 'Device saved');
  }

  pickParent(): void {
    this.devices.load();
    this.parent.set({ parentDeviceId: '', type: 'Gateway' });
  }

  pickProject(): void {
    this.projects.load();
    this.membership.set({ projectId: '', site: '', location: '' });
  }

  discover(d: RegistryDeviceDto): void {
    this.busy.set(true);
    this.api.post<DiscoveryResultDto>(`registry/devices/${d.id}/discover`).subscribe({
      next: (result) => {
        this.busy.set(false);
        this.notes.set(result.notes);
        this.feedback.done('Discovery finished');
        this.detail.load();
      },
      error: (e: unknown) => this.fail(e),
    });
  }

  // ------------------------------------------------------------------ adapter

  private loadAdapter(): void {
    this.api.get<AdapterConfigurationDto | null>(`registry/devices/${this.id()}/adapter`).subscribe({
      next: (c) => {
        if (c) {
          this.adapterKey.set(c.adapterKey);
          this.settings.set(JSON.stringify(c.settings, null, 2));
          this.poll.set(c.pollIntervalSeconds);
          this.enabled.set(c.enabled);
          this.keepPayload.set(c.keepOriginalPayload);
          this.problems.set(c.problems);
        } else {
          this.adapterKey.set('modbus-tcp');
          this.settings.set(JSON.stringify(ADAPTER_EXAMPLES['modbus-tcp'], null, 2));
          this.poll.set(10);
          this.enabled.set(false);
          this.keepPayload.set(false);
          this.problems.set([]);
        }
      },
      error: () => undefined,
    });
  }

  chooseAdapter(key: string): void {
    this.adapterKey.set(key);
    this.settings.set(JSON.stringify(ADAPTER_EXAMPLES[key] ?? {}, null, 2));
    this.problems.set([]);
  }

  private parsed(): unknown | undefined {
    try {
      this.error.set('');
      return JSON.parse(this.settings());
    } catch {
      this.error.set('The settings are not valid JSON.');
      return undefined;
    }
  }

  check(): void {
    const settings = this.parsed();
    if (settings === undefined) return;
    this.api.post<{ valid: boolean; problems: ConfigurationProblemDto[] }>('integration/validate', { adapterKey: this.adapterKey(), settings }).subscribe({
      next: (r) => {
        this.problems.set(r.problems);
        if (r.valid) this.feedback.done('The settings are complete');
      },
      error: (e: unknown) => this.fail(e),
    });
  }

  test(d: RegistryDeviceDto): void {
    const settings = this.parsed();
    if (settings === undefined) return;
    this.busy.set(true);
    this.tested.set(null);
    this.api.post<ConnectionTestDto>(`registry/devices/${d.id}/adapter/test`, { adapterKey: this.adapterKey(), settings }).subscribe({
      next: (r) => {
        this.busy.set(false);
        this.tested.set(r);
      },
      error: (e: unknown) => this.fail(e),
    });
  }

  saveAdapter(d: RegistryDeviceDto): void {
    const settings = this.parsed();
    if (settings === undefined) return;
    this.api.put<AdapterConfigurationDto>(`registry/devices/${d.id}/adapter`, { adapterKey: this.adapterKey(), settings, pollIntervalSeconds: this.poll(), enabled: this.enabled(), keepOriginalPayload: this.keepPayload() }).subscribe({
      next: (c) => {
        this.problems.set(c.problems);
        this.feedback.done(c.enabled ? 'Connection saved. The device is being read.' : 'Connection saved');
        this.detail.load();
      },
      error: (e: unknown) => this.fail(e),
    });
  }

  // ------------------------------------------------------------------ mappings

  newMapping(): void {
    this.models.load();
    this.mapping.set({ modelId: '', modelInput: 'input', fields: '', maxAgeSeconds: 60 });
  }

  editMapping(m: InputMappingDto): void {
    this.models.load();
    this.mapping.set({ modelId: m.modelId, modelInput: m.modelInput, maxAgeSeconds: m.maxAgeSeconds, fields: m.fields.map((f) => [f.metric, f.scale, f.offset, f.unit ?? ''].join(', ').replace(/, $/, '')).join('\n') });
  }

  saveMapping(d: RegistryDeviceDto, m: { modelId: string; modelInput: string; fields: string; maxAgeSeconds: number }): void {
    const fields = parseFields(m.fields);
    if (typeof fields === 'string') {
      this.error.set(fields);
      this.mapping.set(null);
      return;
    }
    this.api.put<InputMappingDto>(`registry/devices/${d.id}/mappings`, { modelId: m.modelId, modelInput: m.modelInput.trim(), fields, maxAgeSeconds: m.maxAgeSeconds }).subscribe({
      next: (saved) => {
        this.mapping.set(null);
        this.error.set('');
        this.feedback.done(saved.problems.length ? 'Mapping saved. It does not fit the model yet.' : 'Mapping saved');
        this.mappings.load();
      },
      error: (e: unknown) => this.fail(e),
    });
  }

  // ------------------------------------------------------------------ shared

  act(request: ReturnType<ApiClient['post']>, message: string): void {
    request.subscribe({
      next: () => {
        this.profile.set(null);
        this.capability.set(null);
        this.parent.set(null);
        this.membership.set(null);
        this.error.set('');
        this.feedback.done(message);
        this.detail.load();
        if (this.view() === 'mappings') this.mappings.load();
      },
      error: (e: unknown) => this.fail(e),
    });
  }

  private fail(e: unknown): void {
    this.busy.set(false);
    this.profile.set(null);
    this.capability.set(null);
    this.parent.set(null);
    this.membership.set(null);
    this.error.set(errorMessage(e));
  }
}
