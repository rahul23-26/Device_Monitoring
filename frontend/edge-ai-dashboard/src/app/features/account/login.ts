import { HttpErrorResponse } from '@angular/common/http';
import { ChangeDetectionStrategy, Component, inject, input, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { Router } from '@angular/router';
import { errorMessage } from '../../core/api-client';
import { AuthService } from '../../core/auth.service';
import { Preferences, TranslatePipe } from '../../core/preferences.service';
import { Icon } from '../../shared/icons';

const POINTS = [
  { icon: 'shield', title: 'Trusted Models', text: 'Every model is signed and checked again on every device.' },
  { icon: 'rocket', title: 'Safe Deployments', text: 'A few devices first. The others follow only when those stay healthy.' },
  { icon: 'undo', title: 'Automatic Rollback', text: 'A faulty version is replaced within two minutes, without anyone stepping in.' },
  { icon: 'activity', title: 'Live Monitoring', text: 'Speed, errors, health and drift of the whole fleet in one place.' },
];

@Component({
  selector: 'app-login',
  imports: [FormsModule, TranslatePipe, Icon],
  template: `
    <main class="login">
      <section class="brand-pane">
        <svg class="mesh" viewBox="0 0 600 600" aria-hidden="true">
          <g fill="none" stroke="currentColor" stroke-width="1"><path d="M300 300 120 150M300 300 470 120M300 300 520 330M300 300 420 500M300 300 180 470M300 300 80 320M120 150 80 320M470 120 520 330M420 500 180 470" /></g>
          <g class="nodes"><circle cx="120" cy="150" r="7" /><circle cx="470" cy="120" r="7" /><circle cx="520" cy="330" r="7" /><circle cx="420" cy="500" r="7" /><circle cx="180" cy="470" r="7" /><circle cx="80" cy="320" r="7" /></g>
          <circle class="hub" cx="300" cy="300" r="26" /><circle class="ring" cx="300" cy="300" r="44" />
        </svg>
        <div class="brand-top"><img src="favicon.svg" alt="" width="38" height="38" /><span><strong>Edge AI</strong><small>{{ 'Deployment Framework' | tr }}</small></span></div>
        <div class="pitch">
          <h1>{{ 'AI models on every device. Safe, signed, under control.' | tr }}</h1>
          <p>{{ 'Package, deploy and monitor AI at the edge from one place.' | tr }}</p>
          <ul class="points">
            @for (p of points; track p.title) {
              <li><span class="point-icon"><app-icon [name]="p.icon" [size]="19" /></span><span><strong>{{ p.title | tr }}</strong><small>{{ p.text | tr }}</small></span></li>
            }
          </ul>
        </div>
        <small class="foot">Universal Edge AI Deployment Framework · SARJAN 2.0, Use Case 31</small>
      </section>
      <section class="form-pane">
        <form (ngSubmit)="submit()">
          <h2>{{ 'Welcome back' | tr }}</h2>
          <p class="muted">{{ 'Sign in with the account your administrator gave you.' | tr }}</p>
          @if (error()) {
            <div class="form-error" role="alert"><app-icon name="alert-circle" /><span>{{ error() | tr }}</span></div>
          }
          <label class="field"><span>{{ 'Username' | tr }}</span><input name="username" autocomplete="username" required [(ngModel)]="username" /></label>
          <label class="field"><span>{{ 'Password' | tr }}</span><span class="secret"><input name="password" [type]="visible() ? 'text' : 'password'" autocomplete="current-password" required [(ngModel)]="password" /><button type="button" class="icon-btn" [attr.aria-label]="(visible() ? 'Hide password' : 'Show password') | tr" [attr.aria-pressed]="visible()" (click)="visible.set(!visible())"><app-icon name="eye" [size]="16" /></button></span></label>
          <button type="submit" class="btn primary large" [disabled]="busy() || !username() || !password()">@if (busy()) {<app-icon name="loader" [size]="16" [spin]="true" />}{{ (busy() ? 'Signing in…' : 'Sign In') | tr }}</button>
          <p class="support"><app-icon name="lock" [size]="13" />{{ 'Five wrong passwords lock the account for 15 minutes.' | tr }}</p>
        </form>
        <button type="button" class="btn link language" (click)="prefs.language.set(prefs.language() === 'en' ? 'hi' : 'en')"><app-icon name="globe" [size]="15" />{{ prefs.language() === 'en' ? 'हिन्दी' : 'English' }}</button>
      </section>
    </main>
  `,
  styles: `
    .login { min-height: 100vh; display: grid; grid-template-columns: minmax(0, 1.15fr) minmax(0, 1fr); }
    .brand-pane { position: relative; overflow: hidden; background: linear-gradient(155deg, #14245a 0%, #0b1533 48%, #0a1128 100%); color: #b9c4e0; padding: 40px 56px 32px; display: flex; flex-direction: column; justify-content: space-between; gap: 28px; }
    .brand-pane > *:not(.mesh) { position: relative; }
    .mesh { position: absolute; width: 620px; right: -170px; top: -110px; color: #6d86e0; opacity: .34; }
    .nodes circle { fill: #8fa4f2; }
    .hub { fill: #5a6cf0; }
    .ring { fill: none; stroke: #5a6cf0; stroke-width: 1.5; opacity: .6; transform-origin: 300px 300px; animation: ring 3.6s ease-out infinite; }
    @keyframes ring { from { transform: scale(.7); opacity: .8; } to { transform: scale(2.4); opacity: 0; } }
    .brand-top { display: flex; align-items: center; gap: 12px; }
    .brand-top span { display: grid; }
    .brand-top strong { color: #fff; font-size: 17px; line-height: 1.2; letter-spacing: -.01em; }
    .brand-top small { color: #9aa9cf; font-size: 12.5px; }
    .pitch h1 { color: #fff; font-size: 38px; line-height: 1.16; letter-spacing: -.028em; max-width: 15ch; margin-bottom: 14px; }
    .pitch p { font-size: 16px; max-width: 46ch; margin: 0 0 34px; }
    .points { list-style: none; margin: 0; padding: 0; display: grid; gap: 20px 28px; grid-template-columns: repeat(auto-fit, minmax(230px, 1fr)); max-width: 640px; }
    .points li { display: flex; gap: 13px; align-items: flex-start; }
    .points li > span:last-child { display: grid; gap: 2px; }
    .points strong { color: #fff; font-size: 14px; }
    .points small { font-size: 13px; line-height: 1.45; }
    .point-icon { display: grid; place-items: center; width: 38px; height: 38px; border-radius: 11px; background: rgb(255 255 255 / 8%); color: #a9b8ff; flex: none; }
    .foot { color: #8494bd; font-size: 12.5px; }
    .form-pane { position: relative; display: grid; place-items: center; padding: 32px 24px; background: var(--surface); }
    form { width: min(380px, 100%); animation: enter .4s var(--ease) both; }
    form h2 { font-size: 26px; letter-spacing: -.02em; margin-bottom: 4px; }
    form > .muted { margin: 0 0 26px; }
    form .btn.large { width: 100%; margin-top: 8px; }
    form .support { display: flex; align-items: center; gap: 7px; margin: 18px 0 0; }
    .field input { min-height: 42px; }
    .secret { position: relative; display: block; }
    .secret input { width: 100%; padding-right: 44px; }
    .secret .icon-btn { position: absolute; right: 5px; top: 5px; }
    .language { position: absolute; top: 24px; right: 28px; }
    @media (max-width: 900px) {
      .login { grid-template-columns: minmax(0, 1fr); grid-template-rows: auto 1fr; }
      .brand-pane { padding: 22px 24px; }
      .pitch, .foot, .mesh { display: none; }
      .language { top: 12px; right: 12px; }
    }
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class Login {
  private readonly auth = inject(AuthService);
  private readonly router = inject(Router);
  readonly prefs = inject(Preferences);
  readonly returnUrl = input<string>();
  readonly points = POINTS;
  readonly username = signal('');
  readonly password = signal('');
  readonly visible = signal(false);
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
