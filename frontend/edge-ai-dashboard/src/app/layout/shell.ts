import { ChangeDetectionStrategy, Component, computed, inject, signal } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { NavigationEnd, Router, RouterLink, RouterLinkActive, RouterOutlet } from '@angular/router';
import { filter } from 'rxjs';
import { ApiClient, Page } from '../core/api-client';
import { AuthService } from '../core/auth.service';
import { Features } from '../core/features.service';
import { words } from '../core/format';
import { Loader } from '../core/loader';
import { Preferences, TranslatePipe } from '../core/preferences.service';
import { Icon } from '../shared/icons';
import { Crumbs } from './crumbs.service';
import { NAVIGATION, initials } from './navigation';
import { AlertsMenu, Breadcrumbs, CreateMenu, GlobalSearch, UserMenu } from './topbar';

@Component({
  selector: 'app-shell',
  imports: [RouterOutlet, RouterLink, RouterLinkActive, TranslatePipe, Icon, Breadcrumbs, GlobalSearch, CreateMenu, AlertsMenu, UserMenu],
  template: `
    <a class="skip" href="#content" (click)="$event.preventDefault(); content.focus()">Skip to content</a>
    <aside [class.open]="menu()" [class.collapsed]="collapsed()">
      <a class="brand" routerLink="/" [title]="'Edge AI Console' | tr">
        <img src="favicon.svg" alt="" width="30" height="30" />
        <span class="brand-text"><strong>Edge AI</strong><small>{{ 'Console' | tr }}</small></span>
      </a>
      <nav aria-label="Main">
        @for (section of sections(); track section.title) {
          <h2>{{ section.title | tr }}</h2>
          @for (item of section.items; track item.link) {
            <a [routerLink]="item.link" routerLinkActive="active" ariaCurrentWhenActive="page" [routerLinkActiveOptions]="{ exact: !!item.exact }" [attr.title]="collapsed() ? (item.label | tr) : null">
              <app-icon [name]="item.icon" />
              <span class="label">{{ item.label | tr }}</span>
              @if (item.link === '/approvals' && pending() > 0) {<span class="pill">{{ pending() }}</span>}
            </a>
          }
        }
      </nav>
      <div class="side-foot">
        <a class="who" routerLink="/account" [attr.title]="auth.user()?.fullName">
          <span class="avatar">{{ initials() }}</span>
          <span class="who-text"><strong>{{ auth.user()?.fullName }}</strong><small>{{ roles() }}</small></span>
        </a>
        <button type="button" class="collapse" (click)="toggleSidebar()" [attr.aria-label]="sidebarLabel() | tr" [title]="sidebarLabel() | tr">
          <app-icon [name]="collapsed() ? 'chevrons-right' : 'chevrons-left'" />
        </button>
      </div>
    </aside>
    @if (menu()) {
      <div class="veil" (click)="menu.set(false)"></div>
    }
    <div class="main">
      <header class="topbar">
        <button type="button" class="icon-btn menu" [attr.aria-expanded]="menu()" aria-label="Menu" (click)="menu.set(!menu())"><app-icon name="menu" /></button>
        <app-breadcrumbs />
        <span class="space"></span>
        <app-global-search />
        <app-create-menu />
        <app-alerts-menu [count]="unread.data() ?? 0" (changed)="unread.load()" />
        <a class="icon-btn" routerLink="/help" [title]="'Help' | tr" [attr.aria-label]="'Help' | tr"><app-icon name="help" /></a>
        <button type="button" class="icon-btn" (click)="toggleTheme()" [title]="themeLabel() | tr" [attr.aria-label]="themeLabel() | tr"><app-icon [name]="preferences.theme() === 'dark' ? 'sun' : 'moon'" /></button>
        <label class="lang" [title]="'Language' | tr">
          <app-icon name="globe" [size]="16" />
          <select aria-label="Language" (change)="preferences.language.set($any($event.target).value)">
            <option value="en" [selected]="preferences.language() === 'en'">EN</option>
            <option value="hi" lang="hi" [selected]="preferences.language() === 'hi'">हिं</option>
          </select>
        </label>
        <app-user-menu />
      </header>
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
  private readonly crumbs = inject(Crumbs);
  readonly menu = signal(false);
  readonly collapsed = computed(() => this.preferences.sidebar() === 'collapsed');
  readonly sidebarLabel = computed(() => (this.collapsed() ? 'Expand menu' : 'Collapse menu'));
  readonly themeLabel = computed(() => (this.preferences.theme() === 'dark' ? 'Light theme' : 'Dark theme'));
  readonly unread = new Loader(() => this.api.get<number>('notifications/unread-count')).load().every(30);
  readonly approvals = new Loader(() => this.api.get<Page<unknown>>('approvals', { status: 'Pending', pageSize: 1 }));
  readonly pending = computed(() => (this.features.on('approval') ? (this.approvals.data()?.totalCount ?? 0) : 0));
  readonly initials = computed(() => initials(this.auth.user()?.fullName ?? ''));
  readonly roles = computed(() => (this.auth.user()?.roles ?? []).map(words).join(', '));
  readonly sections = computed(() =>
    NAVIGATION.map((s) => ({ ...s, items: s.items.filter((i) => (!i.permission || this.auth.can(i.permission)) && (!i.feature || this.features.on(i.feature))) })).filter((s) => s.items.length > 0),
  );

  constructor() {
    this.features.load();
    if (this.auth.can('deployments.read')) {
      this.approvals.load().every(30);
    }
    inject(Router).events.pipe(filter((e) => e instanceof NavigationEnd), takeUntilDestroyed()).subscribe(() => {
      this.menu.set(false);
      this.crumbs.clear();
      this.unread.load();
      if (this.auth.can('deployments.read')) this.approvals.load();
    });
  }

  toggleSidebar(): void {
    this.preferences.sidebar.set(this.collapsed() ? 'open' : 'collapsed');
  }

  toggleTheme(): void {
    this.preferences.theme.set(this.preferences.theme() === 'dark' ? 'light' : 'dark');
  }
}
