import { ChangeDetectionStrategy, Component, computed, inject, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { Observable } from 'rxjs';
import { ApiClient, errorMessage } from '../../core/api-client';
import { CreatedUserDto, OrganisationDto, PermissionDto, ResetPasswordResponse, RoleDto, UserDto } from '../../core/api.models';
import { AuthService } from '../../core/auth.service';
import { ListLoader, Loader } from '../../core/loader';
import { ability, roleName } from '../../core/roles';
import { initials } from '../../layout/navigation';
import { Dialog, Feedback } from '../../shared/dialogs';
import { LIST_UI, Tabs } from '../../shared/ui';

interface UserForm { id?: string; username: string; email: string; fullName: string; isActive: boolean; roles: string[]; organisationId: string }
interface RoleForm { id?: string; name: string; description: string; permissions: string[]; isSystem: boolean }

@Component({
  selector: 'app-users',
  imports: [LIST_UI, Tabs, Dialog, FormsModule],
  template: `
    <app-page-header heading="Users & Roles" text="Who can use the platform, and what each person may do.">
      @if (tab() === 'users' && auth.can('users.manage')) {<button type="button" class="btn primary" (click)="editUser(null)"><app-icon name="plus" [size]="16" />{{ 'New User' | tr }}</button>}
      @if (tab() === 'roles' && auth.can('roles.manage')) {<button type="button" class="btn primary" (click)="editRole(null)"><app-icon name="plus" [size]="16" />{{ 'New Role' | tr }}</button>}
    </app-page-header>
    <app-tabs class="pages" look="line" [options]="[{ value: 'users', label: 'Users' }, { value: 'roles', label: 'Roles' }]" [(selected)]="tab" />
    @if (tab() === 'users') {
      <section class="card">
        <app-toolbar [list]="users" placeholder="Search users"><app-filter [list]="users" name="role" label="Role" [options]="roleNames()" /><app-filter [list]="users" name="isActive" label="Status" [options]="[{ value: 'true', label: 'Active' }, { value: 'false', label: 'Disabled' }]" /></app-toolbar>
        @if (users.data()) {
          @if (users.total() > 0) {
            <div class="table-wrap"><table>
              <thead><tr><th appSort="fullName" [list]="users">{{ 'Name' | tr }}</th><th appSort="email" [list]="users">{{ 'Email' | tr }}</th><th>{{ 'Roles' | tr }}</th><th>{{ 'Status' | tr }}</th><th appSort="lastLoginAt" [list]="users">{{ 'Last Sign-In' | tr }}</th><th></th></tr></thead>
              <tbody>@for (u of users.items(); track u.id) {
                <tr><td><div class="who"><span class="avatar">{{ short(u.fullName) }}</span><div><strong>{{ u.fullName }}</strong><small>{{ u.username }}{{ u.organisationName ? ', ' + u.organisationName : '' }}</small></div></div></td><td>{{ u.email }}</td><td><div class="chips">@for (r of u.roles; track r) {<span class="chip">{{ role$(r) | tr }}</span>} @empty {<span class="muted">{{ 'No role' | tr }}</span>}</div></td><td><app-badge [value]="u.isActive ? 'Active' : 'Disabled'" /></td><td class="nowrap">{{ u.lastLoginAt ? (u.lastLoginAt | as: 'ago') : ('Never' | tr) }}</td>
                  <td>@if (auth.can('users.manage')) {<div class="actions"><button type="button" class="btn small" (click)="reset(u)">{{ 'Reset Password' | tr }}</button><button type="button" class="btn small" (click)="editUser(u)">{{ 'Edit' | tr }}</button></div>}</td></tr>
              }</tbody>
            </table></div>
            <app-pager [list]="users" />
          } @else {<app-empty icon="users" heading="No user matches" text="Change the search or clear the filters." />}
        } @else {<app-state [loader]="users" />}
      </section>
    } @else if (roles.data(); as list) {
      <div class="grid thirds">
        @for (r of list; track r.id) {
          <section class="card role">
            <div class="card-head"><h2>{{ role$(r.name) | tr }}</h2>@if (auth.can('roles.manage') && !r.isSystem) {<button type="button" class="btn small" (click)="editRole(r)">{{ 'Edit' | tr }}</button>} @else if (r.isSystem) {<span class="chip"><app-icon name="lock" [size]="12" />{{ 'Built in' | tr }}</span>}</div>
            <p class="muted">{{ r.description | as: 'plain' }}</p>
            <p class="support"><app-icon name="users" [size]="14" />{{ r.userCount }} {{ (r.userCount === 1 ? 'user' : 'users') | tr }}</p>
            <details><summary>{{ r.permissions.length }} {{ 'permissions' | tr }}</summary><ul>@for (p of r.permissions; track p) {<li><app-icon name="check" [size]="13" />{{ describe(p) | tr }}</li>}</ul></details>
          </section>
        }
      </div>
    } @else {<div class="card"><app-state [loader]="roles" /></div>}
    @if (user(); as u) {
      <app-dialog [heading]="u.id ? 'Edit User' : 'New User'" (closed)="user.set(null)">
        <form (ngSubmit)="saveUser(u)">
          @if (error()) {<div class="form-error" role="alert">{{ error() }}</div>}
          <label class="field"><span>{{ 'Full name' | tr }}</span><input name="fullName" required maxlength="128" [(ngModel)]="u.fullName" /></label>
          <div class="form-grid"><label class="field"><span>{{ 'Username' | tr }}</span><input name="username" required maxlength="64" [disabled]="!!u.id" [(ngModel)]="u.username" /></label>
          <label class="field"><span>{{ 'Email' | tr }}</span><input name="email" type="email" required [(ngModel)]="u.email" /></label></div>
          @if (!u.id && organisations.data()?.length && !auth.user()?.organisationId) {<label class="field"><span>{{ 'Organisation' | tr }}</span><select name="organisation" [(ngModel)]="u.organisationId"><option value="">{{ 'None, works for the platform' | tr }}</option>@for (o of organisations.data(); track o.id) {<option [value]="o.id">{{ o.name }}</option>}</select><small>{{ 'It cannot be changed later.' | tr }}</small></label>}
          <fieldset class="field"><legend>{{ 'Roles' | tr }}</legend>@for (r of roles.data() ?? []; track r.id) {<label class="check"><input type="checkbox" [checked]="u.roles.includes(r.name)" (change)="toggle(u.roles, r.name)" /><span>{{ role$(r.name) | tr }} <small class="muted">{{ r.description | as: 'plain' }}</small></span></label>}</fieldset>
          @if (u.id) {<label class="check"><input type="checkbox" name="active" [(ngModel)]="u.isActive" /> {{ 'Can sign in' | tr }}</label>}
          <footer><button type="button" class="btn" (click)="user.set(null)">{{ 'Cancel' | tr }}</button><button class="btn primary" [disabled]="!u.fullName || !u.username || !u.email">{{ 'Save User' | tr }}</button></footer>
        </form>
      </app-dialog>
    }
    @if (role(); as r) {
      <app-dialog [heading]="r.id ? 'Permissions of ' + role$(r.name) : 'New Role'" [wide]="true" (closed)="role.set(null)">
        <form (ngSubmit)="saveRole(r)">
          @if (error()) {<div class="form-error" role="alert">{{ error() }}</div>}
          @if (!r.id) {<label class="field"><span>{{ 'Name' | tr }}</span><input name="roleName" required maxlength="64" [(ngModel)]="r.name" /></label><label class="field"><span>{{ 'Description' | tr }}</span><input name="roleText" maxlength="256" [(ngModel)]="r.description" /></label>}
          <fieldset class="field"><legend>{{ 'A person with this role can' | tr }}</legend>@for (p of permissions.data() ?? []; track p.code) {<label class="check"><input type="checkbox" [checked]="r.permissions.includes(p.code)" (change)="toggle(r.permissions, p.code)" /> {{ describe(p.code) | tr }}</label>}</fieldset>
          <footer><button type="button" class="btn" (click)="role.set(null)">{{ 'Cancel' | tr }}</button><button class="btn primary" [disabled]="!r.name">{{ 'Save Role' | tr }}</button></footer>
        </form>
      </app-dialog>
    }
    @if (secret(); as s) {
      <app-dialog heading="Temporary Password" (closed)="secret.set(null)"><div class="body"><p>{{ 'Give this password in a safe way to' | tr }} <strong>{{ s.username }}</strong>. {{ 'It is shown only once.' | tr }}</p><pre>{{ s.password }}</pre></div></app-dialog>
    }
  `,
  styles: `
    .pages { display: block; margin-bottom: 18px; }
    .who { display: flex; align-items: center; gap: 12px; }
    .who strong { font-weight: 600; }
    .avatar { display: grid; place-items: center; width: 34px; height: 34px; border-radius: 50%; background: var(--accent-soft); color: var(--accent); font-size: 12px; font-weight: 600; flex: none; }
    .role p { margin: -6px 0 12px; }
    .role .support { display: flex; align-items: center; gap: 7px; margin: 0 0 12px; }
    .role ul { list-style: none; margin: 10px 0 0; padding: 0; display: grid; gap: 6px; font-size: 13px; }
    .role li { display: flex; gap: 8px; align-items: baseline; }
    .role li app-icon { color: var(--good); }
    fieldset { border: 0; padding: 0; min-width: 0; }
    legend { font-size: 13px; font-weight: 500; padding: 0; margin-bottom: 6px; }
    .check small { display: block; }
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
  readonly roleNames = computed(() => (this.roles.data() ?? []).map((r) => ({ value: r.name, label: roleName(r.name) })));
  readonly user = signal<UserForm | null>(null);
  readonly role = signal<RoleForm | null>(null);
  readonly secret = signal<{ username: string; password: string } | null>(null);
  readonly error = signal('');
  readonly short = initials;
  readonly role$ = roleName;
  readonly describe = ability;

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
    if ((await this.feedback.confirm({ title: `Reset Password of ${u.fullName}`, text: 'The current password stops working and all sessions end.', confirm: 'Reset Password', danger: true })) !== null) {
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
