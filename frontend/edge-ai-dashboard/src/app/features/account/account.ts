import { ChangeDetectionStrategy, Component, computed, inject, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { ApiClient, errorMessage } from '../../core/api-client';
import { AuthService } from '../../core/auth.service';
import { ability, roleName } from '../../core/roles';
import { initials } from '../../layout/navigation';
import { Feedback } from '../../shared/dialogs';
import { LIST_UI } from '../../shared/ui';

@Component({
  selector: 'app-account',
  imports: [LIST_UI, FormsModule],
  template: `
    <app-page-header heading="My Account" text="Your profile, what you can do here, and your password." />
    <div class="grid">
      <section class="card">
        <div class="me"><span class="avatar">{{ short(auth.user()?.fullName ?? '') }}</span><div><h2>{{ auth.user()?.fullName }}</h2><p class="muted">{{ auth.user()?.email }}</p></div></div>
        <dl class="facts"><dt>{{ 'Username' | tr }}</dt><dd>{{ auth.user()?.username }}</dd><dt>{{ 'Roles' | tr }}</dt><dd><div class="chips">@for (r of auth.user()?.roles ?? []; track r) {<span class="chip">{{ role(r) | tr }}</span>}</div></dd></dl>
        <h3>{{ 'You Can' | tr }}</h3>
        <ul>@for (p of auth.user()?.permissions ?? []; track p) {<li><app-icon name="check" [size]="15" />{{ ability(p) | tr }}</li>}</ul>
      </section>
      <section class="card">
        <h2>{{ 'Change Password' | tr }}</h2>
        <form (ngSubmit)="change()">
          @if (error()) {
            <div class="form-error" role="alert">{{ error() }}</div>
          }
          <label class="field"><span>{{ 'Current password' | tr }}</span><input type="password" name="current" autocomplete="current-password" required [(ngModel)]="current" /></label>
          <label class="field"><span>{{ 'New password' | tr }}</span><input type="password" name="next" autocomplete="new-password" required [(ngModel)]="next" /></label>
          <ul class="rules">@for (r of rules(); track r.text) {<li [class.ok]="r.ok"><app-icon [name]="r.ok ? 'check-circle' : 'circle'" [size]="14" />{{ r.text | tr }}</li>}</ul>
          <label class="field"><span>{{ 'Repeat new password' | tr }}</span><input type="password" name="repeat" autocomplete="new-password" required [(ngModel)]="repeat" />@if (repeat() && repeat() !== next()) {<small class="differs">{{ 'The passwords are different.' | tr }}</small>}</label>
          <button class="btn primary" [disabled]="!ready()">{{ 'Change Password' | tr }}</button>
        </form>
      </section>
    </div>
  `,
  styles: `
    .me { display: flex; align-items: center; gap: 16px; margin-bottom: 18px; }
    .me h2 { font-size: 18px; }
    .me p { margin: 0; }
    .avatar { display: grid; place-items: center; width: 56px; height: 56px; border-radius: 50%; background: var(--accent-soft); color: var(--accent); font-size: 19px; font-weight: 600; flex: none; }
    h3 { font-size: 13.5px; margin: 20px 0 10px; }
    ul { list-style: none; margin: 0; padding: 0; display: grid; gap: 8px 18px; grid-template-columns: repeat(auto-fill, minmax(230px, 1fr)); font-size: 13.5px; }
    li { display: flex; align-items: center; gap: 8px; }
    li app-icon { color: var(--good); }
    .rules { margin: -4px 0 16px; gap: 5px; font-size: 13px; color: var(--muted); }
    .rules app-icon { color: var(--line-strong); }
    .rules .ok, .rules .ok app-icon { color: var(--good); }
    .differs { color: var(--critical) !important; }
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class Account {
  readonly auth = inject(AuthService);
  private readonly api = inject(ApiClient);
  private readonly feedback = inject(Feedback);
  readonly short = initials;
  readonly role = roleName;
  readonly ability = ability;
  readonly current = signal('');
  readonly next = signal('');
  readonly repeat = signal('');
  readonly error = signal('');
  readonly rules = computed(() => [
    { text: 'At least 12 characters', ok: this.next().length >= 12 },
    { text: 'An upper case letter', ok: /[A-Z]/.test(this.next()) },
    { text: 'A lower case letter', ok: /[a-z]/.test(this.next()) },
    { text: 'A digit', ok: /\d/.test(this.next()) },
  ]);
  readonly ready = computed(() => this.current() !== '' && this.rules().every((r) => r.ok) && this.next() === this.repeat());

  change(): void {
    this.api.post('auth/change-password', { currentPassword: this.current(), newPassword: this.next() }).subscribe({
      next: () => {
        this.feedback.done('Password changed. Sign in with the new password.');
        this.auth.end();
      },
      error: (e: unknown) => this.error.set(errorMessage(e)),
    });
  }
}
