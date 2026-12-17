import { ChangeDetectionStrategy, Component, OnInit, computed, inject, input } from '@angular/core';
import { RouterLink } from '@angular/router';
import { ApiClient } from '../../core/api-client';
import { DeviceClassDto, DeviceGroupDto, DeviceSummaryDto } from '../../core/api.models';
import { AuthService } from '../../core/auth.service';
import { ListLoader, Loader } from '../../core/loader';
import { LIST_UI } from '../../shared/ui';

@Component({
  selector: 'app-device-list',
  imports: [LIST_UI, RouterLink],
  template: `
    <app-page-header heading="Device inventory" text="All registered edge devices, refreshed every 10 seconds.">
      @if (auth.can('devices.manage')) {
        <a class="btn primary" routerLink="/devices/enrolment">Add devices</a>
      }
    </app-page-header>
    <section class="card">
      <app-toolbar [list]="list" placeholder="Search name or code">
        <app-filter [list]="list" name="status" label="Status" [options]="['Online', 'Offline', 'DeploymentInProgress', 'Maintenance', 'Error']" />
        <app-filter [list]="list" name="health" label="Health" [options]="['Healthy', 'Degraded', 'Unhealthy', 'Unknown']" />
        <app-filter [list]="list" name="classId" label="Class" [options]="classOptions()" />
        <app-filter [list]="list" name="groupId" label="Group" [options]="groupOptions()" />
      </app-toolbar>
      @if (list.data()) {
        @if (list.total() > 0) {
          <div class="table-wrap">
            <table>
              <thead><tr>
                <th appSort="name" [list]="list">Device</th><th>Class</th><th appSort="status" [list]="list">Status</th><th appSort="health" [list]="list">Health</th><th>Model version</th><th>Groups</th><th appSort="location" [list]="list">Location</th><th appSort="lastSeenAt" [list]="list">Last seen</th>
              </tr></thead>
              <tbody>
                @for (d of list.items(); track d.id) {
                  <tr>
                    <td><a [routerLink]="['/devices', d.id]">{{ d.name }}</a><small class="mono">{{ d.deviceCode }}</small></td>
                    <td>{{ d.deviceClassCode }}</td><td><app-badge [value]="d.status" /></td><td><app-badge [value]="d.health" /></td><td>{{ d.currentModelVersion || 'None' }}</td>
                    <td>@for (g of d.groups; track g.id) {{{ g.name }}{{ $last ? '' : ', ' }}} @empty {–}</td><td>{{ d.location || '–' }}</td><td class="nowrap">{{ d.lastSeenAt | as: 'ago' }}</td>
                  </tr>
                }
              </tbody>
            </table>
          </div>
          <app-pager [list]="list" />
        } @else if (list.filtered()) {
          <app-empty heading="No device matches" text="Change the search or the filters." />
        } @else {
          <app-empty heading="No devices yet" text="Create an enrolment token and start the agent on the first device." />
        }
      } @else {
        <app-state [loader]="list" />
      }
    </section>
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class DeviceList implements OnInit {
  readonly auth = inject(AuthService);
  private readonly api = inject(ApiClient);
  readonly health = input<string>();
  readonly status = input<string>();
  readonly groupId = input<string>();
  readonly list = new ListLoader<DeviceSummaryDto>('devices').every(10);
  readonly classes = new Loader(() => this.api.get<DeviceClassDto[]>('device-classes')).load();
  readonly groups = new Loader(() => this.api.get<DeviceGroupDto[]>('device-groups')).load();
  readonly classOptions = computed(() => (this.classes.data() ?? []).map((c) => ({ value: c.id, label: c.name })));
  readonly groupOptions = computed(() => (this.groups.data() ?? []).map((g) => ({ value: g.id, label: g.name })));

  ngOnInit(): void {
    this.list.filters.set({ health: this.health(), status: this.status(), groupId: this.groupId() });
    this.list.load();
  }
}
