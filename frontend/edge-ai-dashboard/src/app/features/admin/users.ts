import { ChangeDetectionStrategy, Component, computed, inject, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { Observable } from 'rxjs';
import { ApiClient, errorMessage } from '../../core/api-client';
import { CreatedUserDto, OrganisationDto, PermissionDto, ResetPasswordResponse, RoleDto, UserDto } from '../../core/api.models';
import { AuthService } from '../../core/auth.service';
import { ListLoader, Loader } from '../../core/loader';
import { Dialog, Feedback } from '../../shared/dialogs';
import { LIST_UI, Tabs } from '../../shared/ui';

interface UserForm { id?: string; username: string; email: string; fullName: string; isActive: boolean; roles: string[]; organisationId: string }
interface RoleForm { id?: string; name: string; description: string; permissions: string[]; isSystem: boolean }

@Component({
  selector: 'app-users',
  imports: [LIST_UI, Tabs, Dialog, FormsModule],
  template: `
    <app-page-header heading="Users and roles" text="A role is a set of permissions. A user can have several roles.">
      @if (tab() === 'users' && auth.can('users.manage')) {<button type="button" class="btn primary" (click)="editUser(null)">New user</button>}
      @if (tab() === 'roles' && auth.can('roles.manage')) {<button type="button" class="btn primary" (click)="editRole(null)">New role</button>}
    </app-page-header>
    <p><app-tabs [options]="[{ value: 'users', label: 'Users' }, { value: 'roles', label: 'Roles' }]" [(selected)]="tab" /></p>
    <section class="card">
      @if (tab() === 'users') {
        <app-toolbar [list]="users" placeholder="Search users"><app-filter [list]="users" name="role" label="Role" [options]="roleNames()" /><app-filter [list]="users" name="isActive" label="State" [options]="[{ value: 'true', label: 'Active' }, { value: 'false', label: 'Disabled' }]" /></app-toolbar>
        @if (users.data()) {
          <div class="table-wrap"><table>
            <thead><tr><th appSort="fullName" [list]="users">Name</th><th appSort="username" [list]="users">Username</th><th appSort="email" [list]="users">Email</th><th>Roles</th><th>State</th><th appSort="lastLoginAt" [list]="users">Last sign-in</th><th></th></tr></thead>
            <tbody>@for (u of users.items(); track u.id) {
              <tr><td>{{ u.fullName }}<small>{{ u.organisationName }}</small></td><td>{{ u.username }}</td><td>{{ u.email }}</td><td>{{ u.roles.join(', ') || '–' }}</td><td><app-badge [value]="u.isActive ? 'Active' : 'Disabled'" /></td><td class="nowrap">{{ u.lastLoginAt | as: 'ago' }}</td>
                <td class="nowrap">@if (auth.can('users.manage')) {<button type="button" class="btn small" (click)="editUser(u)">Edit</button> <button type="button" class="btn small" (click)="reset(u)">Reset password</button>}</td></tr>
            } @empty {<tr><td colspan="7"><app-empty heading="No user matches" text="Change the search or the filters." /></td></tr>}</tbody>
          </table></div>
          <app-pager [list]="users" />
        } @else {<app-state [loader]="users" />}
      } @else if (roles.data(); as list) {
        <div class="table-wrap"><table>
          <thead><tr><th>Role</th><th class="num">Users</th><th>Permissions</th><th></th></tr></thead>
          <tbody>@for (r of list; track r.id) {<tr><td><strong>{{ r.name }}</strong><small>{{ r.description }}</small></td><td class="num">{{ r.userCount }}</td><td>{{ r.permissions.join(', ') }}</td><td>@if (auth.can('roles.manage') && !r.isSystem) {<button type="button" class="btn small" (click)="editRole(r)">Edit</button>} @else if (r.isSystem) {<span class="muted">Built in</span>}</td></tr>}</tbody>
        </table></div>
      } @else {<app-state [loader]="roles" />}
    </section>
    @if (user(); as u) {
      <app-dialog [heading]="u.id ? 'Edit user' : 'New user'" (closed)="user.set(null)">
        <form (ngSubmit)="saveUser(u)">
          @if (error()) {<div class="form-error" role="alert">{{ error() }}</div>}
          <label class="field"><span>Full name</span><input name="fullName" required maxlength="128" [(ngModel)]="u.fullName" /></label>
          <label class="field"><span>Username</span><input name="username" required maxlength="64" [disabled]="!!u.id" [(ngModel)]="u.username" /></label>
          <label class="field"><span>Email</span><input name="email" type="email" required [(ngModel)]="u.email" /></label>
          @if (!u.id && organisations.data()?.length && !auth.user()?.organisationId) {<label class="field"><span>Organisation</span><select name="organisation" [(ngModel)]="u.organisationId"><option value="">None, works for the platform</option>@for (o of organisations.data(); track o.id) {<option [value]="o.id">{{ o.name }}</option>}</select><small>It cannot be changed later.</small></label>}
          <div class="field"><span>Roles</span>@for (r of roles.data() ?? []; track r.id) {<label class="check"><input type="checkbox" [checked]="u.roles.includes(r.name)" (change)="toggle(u.roles, r.name)" /> {{ r.name }} <span class="muted">{{ r.description }}</span></label>}</div>
          @if (u.id) {<label class="check"><input type="checkbox" name="active" [(ngModel)]="u.isActive" /> Can sign in</label>}
          <footer><button type="button" class="btn" (click)="user.set(null)">Cancel</button><button class="btn primary" [disabled]="!u.fullName || !u.username || !u.email">Save user</button></footer>
        </form>
      </app-dialog>
    }
    @if (role(); as r) {
      <app-dialog [heading]="r.id ? 'Permissions of ' + r.name : 'New role'" [wide]="true" (closed)="role.set(null)">
        <form (ngSubmit)="saveRole(r)">
          @if (error()) {<div class="form-error" role="alert">{{ error() }}</div>}
          @if (!r.id) {<label class="field"><span>Name</span><input name="roleName" required maxlength="64" [(ngModel)]="r.name" /></label><label class="field"><span>Description</span><input name="roleText" maxlength="256" [(ngModel)]="r.description" /></label>}
          <div class="field"><span>Permissions</span>@for (p of permissions.data() ?? []; track p.code) {<label class="check"><input type="checkbox" [checked]="r.permissions.includes(p.code)" (change)="toggle(r.permissions, p.code)" /> {{ p.description || p.code }} <span class="muted mono">{{ p.code }}</span></label>}</div>
          <footer><button type="button" class="btn" (click)="role.set(null)">Cancel</button><button class="btn primary" [disabled]="!r.name">Save role</button></footer>
        </form>
      </app-dialog>
    }
    @if (secret(); as s) {
      <app-dialog heading="Temporary password" (closed)="secret.set(null)"><div class="body"><p>Give this password to {{ s.username }} in a safe way. It is shown only once.</p><pre>{{ s.password }}</pre></div></app-dialog>
    }
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class Users {
  readonly auth = inject(AuthService);
  private readonly api = inject(ApiClient);
  private readonly feedback = inject(Feedback);
  readonly tab = signal('users');
  readonly users = new ListLoader<UserDto>('users').load();
  readonly roles = new Loader(() => this.api.get<RoleDto[]>('roles')).load();
  readonly organisations = new Loader(() => this.api.get<OrganisationDto[]>('organisations')).load();
  readonly permissions = new Loader(() => this.api.get<PermissionDto[]>('permissions')).load();
  readonly roleNames = computed(() => (this.roles.data() ?? []).map((r) => ({ value: r.name, label: r.name })));
  readonly user = signal<UserForm | null>(null);
  readonly role = signal<RoleForm | null>(null);
  readonly secret = signal<{ username: string; password: string } | null>(null);
  readonly error = signal('');

  toggle(list: string[], value: string): void {
    const at = list.indexOf(value);
    if (at >= 0) list.splice(at, 1);
    else list.push(value);
  }

  editUser(u: UserDto | null): void {
    this.error.set('');
    this.user.set(u ? { id: u.id, username: u.username, email: u.email, fullName: u.fullName, isActive: u.isActive, roles: [...u.roles], organisationId: u.organisationId ?? '' } : { username: '', email: '', fullName: '', isActive: true, roles: [], organisationId: '' });
  }

  editRole(r: RoleDto | null): void {
    this.error.set('');
    this.role.set(r ? { id: r.id, name: r.name, description: r.description ?? '', permissions: [...r.permissions], isSystem: r.isSystem } : { name: '', description: '', permissions: [], isSystem: false });
  }

  saveUser(u: UserForm): void {
    if (!u.id) {
      this.api.post<CreatedUserDto>('users', { username: u.username.trim(), email: u.email.trim(), fullName: u.fullName.trim(), roles: u.roles, password: null, organisationId: u.organisationId || null }).subscribe({
        next: (c) => {
          this.user.set(null);
          this.secret.set({ username: c.user.username, password: c.temporaryPassword });
          this.users.load();
        },
        error: (e: unknown) => this.error.set(errorMessage(e)),
      });
      return;
    }
    this.api.put(`users/${u.id}`, { email: u.email.trim(), fullName: u.fullName.trim(), isActive: u.isActive }).subscribe({
      next: () => this.finish(this.api.put(`users/${u.id}/roles`, { roles: u.roles }), 'User saved'),
      error: (e: unknown) => this.error.set(errorMessage(e)),
    });
  }

  saveRole(r: RoleForm): void {
    this.finish(r.id ? this.api.put(`roles/${r.id}/permissions`, { permissions: r.permissions }) : this.api.post('roles', { name: r.name.trim(), description: r.description.trim() || null, permissions: r.permissions }), 'Role saved');
  }

  async reset(u: UserDto): Promise<void> {
    if ((await this.feedback.confirm({ title: `Reset password of ${u.fullName}`, text: 'The current password stops working and all sessions end.', confirm: 'Reset password', danger: true })) !== null) {
      this.api.post<ResetPasswordResponse>(`users/${u.id}/reset-password`).subscribe({ next: (r) => this.secret.set({ username: u.username, password: r.temporaryPassword }), error: (e) => this.feedback.failed(e) });
    }
  }

  private finish(request: Observable<unknown>, message: string): void {
    request.subscribe({
      next: () => {
        this.user.set(null);
        this.role.set(null);
        this.feedback.done(message);
        this.users.load();
        this.roles.load();
      },
      error: (e: unknown) => this.error.set(errorMessage(e)),
    });
  }
}
