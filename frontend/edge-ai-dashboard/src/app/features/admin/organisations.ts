import { ChangeDetectionStrategy, Component, inject, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { Observable } from 'rxjs';
import { ApiClient, errorMessage } from '../../core/api-client';
import { DeviceGroupDto, OrganisationDto } from '../../core/api.models';
import { AuthService } from '../../core/auth.service';
import { AsPipe } from '../../core/format';
import { Loader } from '../../core/loader';
import { Dialog, Feedback } from '../../shared/dialogs';
import { Badge, Empty, PageHeader, State } from '../../shared/ui';

interface Form { id?: string; code: string; name: string; isActive: boolean }

@Component({
  selector: 'app-organisations',
  imports: [PageHeader, State, Empty, Badge, Dialog, FormsModule, AsPipe],
  template: `
    <app-page-header heading="Organisations" text="Users of an organisation see only its own devices, groups and rollouts. Users without an organisation run the platform and see everything.">
      @if (auth.can('system.manage')) {<button type="button" class="btn primary" (click)="edit(null)">New organisation</button>}
    </app-page-header>
    <section class="card">
      @if (list.data(); as rows) {
        @if (rows.length) {
          <div class="table-wrap"><table>
            <thead><tr><th>Name</th><th>State</th><th class="num">Users</th><th class="num">Groups</th><th class="num">Devices</th><th>Created</th><th></th></tr></thead>
            <tbody>@for (o of rows; track o.id) {
              <tr><td>{{ o.name }}<small class="mono">{{ o.code }}</small></td><td><app-badge [value]="o.isActive ? 'Active' : 'Suspended'" /></td><td class="num">{{ o.userCount }}</td><td class="num">{{ o.groupCount }}</td><td class="num">{{ o.deviceCount }}</td><td>{{ o.createdAt | as: 'ago' }}</td>
                <td>@if (auth.can('system.manage')) {<div class="actions"><button type="button" class="btn small" (click)="edit(o)">Edit</button><button type="button" class="btn small" (click)="choose(o)">Assign groups</button></div>}</td></tr>
            }</tbody>
          </table></div>
        } @else {<app-empty heading="No organisations" text="All users and devices belong to the platform itself. Create an organisation to separate them." />}
      } @else {<app-state [loader]="list" />}
    </section>
    @if (form(); as f) {
      <app-dialog [heading]="f.id ? 'Edit organisation' : 'New organisation'" (closed)="form.set(null)">
        <form (ngSubmit)="save(f)">
          @if (error()) {<div class="form-error" role="alert">{{ error() }}</div>}
          <label class="field"><span>Name</span><input name="name" required maxlength="128" [(ngModel)]="f.name" /></label>
          <label class="field"><span>Code</span><input name="code" required maxlength="32" [disabled]="!!f.id" [(ngModel)]="f.code" /><small>Short name, for example PLANT-WEST. It cannot be changed later.</small></label>
          @if (f.id) {<label class="check"><input type="checkbox" name="active" [(ngModel)]="f.isActive" /> Users can sign in</label>}
          <footer><button type="button" class="btn" (click)="form.set(null)">Cancel</button><button class="btn primary" [disabled]="!f.name || !f.code">Save organisation</button></footer>
        </form>
      </app-dialog>
    }
    @if (target(); as o) {
      <app-dialog [heading]="'Groups of ' + o.name" (closed)="target.set(null)">
        <form (ngSubmit)="assign(o)">
          @if (error()) {<div class="form-error" role="alert">{{ error() }}</div>}
          <p>The chosen groups and every device in them move to this organisation.</p>
          @for (g of groups.data() ?? []; track g.id) {<label class="check"><input type="checkbox" [checked]="picked().includes(g.id)" (change)="toggle(g.id)" /> {{ g.name }} <span class="muted">{{ g.deviceCount }} device(s)</span></label>} @empty {<p class="muted">There are no device groups.</p>}
          <footer><button type="button" class="btn" (click)="target.set(null)">Cancel</button><button class="btn primary" [disabled]="!picked().length">Move groups</button></footer>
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
