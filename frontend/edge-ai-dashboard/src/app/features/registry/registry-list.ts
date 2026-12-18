import { ChangeDetectionStrategy, Component, computed, effect, inject, input, untracked } from '@angular/core';
import { Router, RouterLink } from '@angular/router';
import { forkJoin, map } from 'rxjs';
import { ApiClient, Page } from '../../core/api-client';
import { AuthService } from '../../core/auth.service';
import { ListLoader, Loader } from '../../core/loader';
import { DeviceCategoryDto, MODES, ProjectDto, RegistryDeviceDto, dataLabel, executionLabel, modeLabel } from '../../core/registry.models';
import { SectionTabs } from '../../layout/section-tabs';
import { Kpi, LIST_UI } from '../../shared/ui';

/** Every device of every kind: with or without the agent, how it is reached, where a model for it would run, and its health as far as it is known. */
@Component({
  selector: 'app-registry-list',
  imports: [LIST_UI, Kpi, RouterLink, SectionTabs],
  template: `
    <app-page-header heading="Device Registry" text="Every device of every kind: how it is reached, where a model for it would run, and what is known about its health.">
      @if (auth.can('devices.manage')) {<a class="btn primary" routerLink="/registry/register"><app-icon name="plus" [size]="16" />{{ 'Register Device' | tr }}</a>}
    </app-page-header>
    <app-section-tabs of="/registry" />
    <div class="stack">
      @if (counts.data(); as c) {
        <div class="kpis">
          <app-kpi label="Registered Devices" icon="cpu" [value]="c.total" note="Of every kind" />
          <app-kpi label="Edge agent" icon="box" [value]="c.agent" note="Direct execution" tone="good" />
          <app-kpi label="Protocol-connected device" icon="link" [value]="c.protocol" note="Read over an industrial protocol" tone="info" />
          <app-kpi label="External adapter" icon="radio" [value]="c.external" note="Read through its own interface" tone="info" />
        </div>
      }
      <section class="card">
        <app-toolbar [list]="list" placeholder="Search by name, code or serial number">
          <app-filter [list]="list" name="integrationMode" label="Connection" [options]="modes" />
          <app-filter [list]="list" name="categoryId" label="Category" [options]="categoryOptions()" />
          <app-filter [list]="list" name="deviceTypeId" label="Device Type" [options]="typeOptions()" />
          <app-filter [list]="list" name="projectId" label="Project" [options]="projectOptions()" />
        </app-toolbar>
        @if (list.data()) {
          @if (list.total() > 0) {
            <div class="table-wrap">
              <table>
                <thead><tr><th>{{ 'Device' | tr }}</th><th>{{ 'Kind' | tr }}</th><th>{{ 'Connection' | tr }}</th><th>{{ 'Model runs' | tr }}</th><th>{{ 'Status' | tr }}</th><th>{{ 'Health' | tr }}</th><th>{{ 'Data' | tr }}</th><th>{{ 'Last communication' | tr }}</th></tr></thead>
                <tbody>
                  @for (d of list.items(); track d.id) {
                    <tr class="go" (click)="open($event, d)">
                      <td><a [routerLink]="['/registry', d.id]">{{ d.name }}</a><small class="mono">{{ d.deviceCode }}@if (d.serialNumber) { · {{ d.serialNumber }}}</small></td>
                      <td>@if (d.deviceType) {{{ d.deviceType }}<small>{{ d.category }}</small>} @else {<span class="muted">{{ 'Not classified' | tr }}</span>}</td>
                      <td><span class="chip">{{ mode(d.integrationMode) | tr }}</span>@if (d.connectionType) {<small>{{ d.connectionType }}</small>}</td>
                      <td>{{ execution(d) | tr }}@if (d.gatewayName) {<small>{{ 'via' | tr }} {{ d.gatewayName }}</small>} @else if (d.childCount) {<small>{{ d.childCount }} {{ (d.childCount === 1 ? 'device behind it' : 'devices behind it') | tr }}</small>}</td>
                      <td><app-badge [value]="d.status" /></td>
                      <td>@if (d.health === 'Unknown') {<span class="muted" [appTip]="'Nothing has reported the state of this device yet.' | tr">{{ 'Not known' | tr }}</span>} @else {<app-badge [value]="d.health" />}</td>
                      <td>{{ data(d) | tr }}</td>
                      <td class="nowrap">@if (d.lastCommunicationAt) {{{ d.lastCommunicationAt | as: 'ago' }}} @else {<span class="muted">{{ 'Never' | tr }}</span>}</td>
                    </tr>
                  }
                </tbody>
              </table>
            </div>
            <app-pager [list]="list" />
          } @else if (list.filtered()) {
            <app-empty icon="search" heading="No device matches" text="Change the search or clear the filters." />
          } @else {
            <app-empty icon="cpu" heading="No devices registered" text="Devices with the agent register themselves. Register a PLC, a sensor or a terminal here.">
              @if (auth.can('devices.manage')) {<a class="btn primary" routerLink="/registry/register">{{ 'Register Device' | tr }}</a>}
            </app-empty>
          }
        } @else {
          <app-state [loader]="list" />
        }
      </section>
    </div>
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class RegistryList {
  readonly auth = inject(AuthService);
  private readonly api = inject(ApiClient);
  private readonly router = inject(Router);
  readonly modes = MODES.map((m) => ({ value: m.value, label: m.label }));
  readonly list = new ListLoader<RegistryDeviceDto>('registry/devices').load().every(10);
  readonly counts = new Loader(() => {
    const count = (query: Record<string, string>) => this.api.get<Page<unknown>>('registry/devices', { ...query, pageSize: 1 }).pipe(map((p) => p.totalCount));
    return forkJoin({ total: count({}), agent: count({ integrationMode: 'NATIVE_EDGE_AGENT' }), protocol: count({ integrationMode: 'PROTOCOL_CONNECTED_DEVICE' }), external: count({ integrationMode: 'EXTERNAL_ADAPTER_DEVICE' }) });
  }).load().every(30);
  readonly categories = new Loader(() => this.api.get<DeviceCategoryDto[]>('registry/categories')).load();
  readonly projects = new Loader(() => this.api.get<ProjectDto[]>('projects')).load();
  readonly categoryOptions = computed(() => (this.categories.data() ?? []).map((c) => ({ value: c.id, label: c.name })));
  readonly typeOptions = computed(() => (this.categories.data() ?? []).flatMap((c) => c.types).map((t) => ({ value: t.id, label: t.name })));
  readonly projectOptions = computed(() => (this.projects.data() ?? []).map((p) => ({ value: p.id, label: p.name })));

  /** Filters from the address, so that a project or a device type can link to its devices. */
  readonly projectId = input<string>();
  readonly deviceTypeId = input<string>();

  mode = modeLabel;
  execution = executionLabel;
  data = dataLabel;

  constructor() {
    effect(() => {
      const wanted = { projectId: this.projectId(), deviceTypeId: this.deviceTypeId() };
      untracked(() => {
        for (const [name, value] of Object.entries(wanted)) {
          if (value && this.list.filters()[name] !== value) this.list.filter(name, value);
        }
      });
    });
  }

  open(event: MouseEvent, d: RegistryDeviceDto): void {
    if (!(event.target as HTMLElement).closest('a')) void this.router.navigate(['/registry', d.id]);
  }
}
