import { ChangeDetectionStrategy, Component, ElementRef, computed, inject, input, output, signal } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { NavigationEnd, Router, RouterLink } from '@angular/router';
import { Observable, filter, forkJoin, map, of } from 'rxjs';
import { ApiClient, Page } from '../core/api-client';
import { CampaignDto, DeviceSummaryDto, ModelDto, NotificationDto } from '../core/api.models';
import { AuthService } from '../core/auth.service';
import { AsPipe, words } from '../core/format';
import { Loader } from '../core/loader';
import { Preferences, TranslatePipe } from '../core/preferences.service';
import { Feedback } from '../shared/dialogs';
import { Icon } from '../shared/icons';
import { Badge } from '../shared/ui';
import { Crumbs } from './crumbs.service';
import { NAVIGATION, initials, locate } from './navigation';

/** Where the page sits in the menu, with the name of the item on a detail page. */
@Component({
  selector: 'app-breadcrumbs',
  imports: [RouterLink, TranslatePipe],
  template: `
    <nav class="crumbs" aria-label="Breadcrumb">
      @for (c of items(); track $index; let last = $last) {
        @if (!last && c.link) {<a [routerLink]="c.link">{{ c.label | tr }}</a><span class="sep" aria-hidden="true">›</span>}
        @else if (!last) {<span>{{ c.label | tr }}</span><span class="sep" aria-hidden="true">›</span>}
        @else {<strong aria-current="page">{{ c.label | tr }}</strong>}
      }
    </nav>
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
      list.push({ label: place.section.title });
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
  imports: [Icon, TranslatePipe],
  template: `
    <button type="button" class="trigger" [class.icon-btn]="kind() === 'icon'" [class.btn]="kind() !== 'icon' && kind() !== 'avatar'" [class.primary]="kind() === 'primary'" [class.avatar-btn]="kind() === 'avatar'" [attr.aria-expanded]="open()" aria-haspopup="true" [attr.aria-label]="label() | tr" [title]="label() | tr" (click)="toggle()">
      @if (kind() === 'avatar') {<span class="avatar">{{ initials() }}</span>}
      @else if (icon()) {<app-icon [name]="icon()" />}
      @if (kind() === 'primary' || kind() === 'button') {<span class="text">{{ label() | tr }}</span><app-icon name="chevron-down" [size]="14" />}
      @if (count() > 0) {<span class="count" aria-hidden="true">{{ count() > 99 ? '99+' : count() }}</span>}
    </button>
    <div class="panel" [class.wide]="wide()" [hidden]="!open()" (click)="choose($event)"><ng-content /></div>
  `,
  host: { class: 'dropdown', '(document:click)': 'outside($event)', '(document:keydown.escape)': 'close()' },
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class Dropdown {
  private readonly host = inject<ElementRef<HTMLElement>>(ElementRef);
  readonly label = input.required<string>();
  readonly icon = input('');
  readonly kind = input<'icon' | 'button' | 'primary' | 'avatar'>('icon');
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

interface CreateItem {
  label: string;
  link: string;
  icon: string;
  permission: string;
  text: string;
}

const CREATE: CreateItem[] = [
  { label: 'Upload model version', link: '/models/upload', icon: 'upload', permission: 'models.manage', text: 'ONNX or TFLite file, packaged and signed' },
  { label: 'New campaign', link: '/deployments/new', icon: 'rocket', permission: 'deployments.manage', text: 'Roll a released version out in stages' },
  { label: 'Add device', link: '/devices/add', icon: 'cpu', permission: 'devices.manage', text: 'Start file for the agent, and the first model' },
  { label: 'New device group', link: '/devices/groups', icon: 'layers', permission: 'devices.manage', text: 'Devices of one site or line' },
  { label: 'New user', link: '/users', icon: 'users', permission: 'users.manage', text: 'Account with one or more roles' },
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

@Component({
  selector: 'app-alerts-menu',
  imports: [Dropdown, Badge, RouterLink, AsPipe, TranslatePipe],
  template: `
    <app-dropdown label="Alerts" icon="bell" [count]="count()" [wide]="true" (opened)="latest.load()">
      <div class="panel-head"><strong>{{ 'Alerts' | tr }}</strong>@if (count() > 0) {<button type="button" class="btn link small" (click)="readAll()">{{ 'Mark all as read' | tr }}</button>}</div>
      @if (latest.data(); as page) {
        @for (n of page.items; track n.id) {
          <a class="item alert" [routerLink]="target(n) || '/notifications'" (click)="read(n)">
            <app-badge [value]="n.severity" />
            <span><strong>{{ n.title }}</strong><small>{{ n.message }}</small><small class="muted">{{ n.createdAt | as: 'ago' }}</small></span>
          </a>
        } @empty {<p class="panel-empty">{{ 'No new alerts' | tr }}</p>}
      } @else {<p class="panel-empty">…</p>}
      <a class="item foot" routerLink="/notifications">{{ 'View all notifications' | tr }}</a>
    </app-dropdown>
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class AlertsMenu {
  private readonly api = inject(ApiClient);
  private readonly feedback = inject(Feedback);
  readonly count = input(0);
  readonly changed = output<void>();
  readonly latest = new Loader(() => this.api.get<Page<NotificationDto>>('notifications', { pageSize: 6, unreadOnly: true }));

  target(n: NotificationDto): string | null {
    return n.entityType && n.entityId && PAGES[n.entityType] ? `${PAGES[n.entityType]}/${n.entityId}` : null;
  }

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
      <a class="item" routerLink="/account"><app-icon name="user" />{{ 'My account' | tr }}</a>
      <a class="item" routerLink="/help"><app-icon name="help" />{{ 'Help' | tr }}</a>
      <button type="button" class="item" (click)="auth.logout()"><app-icon name="log-out" />{{ 'Sign out' | tr }}</button>
    </app-dropdown>
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class UserMenu {
  readonly auth = inject(AuthService);
  readonly initials = computed(() => initials(this.auth.user()?.fullName ?? ''));
  readonly roles = computed(() => (this.auth.user()?.roles ?? []).map(words).join(', '));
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

/** Finds devices, models, campaigns and pages by name. Ctrl+K or / puts the cursor here. */
@Component({
  selector: 'app-global-search',
  imports: [Icon, TranslatePipe],
  template: `
    <div class="search" [class.open]="open()">
      <app-icon name="search" [size]="16" />
      <input #box type="search" [placeholder]="'Search devices, models, campaigns' | tr" [attr.aria-label]="'Search' | tr" autocomplete="off" [value]="text()" (input)="type($any($event.target).value)" (focus)="open.set(text() !== '')" (keydown.enter)="first()" (keydown.escape)="close()" />
      <kbd aria-hidden="true">Ctrl K</kbd>
      @if (open()) {
        <div class="panel wide results" role="listbox">
          @for (g of groups(); track g.name) {
            <h3>{{ g.name | tr }}</h3>
            @for (h of g.hits; track h.link) {
              <button type="button" class="item" role="option" (click)="go(h.link)"><app-icon [name]="h.icon" /><span><strong>{{ h.label }}</strong><small>{{ h.text }}</small></span></button>
            }
          } @empty {<p class="panel-empty">{{ searching() ? '…' : ('Nothing found' | tr) }}</p>}
        </div>
      }
    </div>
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
    const pages = NAVIGATION.flatMap((s) => s.items)
      .filter((i) => (!i.permission || this.auth.can(i.permission)) && this.preferences.text(i.label).toLowerCase().includes(query.toLowerCase()))
      .map<Hit>((i) => ({ label: this.preferences.text(i.label), text: this.preferences.text('Page'), link: i.link, icon: i.icon }));
    const call = <T>(allowed: boolean, path: string): Observable<Page<T> | null> => (allowed ? this.api.get<Page<T>>(path, { search: query, pageSize: 5 }) : of(null));
    forkJoin({
      devices: call<DeviceSummaryDto>(this.auth.can('devices.read'), 'devices'),
      models: call<ModelDto>(this.auth.can('models.read'), 'models'),
      campaigns: call<CampaignDto>(this.auth.can('deployments.read'), 'deployments'),
    })
      .pipe(
        map((r) => [
          { name: 'Devices', hits: (r.devices?.items ?? []).map<Hit>((d) => ({ label: d.name, text: `${d.deviceCode}, ${words(d.status)}`, link: `/devices/${d.id}`, icon: 'cpu' })) },
          { name: 'Models', hits: (r.models?.items ?? []).map<Hit>((m) => ({ label: m.name, text: m.latestVersion ? `${this.preferences.text('Latest')} ${m.latestVersion}` : words(m.status), link: `/models/${m.id}`, icon: 'box' })) },
          { name: 'Campaigns', hits: (r.campaigns?.items ?? []).map<Hit>((c) => ({ label: c.name, text: `${c.modelName} ${c.version}, ${words(c.status)}`, link: `/deployments/${c.id}`, icon: 'rocket' })) },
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
    if ((event.ctrlKey || event.metaKey) && event.key.toLowerCase() === 'k' || (event.key === '/' && !typing)) {
      event.preventDefault();
      this.host.nativeElement.querySelector('input')?.focus();
    }
  }
}
