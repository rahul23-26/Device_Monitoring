import { ChangeDetectionStrategy, Component, computed, effect, inject, input, signal, untracked } from '@angular/core';
import { RouterLink } from '@angular/router';
import { ApiClient, Page, errorMessage } from '../../core/api-client';
import { ModelDto } from '../../core/api.models';
import { AuthService } from '../../core/auth.service';
import { ListLoader, Loader } from '../../core/loader';
import { DeviceCategoryDto, ErrorSummaryDto, PlatformErrorDto, ProjectDto, RegistryDeviceDto } from '../../core/registry.models';
import { Feedback } from '../../shared/dialogs';
import { Kpi, LIST_UI } from '../../shared/ui';
import { REGISTRY_STYLES } from './registry-styles';

const SEVERITY_STATE: Partial<Record<string, string>> = { Critical: 'Critical', Error: 'Error', Warning: 'Warning', Info: 'Notified' };
const RESOLUTION_STATE: Partial<Record<string, string>> = { Open: 'Open', Acknowledged: 'Notified', Resolved: 'Success' };
const CATEGORIES = ['Connection', 'Authentication', 'Timeout', 'Protocol', 'Configuration', 'DataQuality', 'Device', 'Runtime', 'Deployment', 'NotSupported', 'Unknown'];
const CATEGORY_WORDS: Record<string, string> = { DataQuality: 'Data quality', NotSupported: 'Not supported' };
const PERIODS = [{ value: '24', label: 'Last 24 hours' }, { value: '168', label: 'Last 7 days' }, { value: '720', label: 'Last 30 days' }];

/** Every failure of a device or an adapter in one form: what failed, how badly, the words of the device itself, and how often. */
@Component({
  selector: 'app-error-center',
  imports: [LIST_UI, Kpi, RouterLink],
  template: `
    <app-page-header heading="Error Center" text="Failures of devices and adapters in one form: category, severity, a readable message, the original words of the device, and how often it happened." />
    <div class="stack">
      @if (summary.data(); as s) {
        <div class="kpis">
          <app-kpi label="Open errors" icon="alert-circle" [value]="s.open" [tone]="s.open ? 'attention' : 'good'" />
          <app-kpi label="Critical" icon="x-circle" [value]="s.critical" [tone]="s.critical ? 'critical' : 'neutral'" note="Open" />
          <app-kpi label="Error" icon="warning" [value]="s.error" [tone]="s.error ? 'critical' : 'neutral'" note="Open" />
          <app-kpi label="Warning" icon="warning" [value]="s.warning" [tone]="s.warning ? 'warning' : 'neutral'" note="Open" />
          <app-kpi label="Acknowledged" icon="eye" [value]="s.acknowledged" tone="info" note="Somebody is on it" />
        </div>
      }
      @if (error()) {<div class="form-error" role="alert">{{ error() }}</div>}
      <section class="card">
        <app-toolbar [list]="list" placeholder="Search by message, code or device">
          <app-filter [list]="list" name="resolution" label="State" [options]="resolutions" />
          <app-filter [list]="list" name="severity" label="Severity" [options]="severities" />
          <app-filter [list]="list" name="errorCategory" label="Category of error" [options]="categories" />
          <app-filter [list]="list" name="kind" label="Source" [options]="kinds" />
          <app-filter [list]="list" name="projectId" label="Project" [options]="projectOptions()" />
          <app-filter [list]="list" name="categoryId" label="Device category" [options]="categoryOptions()" />
          <app-filter [list]="list" name="deviceId" label="Device" [options]="deviceOptions()" />
          <app-filter [list]="list" name="gatewayId" label="Gateway" [options]="gatewayOptions()" />
          <app-filter [list]="list" name="modelId" label="Model" [options]="modelOptions()" />
          <select [attr.aria-label]="'Period' | tr" [class.on]="!!period()" (change)="choosePeriod($any($event.target).value)"><option value="">{{ 'Period' | tr }}: {{ 'All' | tr }}</option>@for (p of periods; track p.value) {<option [value]="p.value" [selected]="p.value === period()">{{ p.label | tr }}</option>}</select>
        </app-toolbar>
        @if (list.data()) {
          @if (list.total() > 0) {
            <div class="table-wrap">
              <table>
                <thead><tr><th>{{ 'Severity' | tr }}</th><th>{{ 'What failed' | tr }}</th><th>{{ 'Device' | tr }}</th><th>{{ 'Category of error' | tr }}</th><th class="num">{{ 'Times' | tr }}</th><th>{{ 'Last time' | tr }}</th><th>{{ 'State' | tr }}</th><th></th></tr></thead>
                <tbody>
                  @for (e of list.items(); track e.kind + e.id) {
                    <tr>
                      <td><app-badge [value]="severity[e.severity] ?? 'Deprecated'" [text]="e.severity" /></td>
                      <td class="what"><strong>{{ e.message }}</strong><small class="mono">{{ e.errorCode }} · {{ e.component }}@if (e.adapterKey) { · {{ e.adapterKey }}}</small>
                        <details><summary>{{ 'Details' | tr }}</summary>
                          <dl class="facts">
                            <dt>{{ 'In the words of the device' | tr }}</dt><dd class="mono">{{ e.originalError || '–' }}</dd>
                            <dt>{{ 'First time' | tr }}</dt><dd>{{ e.occurredAt | as: 'date' }}</dd>
                            <dt>{{ 'Reference' | tr }}</dt><dd class="mono">{{ e.correlationId }}</dd>
                            <dt>{{ 'Source' | tr }}</dt><dd>{{ (e.kind === 'adapter' ? 'Adapter that reads the device' : 'The device or its agent') | tr }}</dd>
                            @if (e.deploymentId) {<dt>{{ 'Deployment' | tr }}</dt><dd><a [routerLink]="['/deployments', e.deploymentId]">{{ 'Open the deployment' | tr }}</a></dd>}
                            @if (e.modelId) {<dt>{{ 'Model' | tr }}</dt><dd><a [routerLink]="['/models', e.modelId]">{{ 'Open the model' | tr }}</a></dd>}
                            @if (e.resolvedAt) {<dt>{{ 'Resolved' | tr }}</dt><dd>{{ e.resolvedAt | as: 'date' }}@if (e.fixedAutomatically) { · {{ 'by the agent on the device' | tr }}}</dd>}
                          </dl>
                        </details>
                      </td>
                      <td>@if (e.deviceId) {<a [routerLink]="['/registry', e.deviceId]">{{ e.deviceName ?? e.deviceId }}</a><small>{{ e.deviceType ?? e.deviceCategory ?? '' }}</small>} @else {<span class="muted">{{ 'No device' | tr }}</span>}</td>
                      <td>{{ word(e.category) | tr }}</td>
                      <td class="num">{{ e.occurrences }}</td>
                      <td class="nowrap">{{ e.lastOccurredAt | as: 'ago' }}</td>
                      <td><app-badge [value]="resolution[e.resolution] ?? 'Deprecated'" [text]="e.fixedAutomatically ? 'Fixed automatically' : e.resolution" /></td>
                      <td>@if (canManage) {<div class="actions">
                        @if (e.resolution === 'Open') {<button type="button" class="btn small" (click)="set(e, 'Acknowledged')">{{ 'Acknowledge' | tr }}</button>}
                        @if (e.resolution !== 'Resolved') {<button type="button" class="btn small" (click)="set(e, 'Resolved')">{{ 'Resolve' | tr }}</button>}
                        @else {<button type="button" class="btn small" (click)="set(e, 'Open')">{{ 'Reopen' | tr }}</button>}
                      </div>}</td>
                    </tr>
                  }
                </tbody>
              </table>
            </div>
            <app-pager [list]="list" />
          } @else if (list.filtered()) {
            <app-empty icon="search" heading="No error matches" text="Change the search or clear the filters." />
          } @else {
            <app-empty icon="check-circle" heading="No errors recorded" text="Failures of devices and adapters appear here as they happen." />
          }
        } @else {
          <app-state [loader]="list" />
        }
      </section>
    </div>
  `,
  styles: [REGISTRY_STYLES, `
    td.what { min-width: 280px; max-width: 520px; }
    td.what details .facts { margin: 6px 0 10px; font-size: 13px; }
    app-toolbar select { max-width: 190px; }
  `],
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class ErrorCenter {
  private readonly api = inject(ApiClient);
  private readonly feedback = inject(Feedback);
  readonly canManage = inject(AuthService).can('devices.manage');
  /** Filters from the address: a device or a project links to its own errors. */
  readonly deviceId = input<string>();
  readonly projectId = input<string>();

  readonly severity = SEVERITY_STATE;
  readonly resolution = RESOLUTION_STATE;
  readonly severities = ['Critical', 'Error', 'Warning', 'Info'];
  readonly resolutions = ['Open', 'Acknowledged', 'Resolved'];
  readonly categories = CATEGORIES.map((c) => ({ value: c, label: CATEGORY_WORDS[c] ?? c }));
  readonly kinds = [{ value: 'device', label: 'Device or agent' }, { value: 'adapter', label: 'Adapter' }];
  readonly periods = PERIODS;
  readonly period = signal('');
  readonly error = signal('');

  readonly list = new ListLoader<PlatformErrorDto>('errors').load().every(15);
  readonly summary = new Loader(() => this.api.get<ErrorSummaryDto>('errors/summary', { projectId: this.list.filters()['projectId'] })).every(15);
  readonly projects = new Loader(() => this.api.get<ProjectDto[]>('projects')).load();
  readonly deviceCategories = new Loader(() => this.api.get<DeviceCategoryDto[]>('registry/categories')).load();
  readonly devices = new Loader(() => this.api.get<Page<RegistryDeviceDto>>('registry/devices', { pageSize: 200 })).load();
  readonly models = new Loader(() => this.api.get<Page<ModelDto>>('models', { pageSize: 200 })).load();
  readonly projectOptions = computed(() => (this.projects.data() ?? []).map((p) => ({ value: p.id, label: p.name })));
  readonly categoryOptions = computed(() => (this.deviceCategories.data() ?? []).map((c) => ({ value: c.id, label: c.name })));
  readonly deviceOptions = computed(() => (this.devices.data()?.items ?? []).map((d) => ({ value: d.id, label: d.name })));
  readonly gatewayOptions = computed(() => (this.devices.data()?.items ?? []).filter((d) => d.childCount > 0).map((d) => ({ value: d.id, label: d.name })));
  readonly modelOptions = computed(() => (this.models.data()?.items ?? []).map((m) => ({ value: m.id, label: m.name })));

  constructor() {
    effect(() => {
      const wanted = { deviceId: this.deviceId(), projectId: this.projectId() };
      untracked(() => {
        for (const [name, value] of Object.entries(wanted)) {
          if (value && this.list.filters()[name] !== value) this.list.filter(name, value);
        }
      });
    });
    effect(() => {
      const filters = this.list.filters();
      untracked(() => {
        if (!filters['from']) this.period.set('');
        this.summary.load();
      });
    });
  }

  word = (category: string): string => CATEGORY_WORDS[category] ?? category;

  choosePeriod(hours: string): void {
    this.period.set(hours);
    this.list.filter('from', hours ? new Date(Date.now() - Number(hours) * 3_600_000).toISOString() : '');
  }

  set(e: PlatformErrorDto, resolution: 'Open' | 'Acknowledged' | 'Resolved'): void {
    this.api.put<PlatformErrorDto>(`errors/${e.kind}/${e.id}/resolution`, { resolution }).subscribe({
      next: () => {
        this.error.set('');
        this.feedback.done(resolution === 'Resolved' ? 'Error resolved' : resolution === 'Acknowledged' ? 'Error acknowledged' : 'Error reopened');
        this.list.load();
        this.summary.load();
      },
      error: (problem: unknown) => this.error.set(errorMessage(problem)),
    });
  }
}
