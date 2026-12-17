import { ChangeDetectionStrategy, Component, computed, inject, signal } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { NavigationEnd, Router, RouterLink, RouterLinkActive, RouterOutlet } from '@angular/router';
import { filter } from 'rxjs';
import { ApiClient } from '../core/api-client';
import { AuthService } from '../core/auth.service';
import { Feature, Features } from '../core/features.service';
import { Loader } from '../core/loader';
import { Preferences, TranslatePipe } from '../core/preferences.service';

interface NavItem {
  label: string;
  link: string;
  permission?: string;
  exact?: boolean;
  feature?: Feature;
}

const NAVIGATION: { title: string; items: NavItem[] }[] = [
  { title: 'Overview', items: [{ label: 'Dashboard', link: '/', permission: 'telemetry.read', exact: true }] },
  {
    title: 'Models',
    items: [
      { label: 'Model registry', link: '/models', permission: 'models.read', exact: true },
      { label: 'Upload and package', link: '/models/upload', permission: 'models.manage' },
    ],
  },
  {
    title: 'Devices',
    items: [
      { label: 'Device inventory', link: '/devices', permission: 'devices.read', exact: true },
      { label: 'Device groups', link: '/devices/groups', permission: 'devices.read' },
      { label: 'Enrolment', link: '/devices/enrolment', permission: 'devices.read' },
    ],
  },
  {
    title: 'Deployments',
    items: [
      { label: 'Campaigns', link: '/deployments', permission: 'deployments.read', exact: true },
      { label: 'Approvals', link: '/approvals', permission: 'deployments.read', feature: 'approval' },
      { label: 'Rollback history', link: '/deployments/rollbacks', permission: 'deployments.read' },
    ],
  },
  {
    title: 'Monitoring',
    items: [
      { label: 'Edge telemetry', link: '/telemetry', permission: 'telemetry.read' },
      { label: 'Model performance', link: '/performance', permission: 'telemetry.read' },
      { label: 'Drift monitoring', link: '/drift', permission: 'telemetry.read' },
      { label: 'Anomaly review', link: '/reviews', permission: 'telemetry.read', feature: 'anomaly_review' },
      { label: 'Reports', link: '/reports', feature: 'reports' },
    ],
  },
  {
    title: 'Administration',
    items: [
      { label: 'Users and roles', link: '/users', permission: 'users.read' },
      { label: 'Organisations', link: '/organisations', permission: 'users.read' },
      { label: 'Audit log', link: '/audit', permission: 'audit.read' },
      { label: 'System configuration', link: '/settings', permission: 'system.manage' },
      { label: 'Connected systems', link: '/connections', permission: 'system.manage', feature: 'webhooks' },
      { label: 'Background jobs', link: '/jobs', permission: 'system.manage' },
    ],
  },
];

@Component({
  selector: 'app-shell',
  imports: [RouterOutlet, RouterLink, RouterLinkActive, TranslatePipe],
  template: `
    <a class="skip" href="#content" (click)="$event.preventDefault(); content.focus()">Skip to content</a>
    <aside [class.open]="menu()">
      <a class="brand" routerLink="/"><img src="favicon.svg" alt="" width="28" height="28" /> {{ 'Edge AI Console' | tr }}</a>
      <nav aria-label="Main">
        @for (section of sections(); track section.title) {
          <h2>{{ section.title | tr }}</h2>
          @for (item of section.items; track item.link) {
            <a [routerLink]="item.link" routerLinkActive="active" ariaCurrentWhenActive="page" [routerLinkActiveOptions]="{ exact: !!item.exact }">{{ item.label | tr }}</a>
          }
        }
      </nav>
    </aside>
    @if (menu()) {
      <div class="veil" (click)="menu.set(false)"></div>
    }
    <div class="main">
      <div class="topbar">
        <button type="button" class="btn small menu" [attr.aria-expanded]="menu()" (click)="menu.set(!menu())">Menu</button>
        <span class="space"></span>
        <select aria-label="Language" (change)="preferences.language.set($any($event.target).value)">
          <option value="en" [selected]="preferences.language() === 'en'">English</option>
          <option value="hi" lang="hi" [selected]="preferences.language() === 'hi'">हिन्दी</option>
        </select>
        <button type="button" class="btn small" (click)="preferences.theme.set(preferences.theme() === 'dark' ? 'light' : 'dark')">{{ preferences.theme() === 'dark' ? 'Light' : 'Dark' }} theme</button>
        <a class="btn small" routerLink="/notifications">{{ 'Notifications' | tr }} @if (unread.data()) {<span class="count">{{ unread.data() }}</span>}</a>
        <a class="btn small" routerLink="/help">{{ 'Help' | tr }}</a>
        <a class="btn small" routerLink="/account">{{ auth.user()?.fullName }}</a>
        <button type="button" class="btn small" (click)="auth.logout()">{{ 'Sign out' | tr }}</button>
      </div>
      <main id="content" #content tabindex="-1"><router-outlet /></main>
    </div>
  `,
  styleUrl: './shell.scss',
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class Shell {
  readonly auth = inject(AuthService);
  readonly preferences = inject(Preferences);
  private readonly features = inject(Features);
  private readonly api = inject(ApiClient);
  readonly menu = signal(false);
  readonly unread = new Loader(() => this.api.get<number>('notifications/unread-count')).load().every(30);
  readonly sections = computed(() =>
    NAVIGATION.map((s) => ({ ...s, items: s.items.filter((i) => (!i.permission || this.auth.can(i.permission)) && (!i.feature || this.features.on(i.feature))) })).filter((s) => s.items.length > 0),
  );

  constructor() {
    this.features.load();
    inject(Router).events.pipe(filter((e) => e instanceof NavigationEnd), takeUntilDestroyed()).subscribe(() => {
      this.menu.set(false);
      this.unread.load();
    });
  }
}
