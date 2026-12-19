import { ChangeDetectionStrategy, Component, inject, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { RouterLink } from '@angular/router';
import { ApiClient, Page, errorMessage } from '../../core/api-client';
import { DeviceGroupDto, DeviceSummaryDto } from '../../core/api.models';
import { AuthService } from '../../core/auth.service';
import { ListLoader, Loader } from '../../core/loader';
import { Dialog, Feedback } from '../../shared/dialogs';
import { LIST_UI } from '../../shared/ui';
import { Segment, SplitBar } from '../../shared/widgets';

@Component({
  selector: 'app-device-groups',
  imports: [LIST_UI, Dialog, FormsModule, RouterLink, SplitBar],
  template: `
    <app-page-header heading="Device Groups" text="Put devices of one site or production line together, so that a model reaches all of them in one deployment.">
      @if (auth.can('devices.manage')) {
        <button type="button" class="btn primary" (click)="edit(null)"><app-icon name="plus" [size]="16" />{{ 'Create Device Group' | tr }}</button>
      }
    </app-page-header>
    @if (groups.data(); as list) {
      @if (list.length) {
        <div class="grid">
          @for (g of list; track g.id) {
            <section class="card group">
              <div class="card-head"><h2><span class="tile"><app-icon name="layers" /></span>{{ g.name }}</h2>
                @if (auth.can('devices.manage')) {<div class="actions"><button type="button" class="icon-btn" [attr.aria-label]="('Edit group' | tr) + ' ' + g.name" appTip="Edit group" (click)="edit(g)"><app-icon name="pencil" [size]="16" /></button><button type="button" class="icon-btn" [attr.aria-label]="('Delete group' | tr) + ' ' + g.name" appTip="Delete group" (click)="remove(g)"><app-icon name="trash" [size]="16" /></button></div>}
              </div>
              <p class="muted">{{ g.description || ('No description' | tr) }}</p>
              <div class="size"><strong>{{ g.deviceCount }}</strong> {{ (g.deviceCount === 1 ? 'device' : 'devices') | tr }}</div>
              <app-split-bar [segments]="states(g)" />
              <div class="actions foot">
                <a class="btn small" routerLink="/devices" [queryParams]="{ groupId: g.id }">{{ 'View Devices' | tr }}</a>
                @if (auth.can('devices.manage')) {<button type="button" class="btn small" (click)="openMembers(g)">{{ 'Manage Members' | tr }}</button>}
                @if (auth.can('deployments.manage') && g.deviceCount) {<a class="btn small" routerLink="/deployments/new"><app-icon name="rocket" [size]="14" />{{ 'Deploy Model' | tr }}</a>}
              </div>
            </section>
          }
        </div>
      } @else {
        <div class="card"><app-empty icon="layers" heading="No device groups yet" text="Create a group and add devices to it. Deployments always go to groups.">
          @if (auth.can('devices.manage')) {<button type="button" class="btn primary" (click)="edit(null)">{{ 'Create Device Group' | tr }}</button>}
        </app-empty></div>
      }
    } @else {
      <div class="card"><app-state [loader]="groups" /></div>
    }
    @if (editing(); as e) {
      <app-dialog [heading]="e.id ? 'Edit Device Group' : 'Create Device Group'" (closed)="editing.set(null)">
        <form (ngSubmit)="saveGroup()">
          @if (error()) {<div class="form-error" role="alert">{{ error() }}</div>}
          <label class="field"><span>{{ 'Name' | tr }}</span><input name="name" required maxlength="128" [placeholder]="'Pump hall, line 2' | tr" [(ngModel)]="name" /></label>
          <label class="field"><span>{{ 'Description' | tr }}</span><textarea name="description" rows="3" maxlength="1000" [(ngModel)]="description"></textarea></label>
          <footer><button type="button" class="btn" (click)="editing.set(null)">{{ 'Cancel' | tr }}</button><button class="btn primary" [disabled]="!name().trim()">{{ 'Save Group' | tr }}</button></footer>
        </form>
      </app-dialog>
    }
    @if (members(); as g) {
      <app-dialog [heading]="('Members of' | tr) + ' ' + g.name" [wide]="true" (closed)="closeMembers()">
        <div class="body">
          <p class="muted">{{ 'Tick a device to add it. Changes are saved at once.' | tr }}</p>
          <app-toolbar [list]="devices" placeholder="Search devices" />
          @if (devices.data()) {
            <div class="pick">
              @for (d of devices.items(); track d.id) {
                <label class="check"><input type="checkbox" [checked]="isMember(d, g)" [disabled]="busy() === d.id" (change)="toggle(d, g)" /> {{ d.name }} <span class="muted mono">{{ d.deviceCode }}</span></label>
              } @empty {<p class="muted">{{ 'No device matches' | tr }}</p>}
            </div>
            <app-pager [list]="devices" />
          } @else {<app-state [loader]="devices" />}
        </div>
      </app-dialog>
    }
  `,
  styles: `
    .pick { display: grid; grid-template-columns: repeat(auto-fill, minmax(280px, 1fr)); gap: 2px 16px; }
    .group p { margin: 0 0 14px; }
    .tile { display: grid; place-items: center; width: 32px; height: 32px; border-radius: 9px; background: var(--accent-soft); color: var(--accent); }
    .size { margin-bottom: 10px; color: var(--muted); }
    .size strong { font-size: 22px; font-weight: 700; letter-spacing: -.02em; color: var(--text); margin-right: 3px; }
    .foot { margin-top: 18px; padding-top: 14px; border-top: 1px solid var(--line); }
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class DeviceGroups {
  readonly auth = inject(AuthService);
  private readonly api = inject(ApiClient);
  private readonly feedback = inject(Feedback);
  readonly groups = new Loader(() => this.api.get<DeviceGroupDto[]>('device-groups')).load().every(15);
  readonly devices = new ListLoader<DeviceSummaryDto>('devices');
  readonly editing = signal<{ id?: string } | null>(null);
  readonly members = signal<DeviceGroupDto | null>(null);
  readonly name = signal('');
  readonly description = signal('');
  readonly error = signal('');
  readonly busy = signal('');

  states(g: DeviceGroupDto): Segment[] {
    const s = g.statusBreakdown;
    const list: Segment[] = [
      { name: 'Online', value: s['Online'] ?? 0, tone: 'good' },
      { name: 'Offline', value: s['Offline'] ?? 0, tone: 'critical' },
    ];
    if (s['DeploymentInProgress']) list.push({ name: 'Updating', value: s['DeploymentInProgress'], tone: 'info' });
    if (s['Maintenance']) list.push({ name: 'Maintenance', value: s['Maintenance'], tone: 'warning' });
    if (s['Error']) list.push({ name: 'Error', value: s['Error'], tone: 'critical' });
    if (s['Provisioning']) list.push({ name: 'Connecting', value: s['Provisioning'], tone: 'info' });
    if (s['Registered']) list.push({ name: 'Waiting for agent', value: s['Registered'], tone: 'neutral' });
    return list;
  }

  edit(g: DeviceGroupDto | null): void {
    this.error.set('');
    this.name.set(g?.name ?? '');
    this.description.set(g?.description ?? '');
    this.editing.set(g ?? {});
  }

  saveGroup(): void {
    const id = this.editing()?.id;
    const body = { name: this.name().trim(), description: this.description().trim() || null };
    (id ? this.api.put(`device-groups/${id}`, body) : this.api.post('device-groups', body)).subscribe({
      next: () => {
        this.editing.set(null);
        this.feedback.done('Group saved');
        this.groups.load();
      },
      error: (e: unknown) => this.error.set(errorMessage(e)),
    });
  }

  async remove(g: DeviceGroupDto): Promise<void> {
    if ((await this.feedback.confirm({ title: `Delete ${g.name}`, text: `Its ${g.deviceCount} device${g.deviceCount === 1 ? '' : 's'} stay registered but are no longer reached through this group.`, confirm: 'Delete Group', danger: true })) !== null) {
      this.api.delete(`device-groups/${g.id}`).subscribe({ next: () => { this.feedback.done('Group deleted'); this.groups.load(); }, error: (e) => this.feedback.failed(e) });
    }
  }

  openMembers(g: DeviceGroupDto): void {
    this.members.set(g);
    this.devices.clear();
  }

  closeMembers(): void {
    this.members.set(null);
    this.groups.load();
  }

  isMember(d: DeviceSummaryDto, g: DeviceGroupDto): boolean {
    return d.groups.some((x) => x.id === g.id);
  }

  toggle(d: DeviceSummaryDto, g: DeviceGroupDto): void {
    this.busy.set(d.id);
    const member = this.isMember(d, g);
    (member ? this.api.delete<unknown>(`device-groups/${g.id}/devices/${d.id}`) : this.api.post(`device-groups/${g.id}/devices`, { deviceIds: [d.id] })).subscribe({
      next: () => {
        this.busy.set('');
        this.devices.data.update((page) => page && ({ ...page, items: page.items.map((x) => (x.id !== d.id ? x : { ...x, groups: member ? x.groups.filter((y) => y.id !== g.id) : [...x.groups, { id: g.id, name: g.name }] })) } satisfies Page<DeviceSummaryDto>));
      },
      error: (e) => {
        this.busy.set('');
        this.feedback.failed(e);
        this.devices.load();
      },
    });
  }
}
