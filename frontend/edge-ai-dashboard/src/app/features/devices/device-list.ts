import { ChangeDetectionStrategy, Component, computed, effect, inject, input, untracked } from '@angular/core';
import { Router, RouterLink } from '@angular/router';
import { forkJoin, map } from 'rxjs';
import { ApiClient, Page } from '../../core/api-client';
import { DeviceGroupDto, DeviceSummaryDto } from '../../core/api.models';
import { AuthService } from '../../core/auth.service';
import { DeviceClasses, shortClass } from '../../core/device-classes.service';
import { ListLoader, Loader } from '../../core/loader';
import { Source } from '../../shared/source';
import { Tip } from '../../shared/tip';
import { Kpi, LIST_UI } from '../../shared/ui';

@Component({
  selector: 'app-device-list',
  imports: [LIST_UI, Kpi, Source, Tip, RouterLink],
  template: `
    <app-page-header heading="Device Fleet" text="Every edge device, whether it is connected, and which AI model it runs.">
      @if (auth.can('devices.manage')) {
        <a class="btn primary" routerLink="/devices/add"><app-icon name="plus" [size]="16" />{{ 'Add Device' | tr }}</a>
      }
    </app-page-header>
    <div class="stack">
      @if (counts.data(); as c) {
        <div class="kpis">
          <app-kpi label="Total Devices" icon="cpu" [value]="c.total" link="/devices" note="Registered in the platform" />
          <app-kpi label="Online Devices" icon="wifi" [value]="c.online" link="/devices" [params]="{ status: 'Online' }" tone="good" [note]="c.total ? ((c.online / c.total) * 100).toFixed(0) + '% of the fleet' : 'No devices yet'" />
          <app-kpi label="Offline Devices" icon="wifi-off" [value]="c.offline" link="/devices" [params]="{ status: 'Offline' }" [tone]="c.offline ? 'critical' : 'good'" [note]="c.offline ? 'Keep working, send data later' : 'All devices connected'" />
          <app-kpi label="Devices With Alerts" icon="warning" [value]="c.degraded + c.unhealthy" link="/devices" [params]="{ health: c.unhealthy ? 'Unhealthy' : 'Degraded' }" [tone]="c.unhealthy ? 'critical' : c.degraded ? 'warning' : 'good'" [note]="c.degraded + c.unhealthy ? c.unhealthy + ' unhealthy, ' + c.degraded + ' degraded' : 'No device needs attention'" />
        </div>
      }
      <section class="card">
        <app-toolbar [list]="list" placeholder="Search by name or code">
          <app-filter [list]="list" name="status" label="Status" [options]="['Online', 'Offline', 'DeploymentInProgress', 'Maintenance', 'Error', 'Registered', 'Provisioning', 'Decommissioned']" />
          <app-filter [list]="list" name="health" label="Health" [options]="['Healthy', 'Degraded', 'Unhealthy', 'Unknown']" />
          <app-filter [list]="list" name="classId" label="Device Type" [options]="classOptions()" />
          <app-filter [list]="list" name="groupId" label="Group" [options]="groupOptions()" />
          <app-filter [list]="list" name="dataSource" label="Data" [options]="sources" />
        </app-toolbar>
        @if (list.data()) {
          @if (list.total() > 0) {
            <div class="table-wrap">
              <table>
                <thead><tr>
                  <th appSort="name" [list]="list">{{ 'Device' | tr }}</th><th appSort="status" [list]="list">{{ 'Status' | tr }}</th><th appSort="health" [list]="list">{{ 'Health' | tr }}</th><th>{{ 'Data' | tr }}</th><th>{{ 'Device Type' | tr }}</th><th>{{ 'Installed Model' | tr }}</th><th class="num">{{ 'CPU' | tr }}</th><th class="num">{{ 'Memory' | tr }}</th><th class="num">{{ 'Disk' | tr }}</th><th appSort="location" [list]="list">{{ 'Location' | tr }}</th><th>{{ 'Last Heartbeat' | tr }}</th><th appSort="lastSeenAt" [list]="list">{{ 'Last Seen' | tr }}</th>
                </tr></thead>
                <tbody>
                  @for (d of list.items(); track d.id) {
                    <tr class="go" (click)="open($event, d)">
                      <td><a [routerLink]="['/devices', d.id]">{{ d.name }}</a><small class="mono">{{ d.deviceCode }}@if (d.ipAddress) {<span [appTip]="'IP Address' | tr"> · {{ d.ipAddress }}</span>}</small></td>
                      <td><app-badge [value]="d.status" /></td><td><app-badge [value]="d.health" /></td>
                      <td><app-source [source]="d.dataSource" [faults]="d.testFaults ?? false" /></td>
                      <td>{{ classes.name(d.deviceClassCode) }}</td>
                      <td>@if (d.currentModelVersion) {{{ d.currentModelName }} <span class="ver">{{ d.currentModelVersion }}</span>} @else {<span class="muted">{{ 'None yet' | tr }}</span>}</td>
                      @if (d.usage; as u) {
                        <td class="num" [class.stale]="d.status === 'Offline'" [class.high]="u.cpuPercent >= 90">{{ u.cpuPercent.toFixed(0) }}%</td><td class="num" [class.stale]="d.status === 'Offline'" [class.high]="u.memoryPercent >= 90">{{ u.memoryPercent.toFixed(0) }}%</td><td class="num" [class.stale]="d.status === 'Offline'" [class.high]="u.diskPercent >= 90">{{ u.diskPercent.toFixed(0) }}%</td>
                      } @else {<td class="num muted">–</td><td class="num muted">–</td><td class="num muted">–</td>}
                      <td>{{ d.location || groupNames(d) || '–' }}@if (d.location) {<small>{{ groupNames(d) }}</small>}</td>
                      <td class="nowrap">{{ d.lastHeartbeatAt | as: 'ago' }}</td>
                      <td class="nowrap">{{ d.lastSeenAt | as: 'ago' }}</td>
                    </tr>
                  }
                </tbody>
              </table>
            </div>
            <app-pager [list]="list" />
          } @else if (list.filtered()) {
            <app-empty icon="search" heading="No device matches" text="Change the search or clear the filters." />
          } @else {
            <app-empty icon="cpu" heading="No devices registered" text="Add an edge device to start managing your fleet.">
              @if (auth.can('devices.manage')) {<a class="btn primary" routerLink="/devices/add">{{ 'Add Device' | tr }}</a>}
            </app-empty>
          }
        } @else {
          <app-state [loader]="list" />
        }
      </section>
    </div>
  `,
  styles: `
    td.stale { color: var(--muted); }
    td.high:not(.stale) { color: var(--critical); font-weight: 600; }
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class DeviceList {
  readonly sources = [{ value: 'System', label: 'Real (device metrics)' }, { value: 'Mqtt', label: 'Real (sensors)' }, { value: 'Simulated', label: 'Simulated' }, { value: 'Unknown', label: 'Unknown' }];
  readonly auth = inject(AuthService);
  readonly classes = inject(DeviceClasses).load();
  private readonly api = inject(ApiClient);
  private readonly router = inject(Router);
  readonly health = input<string>();
  readonly status = input<string>();
  readonly groupId = input<string>();
  readonly list = new ListLoader<DeviceSummaryDto>('devices').every(10);
  readonly counts = new Loader(() => {
    const count = (query: Record<string, string>) => this.api.get<Page<unknown>>('devices', { ...query, pageSize: 1 }).pipe(map((p) => p.totalCount));
    return forkJoin({ total: count({}), online: count({ status: 'Online' }), updating: count({ status: 'DeploymentInProgress' }), offline: count({ status: 'Offline' }), degraded: count({ health: 'Degraded' }), unhealthy: count({ health: 'Unhealthy' }) }).pipe(map((c) => ({ ...c, online: c.online + c.updating })));
  }).load().every(15);
  readonly groups = new Loader(() => this.api.get<DeviceGroupDto[]>('device-groups')).load();
  readonly classOptions = computed(() => this.classes.all().map((c) => ({ value: c.id, label: shortClass(c.name) })));
  readonly groupOptions = computed(() => (this.groups.data() ?? []).map((g) => ({ value: g.id, label: g.name })));

  constructor() {
    // The figures above the list link to the same page with a filter in the address.
    effect(() => {
      const filters = { health: this.health(), status: this.status(), groupId: this.groupId() };
      untracked(() => {
        this.list.filters.set(filters);
        this.list.goTo(1);
      });
    });
  }

  groupNames = (d: DeviceSummaryDto): string => d.groups.map((g) => g.name).join(', ');

  open(event: MouseEvent, d: DeviceSummaryDto): void {
    if (!(event.target as HTMLElement).closest('a')) void this.router.navigate(['/devices', d.id]);
  }
}
