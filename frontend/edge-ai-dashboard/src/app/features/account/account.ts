import { ChangeDetectionStrategy, Component, computed, inject, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { ApiClient, errorMessage } from '../../core/api-client';
import { AuthService } from '../../core/auth.service';
import { Feedback } from '../../shared/dialogs';
import { PageHeader } from '../../shared/ui';

@Component({
  selector: 'app-account',
  imports: [FormsModule, PageHeader],
  template: `
    <app-page-header heading="My account" />
    <div class="grid">
      <section class="card">
        <h2>Profile</h2>
        <dl class="facts">
          <dt>Name</dt><dd>{{ auth.user()?.fullName }}</dd>
          <dt>Username</dt><dd>{{ auth.user()?.username }}</dd>
          <dt>Email</dt><dd>{{ auth.user()?.email }}</dd>
          <dt>Roles</dt><dd>{{ auth.user()?.roles?.join(', ') }}</dd>
          <dt>Permissions</dt><dd>{{ auth.user()?.permissions?.join(', ') }}</dd>
        </dl>
      </section>
      <section class="card">
        <h2>Change password</h2>
        <form (ngSubmit)="change()">
          @if (error()) {
            <div class="form-error" role="alert">{{ error() }}</div>
          }
          <label class="field"><span>Current password</span><input type="password" name="current" autocomplete="current-password" required [(ngModel)]="current" /></label>
          <label class="field"><span>New password</span><input type="password" name="next" autocomplete="new-password" required [(ngModel)]="next" /><small>At least 12 characters with upper case, lower case and a digit.</small></label>
          <label class="field"><span>Repeat new password</span><input type="password" name="repeat" autocomplete="new-password" required [(ngModel)]="repeat" /></label>
          <button class="btn primary" [disabled]="!ready()">Change password</button>
        </form>
      </section>
    </div>
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class Account {
  readonly auth = inject(AuthService);
  private readonly api = inject(ApiClient);
  private readonly feedback = inject(Feedback);
  readonly current = signal('');
  readonly next = signal('');
  readonly repeat = signal('');
  readonly error = signal('');
  readonly ready = computed(() => this.current() !== '' && this.next().length >= 12 && this.next() === this.repeat());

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
