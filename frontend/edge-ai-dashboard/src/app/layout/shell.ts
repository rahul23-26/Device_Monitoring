import { ChangeDetectionStrategy, Component, DestroyRef, computed, inject, signal } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { NavigationEnd, Router, RouterLink, RouterOutlet } from '@angular/router';
import { filter } from 'rxjs';
import { ApiClient, Page } from '../core/api-client';
import { AuthService } from '../core/auth.service';
import { Features } from '../core/features.service';
import { Loader } from '../core/loader';
import { Preferences, TranslatePipe } from '../core/preferences.service';
import { roleName } from '../core/roles';
import { SystemHealth } from '../core/system-health.service';
import { Chat } from '../features/assistant/chat';
import { Icon } from '../shared/icons';
import { Tip } from '../shared/tip';
import { Crumbs } from './crumbs.service';
import { EnvironmentIndicator, EnvironmentState } from './environment';
import { NAVIGATION, NavItem, initials, locate } from './navigation';
import { AlertsMenu, Breadcrumbs, CreateMenu, GlobalSearch, HealthMenu, UserMenu } from './topbar';

@Component({
  selector: 'app-shell',
  imports: [RouterOutlet, RouterLink, TranslatePipe, Icon, Tip, Breadcrumbs, GlobalSearch, EnvironmentIndicator, HealthMenu, CreateMenu, AlertsMenu, UserMenu, Chat],
  template: `
    <a class="skip" href="#content" (click)="$event.preventDefault(); content.focus()">{{ 'Skip to content' | tr }}</a>
    <aside [class.open]="menu()" [class.collapsed]="collapsed()">
      <a class="brand" routerLink="/" aria-label="Edge AI">
        <img src="favicon.svg" alt="" width="32" height="32" />
        <span class="brand-text"><strong>Edge AI</strong><small>{{ 'Deployment Framework' | tr }}</small></span>
      </a>
      <nav [attr.aria-label]="'Main' | tr">
        @for (section of sections(); track section.title) {
          @if (section.title) {<h2>{{ section.title | tr }}</h2>}
          @for (item of section.items; track item.link) {
            <a [routerLink]="item.link" [class.active]="item.link === active()" [attr.aria-current]="item.link === active() ? 'page' : null" [appTip]="collapsed() && !menu() ? item.label : ''" tipSide="right">
              <app-icon [name]="item.icon" />
              <span class="label">{{ item.label | tr }}</span>
              @if (item.link === '/approvals' && pending() > 0) {<span class="pill">{{ pending() }}</span>}
            </a>
          }
        }
      </nav>
      <div class="side-foot">
        <a class="who" routerLink="/account" [appTip]="collapsed() ? (auth.user()?.fullName ?? '') : ''" tipSide="right">
          <span class="avatar">{{ initials() }}</span>
          <span class="who-text"><strong>{{ auth.user()?.fullName }}</strong><small>{{ roles() }}</small></span>
        </a>
      </div>
    </aside>
    @if (menu()) {
      <div class="veil" (click)="menu.set(false)"></div>
    }
    <div class="main">
      <header class="topbar">
        <button type="button" class="icon-btn menu" [attr.aria-expanded]="menu()" [attr.aria-label]="'Menu' | tr" (click)="menu.set(!menu())"><app-icon name="menu" /></button>
        <button type="button" class="icon-btn collapse" [attr.aria-expanded]="!collapsed()" [attr.aria-label]="sidebarLabel() | tr" [appTip]="sidebarLabel()" (click)="toggleSidebar()"><app-icon name="sidebar" /></button>
        <app-breadcrumbs />
        <span class="space"></span>
        <app-global-search />
        <app-environment />
        <app-health-menu />
        <app-create-menu />
        <app-alerts-menu [count]="unread.data() ?? 0" (changed)="unread.load()" />
        <app-user-menu />
      </header>
      <main id="content" #content tabindex="-1"><router-outlet /></main>
    </div>
    <app-chat />
  `,
  styleUrl: './shell.scss',
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class Shell {
  readonly auth = inject(AuthService);
  private readonly preferences = inject(Preferences);
  private readonly features = inject(Features);
  private readonly api = inject(ApiClient);
  private readonly crumbs = inject(Crumbs);
  private readonly router = inject(Router);
  private readonly path = signal(this.router.url.split('?')[0]);
  readonly menu = signal(false);
  readonly collapsed = computed(() => this.preferences.sidebar() === 'collapsed');
  readonly sidebarLabel = computed(() => (this.collapsed() ? 'Expand menu' : 'Collapse menu'));
  readonly unread = new Loader(() => this.api.get<number>('notifications/unread-count')).load().every(30);
  readonly approvals = new Loader(() => this.api.get<Page<unknown>>('approvals', { status: 'Pending', pageSize: 1 }));
  readonly pending = computed(() => (this.features.on('approval') ? (this.approvals.data()?.totalCount ?? 0) : 0));
  readonly initials = computed(() => initials(this.auth.user()?.fullName ?? ''));
  readonly roles = computed(() => (this.auth.user()?.roles ?? []).map((role) => this.preferences.text(roleName(role))).join(', '));
  readonly sections = computed(() => {
    const allowed = NAVIGATION.map((s) => ({ ...s, items: s.items.filter((i) => this.allowed(i)) }));
    const links = new Set(allowed.flatMap((s) => s.items).map((i) => i.link));
    return allowed.map((s) => ({ ...s, items: s.items.filter((i) => !i.parent || !links.has(i.parent)) })).filter((s) => s.items.length > 0);
  });
  /** The entry of the menu to mark: the page itself, or the page it belongs to. */
  readonly active = computed(() => {
    const item = locate(this.path())?.item;
    const shown = this.sections().flatMap((s) => s.items);
    return shown.some((i) => i.link === item?.link) ? item?.link : item?.parent;
  });

  constructor() {
    this.features.load();
    const health = inject(SystemHealth);
    health.start();
    const environment = inject(EnvironmentState);
    environment.start();
    inject(DestroyRef).onDestroy(() => {
      health.stop();
      environment.stop();
    });
    if (this.auth.can('deployments.read')) {
      this.approvals.load().every(30);
    }
    this.router.events.pipe(filter((e) => e instanceof NavigationEnd), takeUntilDestroyed()).subscribe((e) => {
      this.path.set(e.urlAfterRedirects.split('?')[0]);
      this.menu.set(false);
      this.crumbs.clear();
      this.unread.load();
      if (this.auth.can('deployments.read')) this.approvals.load();
    });
  }

  toggleSidebar(): void {
    this.preferences.sidebar.set(this.collapsed() ? 'open' : 'collapsed');
  }

  private allowed(item: NavItem): boolean {
    return (!item.permission || this.auth.can(item.permission)) && (!item.feature || this.features.on(item.feature));
  }
}
