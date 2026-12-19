import { NgTemplateOutlet } from '@angular/common';
import { ChangeDetectionStrategy, Component, computed, input, model, output } from '@angular/core';
import { Params, RouterLink } from '@angular/router';
import { ListLoader, Loader } from '../core/loader';
import { AsPipe, label } from '../core/format';
import { TranslatePipe } from '../core/preferences.service';
import { Icon } from './icons';
import { Hint, Tip } from './tip';

export type Tone = 'good' | 'warning' | 'critical' | 'info' | 'canary' | 'neutral';

const TONES: Record<string, Tone> = {
  Online: 'good', Healthy: 'good', Active: 'good', Released: 'good', Successful: 'good', Completed: 'good', Verified: 'good', Success: 'good', Pass: 'good', Approved: 'good', Stable: 'good', Delivered: 'good', None: 'good', Normal: 'good', Valid: 'good',
  Degraded: 'warning', Warning: 'warning', Maintenance: 'warning', Paused: 'warning', RollingBack: 'warning', RolledBack: 'warning', PartiallyCompleted: 'warning', Deprecated: 'neutral', Registered: 'neutral', Decommissioned: 'neutral', Denied: 'warning', Late: 'warning', Suspended: 'warning', Open: 'warning', Pending: 'neutral',
  Error: 'critical', Unhealthy: 'critical', Failed: 'critical', Revoked: 'critical', Critical: 'critical', Fail: 'critical', Offline: 'critical', Rejected: 'critical', Expired: 'critical',
  DeploymentInProgress: 'info', InProgress: 'info', Canary: 'canary', Notified: 'info', Downloading: 'info', Verifying: 'info', Installing: 'info', Installed: 'info', Uploaded: 'info', Signed: 'info', Packaged: 'info', Scheduled: 'info', Undecided: 'info', Provisioning: 'info', Collecting: 'info',
};

const ICONS: Record<Tone, string> = { good: 'check', warning: 'warning', critical: 'x', info: 'dot', canary: 'flask', neutral: 'minus' };
const SPECIAL: Record<string, string> = { RollingBack: 'undo', RolledBack: 'undo', Paused: 'pause', Scheduled: 'clock', Pending: 'clock', Maintenance: 'wrench', Offline: 'wifi-off', Draft: 'pencil', Registered: 'clock', Decommissioned: 'minus' };
const BUSY = new Set(['InProgress', 'DeploymentInProgress', 'Downloading', 'Verifying', 'Installing', 'Undecided', 'Provisioning', 'Collecting']);

export const toneOf = (state: string): Tone => TONES[state] ?? 'neutral';

/** State with a symbol and text, so that colour is never the only signal. */
@Component({
  selector: 'app-badge',
  imports: [TranslatePipe, Icon],
  template: `<span class="badge" [class]="tone()">@if (value() === 'Online') {<i class="live" aria-hidden="true"></i>} @else {<app-icon [name]="icon()" [size]="12" [spin]="busy()" />}{{ shown() | tr }}</span>`,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class Badge {
  readonly value = input.required<string>();
  /** Other words for this state on this page. */
  readonly text = input('');
  readonly tone = computed(() => toneOf(this.value()));
  readonly busy = computed(() => BUSY.has(this.value()));
  readonly icon = computed(() => (this.busy() ? 'loader' : (SPECIAL[this.value()] ?? ICONS[this.tone()])));
  readonly shown = computed(() => this.text() || label(this.value()));
}

/** Page title with one sentence that says what the page is for. Content marked [beside] stands next to the title. */
@Component({
  selector: 'app-page-header',
  imports: [TranslatePipe],
  template: `
    <header class="page-header">
      <div>
        <div class="title-row"><h1>{{ heading() | tr }}</h1><ng-content select="[beside]" /></div>
        @if (text()) {
          <p>{{ text() | tr }}</p>
        }
      </div>
      <div class="actions"><ng-content /></div>
    </header>
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class PageHeader {
  readonly heading = input.required<string>();
  readonly text = input('');
}

/** Placeholder while data loads, or what went wrong with a way to continue. */
@Component({
  selector: 'app-state',
  imports: [TranslatePipe, Icon],
  template: `
    @if (loader().error(); as error) {
      <div class="state failed" role="alert">
        <span class="state-icon"><app-icon name="cloud" [size]="24" /></span>
        <strong>{{ 'This information could not be loaded' | tr }}</strong>
        <p>{{ error }} {{ 'Your data is safe. Try again in a moment.' | tr }}</p>
        <button type="button" class="btn" (click)="loader().load()"><app-icon name="refresh" [size]="16" />{{ 'Try Again' | tr }}</button>
      </div>
    } @else {
      <div class="skeleton" role="status" [attr.aria-label]="'Loading' | tr">
        @for (row of rows(); track $index) {
          <span [style.width.%]="row"></span>
        }
      </div>
    }
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class State {
  readonly loader = input.required<Loader<unknown>>();
  readonly lines = input(5);
  readonly rows = computed(() => Array.from({ length: this.lines() }, (_, i) => 92 - ((i * 17) % 40)));
}

/** Nothing here yet: what would be here and the first step to get it. */
@Component({
  selector: 'app-empty',
  imports: [Icon, TranslatePipe],
  template: `
    <div class="state">
      <span class="state-icon"><app-icon [name]="icon()" [size]="24" /></span>
      <strong>{{ heading() | tr }}</strong>
      @if (text()) {<p>{{ text() | tr }}</p>}
      <ng-content />
    </div>
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class Empty {
  readonly heading = input.required<string>();
  readonly text = input('');
  readonly icon = input('inbox');
}

@Component({
  selector: 'app-pager',
  imports: [TranslatePipe, Icon],
  template: `
    @if (list().total() > 0) {
      <nav class="pager" [attr.aria-label]="'Pages' | tr">
        <span>{{ first() + '–' + last() + ' of ' + list().total() | tr }}</span>
        @if (list().total() > 10) {
          <label>{{ 'Rows per page' | tr }} <select [value]="list().pageSize()" (change)="list().resize(+$any($event.target).value)">
            @for (size of [10, 25, 50, 100]; track size) {
              <option [value]="size" [selected]="size === list().pageSize()">{{ size }}</option>
            }
          </select></label>
          <button type="button" class="btn small" [disabled]="list().page() === 1" (click)="list().goTo(list().page() - 1)"><app-icon name="chevron-left" [size]="14" />{{ 'Previous' | tr }}</button>
          <button type="button" class="btn small" [disabled]="last() >= list().total()" (click)="list().goTo(list().page() + 1)">{{ 'Next' | tr }}<app-icon name="chevron-right" [size]="14" /></button>
        }
      </nav>
    }
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class Pager {
  readonly list = input.required<ListLoader<unknown>>();
  readonly first = computed(() => (this.list().page() - 1) * this.list().pageSize() + 1);
  readonly last = computed(() => Math.min(this.list().page() * this.list().pageSize(), this.list().total()));
}

/** Column heading that sorts the list. */
@Component({
  selector: 'th[appSort]',
  imports: [Icon],
  template: `<button type="button" (click)="list().sortBy(appSort())"><ng-content /><app-icon [name]="arrow()" [size]="13" /></button>`,
  host: { '[attr.aria-sort]': 'state()' },
  styles: `app-icon { opacity: .55; } :host([aria-sort='ascending']) app-icon, :host([aria-sort='descending']) app-icon { opacity: 1; color: var(--accent); }`,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class SortHeader {
  readonly appSort = input.required<string>();
  readonly list = input.required<ListLoader<unknown>>();
  readonly state = computed(() => (this.list().sort() === `${this.appSort()}:asc` ? 'ascending' : this.list().sort() === `${this.appSort()}:desc` ? 'descending' : 'none'));
  readonly arrow = computed(() => ({ ascending: 'arrow-up', descending: 'arrow-down', none: 'chevrons-up-down' })[this.state()]);
}

/** Row above a list: search box, the filters of the page, and a button to clear them. */
@Component({
  selector: 'app-toolbar',
  imports: [TranslatePipe, Icon],
  template: `
    <div class="toolbar">
      @if (placeholder()) {
        <span class="find"><app-icon name="search" [size]="16" /><input type="search" [placeholder]="placeholder() | tr" [attr.aria-label]="placeholder() | tr" [value]="list().search()" (input)="list().find($any($event.target).value)" /></span>
      }
      <ng-content />
      @if (list().filtered()) {
        <button type="button" class="btn link" (click)="list().clear()"><app-icon name="x" [size]="15" />{{ 'Clear Filters' | tr }}</button>
      }
    </div>
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class Toolbar {
  readonly list = input.required<ListLoader<unknown>>();
  readonly placeholder = input('');
}

export interface Option {
  value: string;
  label: string;
  /** Number of entries behind this option. */
  count?: number;
}

/** Drop-down filter bound to one query parameter of the list. */
@Component({
  selector: 'app-filter',
  imports: [TranslatePipe],
  template: `
    <select [class.on]="!!list().filters()[name()]" [attr.aria-label]="label() | tr" (change)="list().filter(name(), $any($event.target).value)">
      <option value="">{{ label() | tr }}: {{ 'All' | tr }}</option>
      @for (o of choices(); track o.value) {
        <option [value]="o.value" [selected]="o.value === list().filters()[name()]">{{ o.label | tr }}</option>
      }
    </select>
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class Filter {
  readonly list = input.required<ListLoader<unknown>>();
  readonly name = input.required<string>();
  readonly label = input.required<string>();
  readonly options = input.required<readonly (string | Option)[]>();
  readonly choices = computed<Option[]>(() => this.options().map((o) => (typeof o === 'string' ? { value: o, label: label(o) } : o)));
}

/** Small line of recent values without axes. The figure beside it carries the number. */
@Component({
  selector: 'app-spark',
  template: `
    @if (path(); as d) {
      <svg class="spark" viewBox="0 0 76 28" preserveAspectRatio="none" aria-hidden="true"><path [attr.d]="d + 'L76 28L0 28Z'" fill="var(--series-1)" opacity=".1" /><path [attr.d]="d" fill="none" stroke="var(--series-1)" stroke-width="1.75" stroke-linejoin="round" stroke-linecap="round" /></svg>
    }
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class Spark {
  readonly values = input.required<(number | null)[]>();
  readonly path = computed(() => {
    const points = this.values().filter((v): v is number => v !== null);
    if (points.length < 3) return '';
    const low = Math.min(...points);
    const span = Math.max(...points) - low;
    return points.map((v, i) => `${i ? 'L' : 'M'}${((i / (points.length - 1)) * 76).toFixed(1)} ${(span ? 25 - ((v - low) / span) * 21 : 14).toFixed(1)}`).join('');
  });
}

/** Key figure: what it is, the number, and what it means right now. */
@Component({
  selector: 'app-kpi',
  imports: [TranslatePipe, Icon, RouterLink, NgTemplateOutlet, Spark, Hint],
  template: `
    <ng-template #body>
      <span class="top">@if (icon()) {<app-icon [name]="icon()" [size]="16" />}<span class="label">{{ label() | tr }}</span>@if (hint()) {<app-hint [text]="hint()" />}</span>
      <span class="value"><strong>{{ value() }}@if (unit()) {<small>{{ unit() }}</small>}</strong>@if (trend(); as values) {<app-spark [values]="values" />}</span>
      @if (note()) {<span class="note">@if (tone()) {<i aria-hidden="true"></i>}{{ note() | tr }}</span>}
    </ng-template>
    @if (link(); as target) {
      <a class="kpi" [class]="tone()" [routerLink]="target" [queryParams]="params()"><ng-container [ngTemplateOutlet]="body" /></a>
    } @else {
      <div class="kpi" [class]="tone()"><ng-container [ngTemplateOutlet]="body" /></div>
    }
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class Kpi {
  readonly label = input.required<string>();
  readonly value = input.required<string | number>();
  readonly unit = input('');
  readonly note = input('');
  readonly icon = input('');
  readonly hint = input('');
  readonly link = input('');
  readonly params = input<Params | null>(null);
  readonly trend = input<(number | null)[] | null>(null);
  readonly tone = input<'' | 'attention' | 'good' | 'warning' | 'critical' | 'info' | 'neutral'>('');
}

/** Share of a limit. The fill turns to warning and critical at the given levels; the number is always shown. */
@Component({
  selector: 'app-meter',
  imports: [TranslatePipe],
  template: `
    <div class="meter">
      <div class="meter-label"><span>{{ label() | tr }}</span><strong>{{ text() || percent().toFixed(0) + '%' }}</strong></div>
      <div class="track" role="meter" [attr.aria-label]="label() | tr" aria-valuemin="0" aria-valuemax="100" [attr.aria-valuenow]="percent().toFixed(0)">
        <span [class]="level()" [style.width.%]="percent()"></span>
      </div>
    </div>
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class Meter {
  readonly label = input.required<string>();
  readonly value = input.required<number>();
  readonly text = input('');
  readonly warnAt = input(80);
  readonly criticalAt = input(95);
  readonly percent = computed(() => Math.max(0, Math.min(100, this.value())));
  readonly level = computed(() => (this.percent() >= this.criticalAt() ? 'critical' : this.percent() >= this.warnAt() ? 'warning' : 'normal'));
}

/** One of a few views or time ranges. The arrow keys move between them. */
@Component({
  selector: 'app-tabs',
  imports: [TranslatePipe],
  template: `
    <div class="tabs" [class.line]="look() === 'line'" role="tablist" (keydown.arrowRight)="step($event, 1)" (keydown.arrowLeft)="step($event, -1)">
      @for (o of options(); track o.value) {
        <button type="button" role="tab" [attr.aria-selected]="o.value === selected()" [attr.tabindex]="o.value === selected() ? 0 : -1" (click)="choose(o.value)">{{ o.label | tr }}@if (o.count !== undefined) {<span class="n">{{ o.count }}</span>}</button>
      }
    </div>
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class Tabs {
  readonly options = input.required<readonly Option[]>();
  /** A segmented control for a few views, or a line of page tabs. */
  readonly look = input<'segment' | 'line'>('segment');
  readonly selected = model.required<string>();
  readonly changed = output<string>();

  choose(value: string): void {
    this.selected.set(value);
    this.changed.emit(value);
  }

  step(event: Event, by: number): void {
    const list = this.options();
    const next = (list.findIndex((o) => o.value === this.selected()) + by + list.length) % list.length;
    this.choose(list[next].value);
    (event.currentTarget as HTMLElement).querySelectorAll('button')[next].focus();
  }
}

/** Everything a list page needs. */
export const LIST_UI = [PageHeader, State, Empty, Pager, SortHeader, Toolbar, Filter, Badge, AsPipe, Icon, Tip, Hint, TranslatePipe] as const;
