import { ChangeDetectionStrategy, Component, ElementRef, computed, inject, input, output, signal } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { NavigationEnd, Router, RouterLink } from '@angular/router';
import { Observable, filter, forkJoin, map, of } from 'rxjs';
import { ApiClient, Page } from '../core/api-client';
import { CampaignDto, DeviceSummaryDto, ModelDto, NotificationDto } from '../core/api.models';
import { AuthService } from '../core/auth.service';
import { AsPipe, label, words } from '../core/format';
import { Loader } from '../core/loader';
import { Preferences, TranslatePipe } from '../core/preferences.service';
import { roleName } from '../core/roles';
import { SystemHealth } from '../core/system-health.service';
import { Feedback } from '../shared/dialogs';
import { Icon } from '../shared/icons';
import { Tip } from '../shared/tip';
import { Crumbs } from './crumbs.service';
import { NAVIGATION, initials, locate } from './navigation';

/** Where the page sits in the menu, with the name of the item on a detail page. */
@Component({
  selector: 'app-breadcrumbs',
  imports: [RouterLink, TranslatePipe, Icon],
  template: `
    <nav class="crumbs" [attr.aria-label]="'Breadcrumb' | tr">
      @for (c of items(); track $index; let last = $last) {
        @if (!last && c.link) {<a [routerLink]="c.link">{{ c.label | tr }}</a><app-icon class="sep" name="chevron-right" [size]="14" />}
        @else if (!last) {<span class="area">{{ c.label | tr }}</span><app-icon class="sep area" name="chevron-right" [size]="14" />}
        @else {<strong aria-current="page">{{ c.label | tr }}</strong>}
      }
    </nav>
  `,
  styles: `
    :host { display: block; }
    @media (max-width: 1180px) { .area { display: none; } }
    @media (max-width: 760px) { .crumbs > :not(strong) { display: none; } }
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class Breadcrumbs {
  private readonly router = inject(Router);
  private readonly crumbs = inject(Crumbs);
  private readonly url = signal(this.router.url);
  private readonly title = signal('');
  readonly items = computed(() => {
    const path = this.url().split('?')[0];
    const place = locate(path);
    const list: { label: string; link?: string }[] = [];
    if (place) {
      const parent = NAVIGATION.flatMap((s) => s.items).find((i) => i.link === place.item.parent);
      if (place.section.title) list.push({ label: place.section.title });
      if (parent) list.push({ label: parent.label, link: parent.link });
      list.push({ label: place.item.label, link: place.item.link });
      if (path !== place.item.link && (this.crumbs.name() || this.title())) {
        list.push({ label: this.crumbs.name() || this.title() });
      }
    } else if (this.title()) {
      list.push({ label: this.title() });
    }
    return list;
  });

  constructor() {
    const read = () => {
      let route = this.router.routerState.snapshot.root;
      while (route.firstChild) route = route.firstChild;
      this.title.set(route.title ?? '');
      this.url.set(this.router.url);
    };
    read();
    this.router.events.pipe(filter((e) => e instanceof NavigationEnd), takeUntilDestroyed()).subscribe(read);
  }
}

/** A button with a panel below it. The panel closes on a click outside, on Escape, and after a choice inside it. */
@Component({
  selector: 'app-dropdown',
  imports: [Icon, Tip, TranslatePipe],
  template: `
    <button type="button" class="trigger" [class.icon-btn]="kind() === 'icon'" [class.btn]="kind() === 'primary'" [class.primary]="kind() === 'primary'" [class.avatar-btn]="kind() === 'avatar'" [class.state-btn]="kind() === 'state'" [attr.aria-expanded]="open()" aria-haspopup="true" [attr.aria-label]="label() | tr" [appTip]="kind() === 'icon' && !open() ? label() : ''" (click)="toggle()">
      @if (kind() === 'avatar') {<span class="avatar">{{ initials() }}</span>}
      @else if (kind() === 'state') {<i [class]="tone()" aria-hidden="true"></i>}
      @else if (icon()) {<app-icon [name]="icon()" [size]="kind() === 'primary' ? 16 : 18" />}
      @if (kind() === 'primary' || kind() === 'state') {<span class="text">{{ label() | tr }}</span>}
      @if (count() > 0) {<span class="count" aria-hidden="true">{{ count() > 99 ? '99+' : count() }}</span>}
    </button>
    <div class="panel" [class.wide]="wide()" [hidden]="!open()" (click)="choose($event)"><ng-content /></div>
  `,
  styles: `
    .state-btn { display: inline-flex; align-items: center; gap: 8px; height: 32px; padding: 0 12px; border: 1px solid var(--line); border-radius: 20px; background: var(--surface); color: var(--text); font: 500 13px/1 var(--font); cursor: pointer; white-space: nowrap; transition: background .14s; }
    .state-btn:hover { background: var(--sunken); }
    i { width: 8px; height: 8px; border-radius: 50%; background: var(--fill-good); color: var(--fill-good); animation: pulse 2.4s infinite; }
    i.warning { background: var(--fill-warning); color: var(--fill-warning); }
    i.critical { background: var(--fill-critical); color: var(--fill-critical); }
    i.neutral { background: var(--fill-neutral); color: var(--fill-neutral); animation: none; }
    .btn { min-height: 32px; padding: 0 12px 0 10px; }
    @media (max-width: 1180px) { .state-btn .text { display: none; } .state-btn { padding: 0 11px; } }
    @media (max-width: 640px) { .btn .text { display: none; } .btn { padding: 0 8px; } .panel, .panel.wide { position: fixed; top: 62px; left: 12px; right: 12px; min-width: 0; max-width: none; } }
  `,
  host: { class: 'dropdown', '(document:click)': 'outside($event)', '(document:keydown.escape)': 'close()' },
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class Dropdown {
  private readonly host = inject<ElementRef<HTMLElement>>(ElementRef);
  readonly label = input.required<string>();
  readonly icon = input('');
  readonly kind = input<'icon' | 'primary' | 'avatar' | 'state'>('icon');
  readonly tone = input('');
  readonly initials = input('');
  readonly count = input(0);
  readonly wide = input(false);
  readonly opened = output<void>();
  readonly open = signal(false);

  toggle(): void {
    this.open.update((o) => !o);
    if (this.open()) this.opened.emit();
  }

  close(): void {
    this.open.set(false);
  }

  outside(event: Event): void {
    if (this.open() && !this.host.nativeElement.contains(event.target as Node)) this.close();
  }

  choose(event: Event): void {
    if ((event.target as HTMLElement).closest('a, button')) this.close();
  }
}

/** Is everything all right? The answer at a glance, and the checks behind it on click. */
@Component({
  selector: 'app-health-menu',
  imports: [Dropdown, Icon, RouterLink, TranslatePipe],
  template: `
    @if (auth.can('telemetry.read')) {
      <app-dropdown [label]="health.summary()" kind="state" [tone]="health.level()" [wide]="true">
        <div class="panel-head"><strong>{{ 'System Health' | tr }}</strong></div>
        @for (c of health.checks(); track c.name) {
          <a class="item" [routerLink]="c.link"><app-icon [class]="c.level" [name]="icons[c.level]" /><span><strong>{{ c.name | tr }}</strong><small>{{ c.text | tr }}</small></span></a>
        }
      </app-dropdown>
    }
  `,
  styles: `.item app-icon.good { color: var(--fill-good); } .item app-icon.warning { color: var(--fill-warning); } .item app-icon.critical { color: var(--fill-critical); }`,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class HealthMenu {
  readonly auth = inject(AuthService);
  readonly health = inject(SystemHealth);
  readonly icons = { good: 'check-circle', warning: 'warning', critical: 'alert-circle' };
}

interface CreateItem {
  label: string;
  link: string;
  icon: string;
  permission: string;
  text: string;
}

const CREATE: CreateItem[] = [
  { label: 'Upload Model', link: '/models/upload', icon: 'upload', permission: 'models.manage', text: 'Checked, packaged and signed for you' },
  { label: 'Create Deployment', link: '/deployments/new', icon: 'rocket', permission: 'deployments.manage', text: 'Send a model to devices in safe steps' },
  { label: 'Add Device', link: '/devices/add', icon: 'cpu', permission: 'devices.manage', text: 'Connect it and choose its first model' },
  { label: 'Create Device Group', link: '/devices/groups', icon: 'layers', permission: 'devices.manage', text: 'Devices of one site or production line' },
  { label: 'Add User', link: '/users', icon: 'users', permission: 'users.manage', text: 'Account with one or more roles' },
];

@Component({
  selector: 'app-create-menu',
  imports: [Dropdown, Icon, RouterLink, TranslatePipe],
  template: `
    @if (items().length) {
      <app-dropdown label="Create" icon="plus" kind="primary">
        @for (i of items(); track i.link) {
          <a class="item" [routerLink]="i.link"><app-icon [name]="i.icon" /><span><strong>{{ i.label | tr }}</strong><small>{{ i.text | tr }}</small></span></a>
        }
      </app-dropdown>
    }
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class CreateMenu {
  private readonly auth = inject(AuthService);
  readonly items = computed(() => CREATE.filter((i) => this.auth.can(i.permission)));
}

const PAGES: Record<string, string> = { Device: '/devices', DeploymentCampaign: '/deployments', Model: '/models' };
export const SEVERITY_ICONS: Record<string, string> = { Info: 'info', Warning: 'warning', Critical: 'alert-circle' };

/** The page a notification is about. */
export const pageOf = (n: NotificationDto): string | null => (n.entityType && n.entityId && PAGES[n.entityType] ? `${PAGES[n.entityType]}/${n.entityId}` : null);

@Component({
  selector: 'app-alerts-menu',
  imports: [Dropdown, Icon, RouterLink, AsPipe, TranslatePipe],
  template: `
    <app-dropdown label="Notifications" icon="bell" [count]="count()" [wide]="true" (opened)="latest.load()">
      <div class="panel-head"><strong>{{ 'Notifications' | tr }}</strong>@if (count() > 0) {<button type="button" class="btn link small" (click)="readAll()">{{ 'Mark All as Read' | tr }}</button>}</div>
      @if (latest.data(); as page) {
        @for (n of page.items; track n.id) {
          <a class="item alert" [routerLink]="target(n) || '/notifications'" (click)="read(n)">
            <app-icon [class]="n.severity" [name]="icons[n.severity]" />
            <span><strong>{{ n.title | as: 'plain' }}</strong><small>{{ n.message | as: 'plain' }}</small><small>{{ n.createdAt | as: 'ago' }}</small></span>
          </a>
        } @empty {<p class="panel-empty">{{ 'You are up to date.' | tr }}</p>}
      } @else {<p class="panel-empty">{{ 'Loading…' | tr }}</p>}
      <div class="panel-foot"><a class="item foot" routerLink="/notifications">{{ 'View All Notifications' | tr }}</a></div>
    </app-dropdown>
  `,
  styles: `.alert app-icon { margin-top: 2px; } .item app-icon.Warning { color: var(--fill-warning); } .item app-icon.Critical { color: var(--fill-critical); }`,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class AlertsMenu {
  private readonly api = inject(ApiClient);
  private readonly feedback = inject(Feedback);
  readonly count = input(0);
  readonly changed = output<void>();
  readonly icons = SEVERITY_ICONS;
  readonly target = pageOf;
  readonly latest = new Loader(() => this.api.get<Page<NotificationDto>>('notifications', { pageSize: 6, unreadOnly: true }));

  read(n: NotificationDto): void {
    if (!n.isRead) this.api.put(`notifications/${n.id}/read`).subscribe({ next: () => this.changed.emit(), error: () => undefined });
  }

  readAll(): void {
    this.api.put('notifications/read-all').subscribe({
      next: () => {
        this.latest.load();
        this.changed.emit();
      },
      error: (e) => this.feedback.failed(e),
    });
  }
}

@Component({
  selector: 'app-user-menu',
  imports: [Dropdown, Icon, RouterLink, TranslatePipe],
  template: `
    <app-dropdown [label]="auth.user()?.fullName || 'Account'" kind="avatar" [initials]="initials()">
      <div class="panel-head who-head"><span class="avatar big">{{ initials() }}</span><span><strong>{{ auth.user()?.fullName }}</strong><small>{{ roles() }}</small></span></div>
      <a class="item" routerLink="/account"><app-icon name="user" />{{ 'My Account' | tr }}</a>
      @if (auth.can('system.manage')) {<a class="item" routerLink="/settings"><app-icon name="settings" />{{ 'Settings' | tr }}</a>}
      <a class="item" routerLink="/help"><app-icon name="help" />{{ 'Help' | tr }}</a>
      <div class="pick" (click)="$event.stopPropagation()">
        <span><app-icon [name]="prefs.theme() === 'dark' ? 'moon' : 'sun'" />{{ 'Theme' | tr }}</span>
        <div class="tabs" role="radiogroup" [attr.aria-label]="'Theme' | tr">
          <button type="button" role="radio" [class.active]="prefs.theme() === 'light'" [attr.aria-checked]="prefs.theme() === 'light'" (click)="prefs.theme.set('light')">{{ 'Light' | tr }}</button>
          <button type="button" role="radio" [class.active]="prefs.theme() === 'dark'" [attr.aria-checked]="prefs.theme() === 'dark'" (click)="prefs.theme.set('dark')">{{ 'Dark' | tr }}</button>
        </div>
      </div>
      <div class="pick" (click)="$event.stopPropagation()">
        <span><app-icon name="globe" />{{ 'Language' | tr }}</span>
        <div class="tabs" role="radiogroup" [attr.aria-label]="'Language' | tr">
          <button type="button" role="radio" lang="en" [class.active]="prefs.language() === 'en'" [attr.aria-checked]="prefs.language() === 'en'" (click)="prefs.language.set('en')">English</button>
          <button type="button" role="radio" lang="hi" [class.active]="prefs.language() === 'hi'" [attr.aria-checked]="prefs.language() === 'hi'" (click)="prefs.language.set('hi')">हिन्दी</button>
        </div>
      </div>
      <div class="panel-foot"><button type="button" class="item" (click)="auth.logout()"><app-icon name="log-out" />{{ 'Sign Out' | tr }}</button></div>
    </app-dropdown>
  `,
  styles: `
    :host { margin-left: 6px; }
    .pick { display: flex; align-items: center; justify-content: space-between; gap: 18px; padding: 5px 6px 5px 10px; font-size: 13.5px; font-weight: 500; }
    .pick > span { display: flex; align-items: center; gap: 11px; }
    .pick app-icon { color: var(--muted); }
    .pick .tabs button { padding: 6px 10px; font-size: 12.5px; }
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class UserMenu {
  readonly auth = inject(AuthService);
  readonly prefs = inject(Preferences);
  readonly initials = computed(() => initials(this.auth.user()?.fullName ?? ''));
  readonly roles = computed(() => (this.auth.user()?.roles ?? []).map((role) => this.prefs.text(roleName(role))).join(', '));
}

interface Hit {
  label: string;
  text: string;
  link: string;
  icon: string;
}

interface HitGroup {
  name: string;
  hits: Hit[];
}

/** Finds devices, models, deployments and pages by name. Ctrl+K or / puts the cursor here. */
@Component({
  selector: 'app-global-search',
  imports: [Icon, TranslatePipe],
  template: `
    <div class="search" [class.open]="open()">
      <app-icon name="search" [size]="16" />
      <input #box type="search" [placeholder]="'Search' | tr" [attr.aria-label]="'Search devices, models, deployments' | tr" autocomplete="off" [value]="text()" (input)="type($any($event.target).value)" (focus)="open.set(text() !== '')" (keydown.enter)="first()" (keydown.escape)="close()" />
      <kbd aria-hidden="true">Ctrl K</kbd>
      @if (open()) {
        <div class="panel wide results" role="listbox">
          @for (g of groups(); track g.name) {
            <h3>{{ g.name | tr }}</h3>
            @for (h of g.hits; track h.link) {
              <button type="button" class="item" role="option" (click)="go(h.link)"><app-icon [name]="h.icon" /><span><strong>{{ h.label }}</strong><small>{{ h.text }}</small></span></button>
            }
          } @empty {<p class="panel-empty">{{ (searching() ? 'Searching…' : 'Nothing found. Try another name.') | tr }}</p>}
        </div>
      }
    </div>
  `,
  styles: `
    input { width: 250px; }
    @media (max-width: 1180px) { input { width: 190px; padding-right: 10px; } kbd { display: none; } }
  `,
  host: { '(document:click)': 'outside($event)', '(document:keydown)': 'shortcut($event)' },
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class GlobalSearch {
  private readonly api = inject(ApiClient);
  private readonly auth = inject(AuthService);
  private readonly router = inject(Router);
  private readonly preferences = inject(Preferences);
  private readonly host = inject<ElementRef<HTMLElement>>(ElementRef);
  readonly text = signal('');
  readonly open = signal(false);
  readonly searching = signal(false);
  readonly groups = signal<HitGroup[]>([]);
  private timer?: ReturnType<typeof setTimeout>;
  private round = 0;

  type(value: string): void {
    this.text.set(value);
    clearTimeout(this.timer);
    const query = value.trim();
    if (query.length < 2) {
      this.groups.set([]);
      this.open.set(false);
      return;
    }
    this.open.set(true);
    this.searching.set(true);
    this.timer = setTimeout(() => this.search(query), 250);
  }

  private search(query: string): void {
    const round = ++this.round;
    const tr = (text: string) => this.preferences.text(text);
    const pages = NAVIGATION.flatMap((s) => s.items)
      .filter((i) => (!i.permission || this.auth.can(i.permission)) && tr(i.label).toLowerCase().includes(query.toLowerCase()))
      .map<Hit>((i) => ({ label: tr(i.label), text: tr('Page'), link: i.link, icon: i.icon }));
    const call = <T>(allowed: boolean, path: string): Observable<Page<T> | null> => (allowed ? this.api.get<Page<T>>(path, { search: query, pageSize: 5 }) : of(null));
    forkJoin({
      devices: call<DeviceSummaryDto>(this.auth.can('devices.read'), 'devices'),
      models: call<ModelDto>(this.auth.can('models.read'), 'models'),
      deployments: call<CampaignDto>(this.auth.can('deployments.read'), 'deployments'),
    })
      .pipe(
        map((r) => [
          { name: 'Devices', hits: (r.devices?.items ?? []).map<Hit>((d) => ({ label: d.name, text: `${d.deviceCode} · ${tr(label(d.status))}`, link: `/devices/${d.id}`, icon: 'cpu' })) },
          { name: 'Models', hits: (r.models?.items ?? []).map<Hit>((m) => ({ label: m.name, text: m.latestVersion ? `${tr('Latest')} ${m.latestVersion}` : tr(words(m.status)), link: `/models/${m.id}`, icon: 'box' })) },
          { name: 'Deployments', hits: (r.deployments?.items ?? []).map<Hit>((c) => ({ label: c.name, text: `${c.modelName} ${c.version} · ${tr(label(c.status))}`, link: `/deployments/${c.id}`, icon: 'rocket' })) },
          { name: 'Pages', hits: pages.slice(0, 5) },
        ]),
      )
      .subscribe({
        next: (groups) => {
          if (round !== this.round) return;
          this.groups.set(groups.filter((g) => g.hits.length > 0));
          this.searching.set(false);
        },
        error: () => {
          this.groups.set(pages.length ? [{ name: 'Pages', hits: pages }] : []);
          this.searching.set(false);
        },
      });
  }

  first(): void {
    const hit = this.groups()[0]?.hits[0];
    if (hit) this.go(hit.link);
  }

  go(link: string): void {
    this.close();
    this.text.set('');
    void this.router.navigateByUrl(link);
  }

  close(): void {
    this.open.set(false);
  }

  outside(event: Event): void {
    if (this.open() && !this.host.nativeElement.contains(event.target as Node)) this.close();
  }

  shortcut(event: KeyboardEvent): void {
    const typing = ['INPUT', 'TEXTAREA', 'SELECT'].includes((event.target as HTMLElement).tagName) || (event.target as HTMLElement).isContentEditable;
    if (((event.ctrlKey || event.metaKey) && event.key.toLowerCase() === 'k') || (event.key === '/' && !typing)) {
      event.preventDefault();
      this.host.nativeElement.querySelector('input')?.focus();
    }
  }
}
