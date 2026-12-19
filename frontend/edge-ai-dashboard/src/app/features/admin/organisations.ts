import { ChangeDetectionStrategy, Component, inject, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { Observable } from 'rxjs';
import { ApiClient, errorMessage } from '../../core/api-client';
import { DeviceGroupDto, OrganisationDto } from '../../core/api.models';
import { AuthService } from '../../core/auth.service';
import { Loader } from '../../core/loader';
import { SectionTabs } from '../../layout/section-tabs';
import { Dialog, Feedback } from '../../shared/dialogs';
import { LIST_UI } from '../../shared/ui';

interface Form { id?: string; code: string; name: string; isActive: boolean }

@Component({
  selector: 'app-organisations',
  imports: [LIST_UI, SectionTabs, Dialog, FormsModule],
  template: `
    <app-page-header [heading]="auth.can('system.manage') ? 'Settings' : 'Organisations'" text="People in an organisation see only their own devices, groups and deployments. People without one run the platform and see everything.">
      @if (auth.can('system.manage')) {<button type="button" class="btn primary" (click)="edit(null)"><app-icon name="plus" [size]="16" />{{ 'New Organisation' | tr }}</button>}
    </app-page-header>
    <app-section-tabs of="/settings" />
    <section class="card">
      @if (list.data(); as rows) {
        @if (rows.length) {
          <div class="table-wrap"><table>
            <thead><tr><th>{{ 'Organisation' | tr }}</th><th>{{ 'Status' | tr }}</th><th class="num">{{ 'Users' | tr }}</th><th class="num">{{ 'Device Groups' | tr }}</th><th class="num">{{ 'Devices' | tr }}</th><th>{{ 'Created' | tr }}</th><th></th></tr></thead>
            <tbody>@for (o of rows; track o.id) {
              <tr><td><strong>{{ o.name }}</strong><small class="mono">{{ o.code }}</small></td><td><app-badge [value]="o.isActive ? 'Active' : 'Suspended'" /></td><td class="num">{{ o.userCount }}</td><td class="num">{{ o.groupCount }}</td><td class="num">{{ o.deviceCount }}</td><td>{{ o.createdAt | as: 'ago' }}</td>
                <td>@if (auth.can('system.manage')) {<div class="actions"><button type="button" class="btn small" (click)="choose(o)">{{ 'Assign Groups' | tr }}</button><button type="button" class="btn small" (click)="edit(o)">{{ 'Edit' | tr }}</button></div>}</td></tr>
            }</tbody>
          </table></div>
        } @else {<app-empty icon="building" heading="No organisations" text="All users and devices belong to the platform itself. Create an organisation to separate them.">@if (auth.can('system.manage')) {<button type="button" class="btn primary" (click)="edit(null)">{{ 'New Organisation' | tr }}</button>}</app-empty>}
      } @else {<app-state [loader]="list" />}
    </section>
    @if (form(); as f) {
      <app-dialog [heading]="f.id ? 'Edit Organisation' : 'New Organisation'" (closed)="form.set(null)">
        <form (ngSubmit)="save(f)">
          @if (error()) {<div class="form-error" role="alert">{{ error() }}</div>}
          <label class="field"><span>{{ 'Name' | tr }}</span><input name="name" required maxlength="128" [(ngModel)]="f.name" /></label>
          <label class="field"><span>{{ 'Short name' | tr }}</span><input name="code" required maxlength="32" placeholder="PLANT-WEST" [disabled]="!!f.id" [(ngModel)]="f.code" /><small>{{ 'It cannot be changed later.' | tr }}</small></label>
          @if (f.id) {<label class="check"><input type="checkbox" name="active" [(ngModel)]="f.isActive" /> {{ 'Users can sign in' | tr }}</label>}
          <footer><button type="button" class="btn" (click)="form.set(null)">{{ 'Cancel' | tr }}</button><button class="btn primary" [disabled]="!f.name || !f.code">{{ 'Save Organisation' | tr }}</button></footer>
        </form>
      </app-dialog>
    }
    @if (target(); as o) {
      <app-dialog [heading]="'Device Groups of ' + o.name" (closed)="target.set(null)">
        <form (ngSubmit)="assign(o)">
          @if (error()) {<div class="form-error" role="alert">{{ error() }}</div>}
          <p class="muted">{{ 'The chosen groups and every device in them move to this organisation.' | tr }}</p>
          @for (g of groups.data() ?? []; track g.id) {<label class="check"><input type="checkbox" [checked]="picked().includes(g.id)" (change)="toggle(g.id)" /> {{ g.name }} <span class="muted">{{ g.deviceCount }} {{ (g.deviceCount === 1 ? 'device' : 'devices') | tr }}</span></label>} @empty {<p class="muted">{{ 'There are no device groups.' | tr }}</p>}
          <footer><button type="button" class="btn" (click)="target.set(null)">{{ 'Cancel' | tr }}</button><button class="btn primary" [disabled]="!picked().length">{{ 'Move Groups' | tr }}</button></footer>
        </form>
      </app-dialog>
    }
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class Organisations {
  readonly auth = inject(AuthService);
  private readonly api = inject(ApiClient);
  private readonly feedback = inject(Feedback);
  readonly list = new Loader(() => this.api.get<OrganisationDto[]>('organisations')).load();
  readonly groups = new Loader(() => this.api.get<DeviceGroupDto[]>('device-groups'));
  readonly form = signal<Form | null>(null);
  readonly target = signal<OrganisationDto | null>(null);
  readonly picked = signal<string[]>([]);
  readonly error = signal('');

  edit(o: OrganisationDto | null): void {
    this.error.set('');
    this.form.set(o ? { id: o.id, code: o.code, name: o.name, isActive: o.isActive } : { code: '', name: '', isActive: true });
  }

  choose(o: OrganisationDto): void {
    this.error.set('');
    this.picked.set([]);
    this.groups.load();
    this.target.set(o);
  }

  toggle(id: string): void {
    this.picked.update((p) => (p.includes(id) ? p.filter((x) => x !== id) : [...p, id]));
  }

  save(f: Form): void {
    this.run(f.id ? this.api.put(`organisations/${f.id}`, { name: f.name.trim(), isActive: f.isActive }) : this.api.post('organisations', { code: f.code.trim(), name: f.name.trim() }), 'Organisation saved');
  }

  assign(o: OrganisationDto): void {
    this.run(this.api.post(`organisations/${o.id}/device-groups`, { deviceGroupIds: this.picked() }), 'Groups moved');
  }

  private run(request: Observable<unknown>, message: string): void {
    request.subscribe({
      next: () => {
        this.form.set(null);
        this.target.set(null);
        this.feedback.done(message);
        this.list.load();
      },
      error: (e: unknown) => this.error.set(errorMessage(e)),
    });
  }
}
