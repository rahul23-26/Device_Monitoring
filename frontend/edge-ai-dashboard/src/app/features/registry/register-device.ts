import { ChangeDetectionStrategy, Component, computed, inject, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { Router, RouterLink } from '@angular/router';
import { ApiClient, Page, errorMessage } from '../../core/api-client';
import { Loader } from '../../core/loader';
import { DeviceCategoryDto, DeviceTypeDto, IntegrationMode, MODES, ManufacturerDto, ProjectDto, RegistryDeviceDetailDto, RegistryDeviceDto, modeLabel } from '../../core/registry.models';
import { Feedback } from '../../shared/dialogs';
import { LIST_UI } from '../../shared/ui';
import { Stepper } from '../../shared/widgets';
import { REGISTRY_STYLES } from './registry-styles';

const STEPS = ['Kind of Device', 'Identity', 'Project and Gateway', 'Check and Register'];

/** Registers a device that cannot run the agent: a PLC, a sensor, a terminal. Devices with the agent register themselves and are sent to the other page. */
@Component({
  selector: 'app-register-device',
  imports: [LIST_UI, Stepper, FormsModule, RouterLink],
  template: `
    <app-page-header heading="Register Device" text="Enter a device that cannot run the agent. It is read over its protocol, and a gateway runs models for it.">
      <a class="btn" routerLink="/registry"><app-icon name="arrow-left" [size]="15" />{{ 'Device Registry' | tr }}</a>
    </app-page-header>
    @if (categories.data(); as all) {
      <div class="card">
        <app-stepper [steps]="steps" [current]="step()" [locked]="true" />
        @if (error()) {<div class="form-error" role="alert"><app-icon name="alert-circle" />{{ error() }}</div>}
        @switch (step()) {
          @case (0) {
            <h2>{{ 'How is the device reached?' | tr }}</h2>
            <div class="choices">
              @for (m of modes; track m.value) {
                <button type="button" class="choice" [attr.aria-pressed]="mode() === m.value" (click)="mode.set(m.value)"><strong>{{ m.label | tr }}</strong><small>{{ m.text | tr }}</small></button>
              }
            </div>
            @if (mode() === 'NATIVE_EDGE_AGENT') {
              <p class="tipbox"><app-icon name="info" [size]="16" /><span>{{ 'A device that runs the agent registers itself with an access key. It is not entered here.' | tr }} <a routerLink="/devices/add">{{ 'Add Device' | tr }}</a></span></p>
            } @else {
              <div class="form-grid">
                <label class="field"><span>{{ 'Category' | tr }}</span><select name="category" [ngModel]="categoryId()" (ngModelChange)="chooseCategory($event)"><option value="">{{ 'Choose a category' | tr }}</option>@for (c of active(all); track c.id) {<option [value]="c.id">{{ c.name }}</option>}</select></label>
                <label class="field"><span>{{ 'Device Type' | tr }}</span><select name="type" [disabled]="!categoryId()" [ngModel]="typeId()" (ngModelChange)="chooseType($event)"><option value="">{{ 'Choose a device type' | tr }}</option>@for (t of types(); track t.id) {<option [value]="t.id">{{ t.name }}</option>}</select>
                  @if (categoryId() && !types().length) {<small>{{ 'This category has no device type yet. Add one under Categories & Types.' | tr }}</small>}</label>
              </div>
              @if (type(); as t) {@if (t.defaultIntegrationMode !== mode()) {<p class="tipbox warning"><app-icon name="warning" [size]="16" /><span>{{ 'Devices of this type are usually reached as' | tr }}: <strong>{{ label(t.defaultIntegrationMode) | tr }}</strong>. {{ 'Keep your choice only if this device is different.' | tr }}</span></p>}}
            }
            <div class="step-foot"><span></span><button type="button" class="btn primary" [disabled]="mode() === 'NATIVE_EDGE_AGENT' || !typeId()" (click)="step.set(1)">{{ 'Continue' | tr }}</button></div>
          }
          @case (1) {
            <h2>{{ 'Which device is it?' | tr }}</h2>
            <div class="form-grid">
              <label class="field"><span>{{ 'Device code' | tr }}</span><input name="code" class="mono" required maxlength="64" pattern="[A-Za-z0-9._-]+" placeholder="PLC-LINE1-01" [ngModel]="code()" (ngModelChange)="code.set($event)" /><small>{{ 'Letters, digits, dots, dashes and underscores. It cannot be changed later.' | tr }}</small></label>
              <label class="field"><span>{{ 'Name' | tr }}</span><input name="name" required maxlength="128" [ngModel]="name()" (ngModelChange)="name.set($event)" /></label>
              <label class="field"><span>{{ 'Manufacturer' | tr }}</span><select name="maker" [ngModel]="manufacturerId()" (ngModelChange)="manufacturerId.set($event)"><option value="">{{ 'Not entered' | tr }}</option>@for (m of manufacturers.data() ?? []; track m.id) {<option [value]="m.id">{{ m.name }}</option>}</select></label>
              <label class="field"><span>{{ 'Model number' | tr }}</span><input name="model" maxlength="128" [ngModel]="modelNumber()" (ngModelChange)="modelNumber.set($event)" /></label>
              <label class="field"><span>{{ 'Serial number' | tr }}</span><input name="serial" maxlength="128" [ngModel]="serialNumber()" (ngModelChange)="serialNumber.set($event)" /></label>
              <label class="field"><span>{{ 'Firmware' | tr }}</span><input name="firmware" maxlength="64" [ngModel]="firmware()" (ngModelChange)="firmware.set($event)" /></label>
              <label class="field"><span>{{ 'Connection type' | tr }}</span><input name="connection" maxlength="48" placeholder="Ethernet" list="connection-types" [ngModel]="connectionType()" (ngModelChange)="connectionType.set($event)" /><datalist id="connection-types"><option value="Ethernet"></option><option value="Wi-Fi"></option><option value="RS-485"></option><option value="RS-232"></option><option value="Cellular"></option><option value="LoRaWAN"></option><option value="Bluetooth"></option></datalist></label>
              <label class="field"><span>{{ 'Protocols' | tr }}</span><input name="protocols" placeholder="Modbus TCP" [ngModel]="protocols()" (ngModelChange)="protocols.set($event)" /><small>{{ 'Separated by commas.' | tr }}</small></label>
              <label class="field"><span>{{ 'Location' | tr }}</span><input name="location" maxlength="256" [ngModel]="location()" (ngModelChange)="location.set($event)" /></label>
            </div>
            <p class="muted">{{ 'Leave empty what you do not know. An empty field is shown as "Not entered", never as a guessed value.' | tr }}</p>
            <div class="step-foot"><button type="button" class="btn" (click)="step.set(0)">{{ 'Back' | tr }}</button><button type="button" class="btn primary" [disabled]="!identityValid()" (click)="step.set(2)">{{ 'Continue' | tr }}</button></div>
          }
          @case (2) {
            <h2>{{ 'Where does it belong, and what runs models for it?' | tr }}</h2>
            <div class="form-grid">
              <label class="field"><span>{{ 'Project' | tr }}</span><select name="project" [ngModel]="projectId()" (ngModelChange)="projectId.set($event)"><option value="">{{ 'No project' | tr }}</option>@for (p of projects.data() ?? []; track p.id) {@if (p.isActive) {<option [value]="p.id">{{ p.name }}</option>}}</select><small>{{ 'More projects can be added on the page of the device.' | tr }}</small></label>
              <label class="field"><span>{{ 'Gateway' | tr }}</span><select name="gateway" [ngModel]="gatewayId()" (ngModelChange)="gatewayId.set($event)"><option value="">{{ 'No gateway yet' | tr }}</option>@for (g of gateways.data()?.items ?? []; track g.id) {<option [value]="g.id">{{ g.name }} ({{ g.deviceCode }})</option>}</select><small>{{ 'Only devices that run the agent can be a gateway.' | tr }}</small></label>
            </div>
            @if (!gatewayId()) {<p class="tipbox warning"><app-icon name="warning" [size]="16" /><span>{{ 'Without a gateway the device can be read and monitored, but no model can run for it. A model check will answer "Incompatible" until a gateway is linked.' | tr }}</span></p>}
            <div class="step-foot"><button type="button" class="btn" (click)="step.set(1)">{{ 'Back' | tr }}</button><button type="button" class="btn primary" (click)="step.set(3)">{{ 'Continue' | tr }}</button></div>
          }
          @case (3) {
            <h2>{{ 'Check and register' | tr }}</h2>
            <dl class="facts">
              <dt>{{ 'Device' | tr }}</dt><dd><strong>{{ name() }}</strong> <span class="mono">{{ code() }}</span></dd>
              <dt>{{ 'Device Type' | tr }}</dt><dd>{{ type()?.name }}</dd>
              <dt>{{ 'Connection' | tr }}</dt><dd><span class="chip">{{ label(mode()) | tr }}</span></dd>
              <dt>{{ 'Model runs' | tr }}</dt><dd>{{ (gatewayId() ? 'Gateway execution' : 'No execution path') | tr }}@if (gateway(); as g) { · {{ g.name }}}</dd>
              <dt>{{ 'Protocols' | tr }}</dt><dd>{{ protocols() || ('None entered' | tr) }}</dd>
              <dt>{{ 'Project' | tr }}</dt><dd>{{ project()?.name ?? ('No project' | tr) }}</dd>
            </dl>
            <p class="tipbox"><app-icon name="info" [size]="16" /><span>{{ 'After registering, the device is offline and its health is not known. Both change when its connection is set up and the first reading arrives.' | tr }}</span></p>
            <div class="step-foot"><button type="button" class="btn" [disabled]="saving()" (click)="step.set(2)">{{ 'Back' | tr }}</button><button type="button" class="btn primary" [disabled]="saving()" (click)="register()">@if (saving()) {<app-icon name="loader" [spin]="true" [size]="15" />}{{ 'Register Device' | tr }}</button></div>
          }
        }
      </div>
    } @else {
      <div class="card"><app-state [loader]="categories" /></div>
    }
  `,
  styles: [REGISTRY_STYLES, `h2 { font-size: var(--t-card); margin: 20px 0 14px; } .facts { margin-bottom: 16px; }`],
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class RegisterDevice {
  private readonly api = inject(ApiClient);
  private readonly router = inject(Router);
  private readonly feedback = inject(Feedback);
  readonly steps = STEPS;
  readonly modes = MODES;
  readonly label = modeLabel;
  readonly step = signal(0);
  readonly error = signal('');
  readonly saving = signal(false);

  readonly categories = new Loader(() => this.api.get<DeviceCategoryDto[]>('registry/categories')).load();
  readonly manufacturers = new Loader(() => this.api.get<ManufacturerDto[]>('registry/manufacturers')).load();
  readonly projects = new Loader(() => this.api.get<ProjectDto[]>('projects')).load();
  readonly gateways = new Loader(() => this.api.get<Page<RegistryDeviceDto>>('registry/devices', { integrationMode: 'NATIVE_EDGE_AGENT', pageSize: 200 })).load();

  readonly mode = signal<IntegrationMode>('PROTOCOL_CONNECTED_DEVICE');
  readonly categoryId = signal('');
  readonly typeId = signal('');
  readonly code = signal('');
  readonly name = signal('');
  readonly manufacturerId = signal('');
  readonly modelNumber = signal('');
  readonly serialNumber = signal('');
  readonly firmware = signal('');
  readonly connectionType = signal('');
  readonly protocols = signal('');
  readonly location = signal('');
  readonly projectId = signal('');
  readonly gatewayId = signal('');

  readonly types = computed<DeviceTypeDto[]>(() => (this.categories.data() ?? []).find((c) => c.id === this.categoryId())?.types.filter((t) => t.isActive) ?? []);
  readonly type = computed(() => this.types().find((t) => t.id === this.typeId()));
  readonly project = computed(() => (this.projects.data() ?? []).find((p) => p.id === this.projectId()));
  readonly gateway = computed(() => (this.gateways.data()?.items ?? []).find((g) => g.id === this.gatewayId()));
  readonly identityValid = computed(() => /^[A-Za-z0-9._-]{1,64}$/.test(this.code().trim()) && this.name().trim().length > 0);

  active = (all: DeviceCategoryDto[]): DeviceCategoryDto[] => all.filter((c) => c.isActive);

  chooseCategory(id: string): void {
    this.categoryId.set(id);
    this.typeId.set('');
  }

  /** The type knows how its devices are usually reached; a type of agent devices does not change the choice made here. */
  chooseType(id: string): void {
    this.typeId.set(id);
    const usual = this.type()?.defaultIntegrationMode;
    if (usual && usual !== 'NATIVE_EDGE_AGENT') this.mode.set(usual);
  }

  register(): void {
    this.saving.set(true);
    this.error.set('');
    const text = (value: string) => value.trim() || null;
    this.api.post<RegistryDeviceDetailDto>('registry/devices', {
      deviceCode: this.code().trim(), name: this.name().trim(), deviceTypeId: this.typeId(), integrationMode: this.mode(), manufacturerId: this.manufacturerId() || null,
      modelNumber: text(this.modelNumber()), serialNumber: text(this.serialNumber()), firmwareVersion: text(this.firmware()), connectionType: text(this.connectionType()), location: text(this.location()),
      projectId: this.projectId() || null, gatewayDeviceId: this.gatewayId() || null, protocols: this.protocols().split(',').map((p) => p.trim()).filter(Boolean),
    }).subscribe({
      next: (created) => {
        this.feedback.done('Device registered. Set up its connection next.');
        void this.router.navigate(['/registry', created.device.id], { queryParams: { tab: 'adapter' } });
      },
      error: (e: unknown) => {
        this.saving.set(false);
        this.error.set(errorMessage(e));
      },
    });
  }
}
