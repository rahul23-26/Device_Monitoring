import { HttpErrorResponse } from '@angular/common/http';
import { ChangeDetectionStrategy, Component, inject, input, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { Router } from '@angular/router';
import { errorMessage } from '../../core/api-client';
import { AuthService } from '../../core/auth.service';
import { TranslatePipe } from '../../core/preferences.service';

@Component({
  selector: 'app-login',
  imports: [FormsModule, TranslatePipe],
  template: `
    <main>
      <form class="card" (ngSubmit)="submit()">
        <img src="favicon.svg" alt="" width="44" height="44" />
        <h1>{{ 'Edge AI Console' | tr }}</h1>
        <p class="muted">Deploy, monitor and roll back AI models on edge devices.</p>
        @if (error()) {
          <div class="form-error" role="alert">{{ error() }}</div>
        }
        <label class="field"><span>{{ 'Username' | tr }}</span><input name="username" autocomplete="username" required [(ngModel)]="username" /></label>
        <label class="field"><span>{{ 'Password' | tr }}</span><input name="password" type="password" autocomplete="current-password" required [(ngModel)]="password" /></label>
        <button type="submit" class="btn primary" [disabled]="busy() || !username() || !password()">{{ busy() ? 'Signing in…' : ('Sign in' | tr) }}</button>
      </form>
    </main>
  `,
  styles: `
    main { min-height: 100vh; display: grid; place-items: center; padding: 20px; background: var(--nav); }
    form { width: min(380px, 100%); padding: 28px; }
    h1 { margin: 12px 0 4px; }
    .btn { width: 100%; min-height: 40px; }
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class Login {
  private readonly auth = inject(AuthService);
  private readonly router = inject(Router);
  readonly returnUrl = input<string>();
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
