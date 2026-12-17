import { HttpErrorResponse } from '@angular/common/http';
import { ChangeDetectionStrategy, Component, inject, input, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { Router } from '@angular/router';
import { errorMessage } from '../../core/api-client';
import { AuthService } from '../../core/auth.service';
import { TranslatePipe } from '../../core/preferences.service';
import { Icon } from '../../shared/icons';

const POINTS = [
  { icon: 'shield', title: 'Signed packages', text: 'Every version is signed on the server and checked again on every device' },
  { icon: 'rocket', title: 'Staged rollouts', text: 'A small canary group first; the rest follows only when it stays healthy' },
  { icon: 'undo', title: 'Automatic rollback', text: 'A faulty version is replaced by the previous one within two minutes' },
  { icon: 'activity', title: 'Fleet monitoring', text: 'Latency, errors, resources and drift from every device, in one place' },
];

@Component({
  selector: 'app-login',
  imports: [FormsModule, TranslatePipe, Icon],
  template: `
    <main class="login">
      <section class="brand-pane">
        <div class="brand-top"><img src="favicon.svg" alt="" width="36" height="36" /><span>{{ 'Edge AI Console' | tr }}</span></div>
        <h1>{{ 'Deploy AI models to the edge, safely.' | tr }}</h1>
        <p>{{ 'Package, sign, roll out in stages and roll back by itself. Every step is recorded.' | tr }}</p>
        <ul class="points">
          @for (p of points; track p.title) {
            <li><span class="point-icon"><app-icon [name]="p.icon" [size]="20" /></span><span><strong>{{ p.title | tr }}</strong><small>{{ p.text | tr }}</small></span></li>
          }
        </ul>
        <small class="foot">Universal Edge AI Deployment Framework · SARJAN 2.0, use case 31</small>
      </section>
      <section class="form-pane">
        <form class="card" (ngSubmit)="submit()">
          <h2>{{ 'Sign in' | tr }}</h2>
          <p class="muted">{{ 'Use the account an administrator gave you.' | tr }}</p>
          @if (error()) {
            <div class="form-error" role="alert">{{ error() }}</div>
          }
          <label class="field"><span>{{ 'Username' | tr }}</span><input name="username" autocomplete="username" required [(ngModel)]="username" /></label>
          <label class="field"><span>{{ 'Password' | tr }}</span><input name="password" type="password" autocomplete="current-password" required [(ngModel)]="password" /></label>
          <button type="submit" class="btn primary" [disabled]="busy() || !username() || !password()">{{ busy() ? 'Signing in…' : ('Sign in' | tr) }}</button>
          <p class="muted small">{{ 'Five wrong passwords lock the account for 15 minutes.' | tr }}</p>
        </form>
      </section>
    </main>
  `,
  styles: `
    .login { min-height: 100vh; display: grid; grid-template-columns: minmax(0, 1.1fr) minmax(0, 1fr); }
    .brand-pane { background: radial-gradient(1200px 600px at 10% 0%, #22406b 0%, var(--nav) 55%); color: #d6e0ee; padding: 48px 56px; display: flex; flex-direction: column; justify-content: center; gap: 18px; }
    .brand-top { display: flex; align-items: center; gap: 12px; font-size: 17px; font-weight: 600; color: #fff; margin-bottom: 18px; }
    .brand-pane h1 { color: #fff; font-size: 34px; line-height: 1.2; max-width: 16ch; }
    .brand-pane p { font-size: 15.5px; max-width: 48ch; }
    .points { list-style: none; margin: 10px 0 0; padding: 0; display: grid; gap: 16px; max-width: 520px; }
    .points li { display: flex; gap: 14px; align-items: flex-start; }
    .points li > span:last-child { display: grid; gap: 2px; }
    .points strong { color: #fff; }
    .points small { font-size: 13px; }
    .point-icon { display: grid; place-items: center; width: 40px; height: 40px; border-radius: 10px; background: rgb(255 255 255 / 8%); color: var(--nav-accent); flex: none; }
    .foot { margin-top: 30px; color: #7f93ad; }
    .form-pane { display: grid; place-items: center; padding: 24px; background: var(--page); }
    form { width: min(400px, 100%); padding: 32px; }
    form h2 { font-size: 22px; margin-bottom: 4px; }
    .btn { width: 100%; min-height: 42px; margin-top: 6px; }
    .small { font-size: 12.5px; margin: 14px 0 0; }
    @media (max-width: 860px) {
      .login { grid-template-columns: minmax(0, 1fr); }
      .brand-pane { padding: 28px 24px; gap: 10px; }
      .brand-pane h1 { font-size: 24px; }
      .points, .foot, .brand-pane p { display: none; }
    }
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class Login {
  private readonly auth = inject(AuthService);
  private readonly router = inject(Router);
  readonly returnUrl = input<string>();
  readonly points = POINTS;
  readonly username = signal('');
  readonly password = signal('');
  readonly busy = signal(false);
  readonly error = signal('');

  submit(): void {
    this.busy.set(true);
    this.error.set('');
    this.auth.login(this.username(), this.password()).subscribe({
      next: () => {
        const target = this.returnUrl();
        // Only pages of this console, never another site.
        void this.router.navigateByUrl(target?.startsWith('/') && !target.startsWith('//') ? target : '/');
      },
      error: (error: unknown) => {
        this.busy.set(false);
        this.password.set('');
        this.error.set(error instanceof HttpErrorResponse && error.status === 401 ? 'Username or password is wrong, or the account is locked.' : errorMessage(error));
      },
    });
  }
}
