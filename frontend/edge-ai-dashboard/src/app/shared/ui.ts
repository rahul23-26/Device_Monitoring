import { ChangeDetectionStrategy, Component, computed, input, model, output } from '@angular/core';
import { ListLoader, Loader } from '../core/loader';
import { AsPipe, words } from '../core/format';
import { TranslatePipe } from '../core/preferences.service';
import { Icon } from './icons';

type Tone = 'good' | 'warning' | 'critical' | 'info' | 'neutral';

const TONES: Record<string, Tone> = {
  Online: 'good', Healthy: 'good', Active: 'good', Released: 'good', Successful: 'good', Completed: 'good', Verified: 'good', Success: 'good', Pass: 'good', Approved: 'good', Stable: 'good', Delivered: 'good',
  Degraded: 'warning', Warning: 'warning', Maintenance: 'warning', Paused: 'warning', RollingBack: 'warning', RolledBack: 'warning', PartiallyCompleted: 'warning', Deprecated: 'warning', Denied: 'warning', Late: 'warning', Suspended: 'warning', Open: 'warning', Pending: 'neutral',
  Error: 'critical', Unhealthy: 'critical', Failed: 'critical', Revoked: 'critical', Critical: 'critical', Fail: 'critical', Offline: 'critical', Rejected: 'critical',
  DeploymentInProgress: 'info', InProgress: 'info', Canary: 'info', Notified: 'info', Downloading: 'info', Verifying: 'info', Installing: 'info', Installed: 'info', Signed: 'info', Packaged: 'info', Scheduled: 'info',
};

const ICONS: Record<Tone, string> = { good: '✓', warning: '!', critical: '✕', info: '●', neutral: '○' };

/** State with a symbol and text, so that colour is never the only signal. */
@Component({
  selector: 'app-badge',
  imports: [TranslatePipe],
  template: `<span class="badge" [class]="tone()"><span aria-hidden="true">{{ icon() }}</span>{{ label() | tr }}</span>`,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class Badge {
  readonly value = input.required<string>();
  readonly tone = computed<Tone>(() => TONES[this.value()] ?? 'neutral');
  readonly icon = computed(() => ICONS[this.tone()]);
  readonly label = computed(() => words(this.value()));
}

@Component({
  selector: 'app-page-header',
  imports: [TranslatePipe],
  template: `
    <header class="page-header">
      <div>
        <h1>{{ heading() | tr }}</h1>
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

/** Placeholder while data loads, or the error with a way to try again. */
@Component({
  selector: 'app-state',
  imports: [TranslatePipe],
  template: `
    @if (loader().error(); as error) {
      <div class="state" role="alert">
        <strong>{{ 'This could not be loaded' | tr }}</strong>
        <p>{{ error }}</p>
        <button type="button" class="btn" (click)="loader().load()">{{ 'Try again' | tr }}</button>
      </div>
    } @else {
      <div class="skeleton" role="status" aria-label="Loading">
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

@Component({
  selector: 'app-empty',
  template: `
    <div class="state">
      <strong>{{ heading() }}</strong>
      <p>{{ text() }}</p>
      <ng-content />
    </div>
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class Empty {
  readonly heading = input.required<string>();
  readonly text = input('');
}

@Component({
  selector: 'app-pager',
  imports: [TranslatePipe],
  template: `
    @if (list().total() > 0) {
      <nav class="pager" aria-label="Pages">
        <span>{{ first() }}–{{ last() }} of {{ list().total() }}</span>
        <label>{{ 'Rows' | tr }} <select [value]="list().pageSize()" (change)="list().resize(+$any($event.target).value)">
          @for (size of [10, 25, 50, 100]; track size) {
            <option [value]="size" [selected]="size === list().pageSize()">{{ size }}</option>
          }
        </select></label>
        <button type="button" class="btn small" [disabled]="list().page() === 1" (click)="list().goTo(list().page() - 1)">{{ 'Previous' | tr }}</button>
        <button type="button" class="btn small" [disabled]="last() >= list().total()" (click)="list().goTo(list().page() + 1)">{{ 'Next' | tr }}</button>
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
  template: `<button type="button" (click)="list().sortBy(appSort())"><ng-content /><span aria-hidden="true">{{ arrow() }}</span></button>`,
  host: { '[attr.aria-sort]': 'state()' },
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class SortHeader {
  readonly appSort = input.required<string>();
  readonly list = input.required<ListLoader<unknown>>();
  readonly state = computed(() => (this.list().sort() === `${this.appSort()}:asc` ? 'ascending' : this.list().sort() === `${this.appSort()}:desc` ? 'descending' : 'none'));
  readonly arrow = computed(() => ({ ascending: '↑', descending: '↓', none: '↕' })[this.state()]);
}

/** Row above a list: search box, the filters of the page, and a button to clear them. */
@Component({
  selector: 'app-toolbar',
  imports: [TranslatePipe],
  template: `
    <div class="toolbar">
      @if (placeholder()) {
        <input type="search" [placeholder]="placeholder()" [attr.aria-label]="placeholder()" [value]="list().search()" (input)="list().find($any($event.target).value)" />
      }
      <ng-content />
      @if (list().filtered()) {
        <button type="button" class="btn link" (click)="list().clear()">{{ 'Clear filters' | tr }}</button>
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
}

/** Drop-down filter bound to one query parameter of the list. */
@Component({
  selector: 'app-filter',
  template: `
    <select [attr.aria-label]="label()" (change)="list().filter(name(), $any($event.target).value)">
      <option value="">{{ label() }}: all</option>
      @for (o of choices(); track o.value) {
        <option [value]="o.value" [selected]="o.value === list().filters()[name()]">{{ o.label }}</option>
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
  readonly choices = computed<Option[]>(() => this.options().map((o) => (typeof o === 'string' ? { value: o, label: words(o) } : o)));
}

@Component({
  selector: 'app-kpi',
  imports: [TranslatePipe, Icon],
  template: `
    <div class="kpi" [class]="tone()">
      @if (icon()) {<span class="kpi-icon"><app-icon [name]="icon()" [size]="20" /></span>}
      <div class="kpi-body">
        <span class="label">{{ label() | tr }}</span>
        <strong>{{ value() }}</strong>
        <span class="note">{{ note() | tr }}</span>
      </div>
    </div>
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class Kpi {
  readonly label = input.required<string>();
  readonly value = input.required<string | number>();
  readonly note = input('');
  readonly icon = input('');
  readonly tone = input<'' | 'attention' | 'good' | 'warning' | 'critical' | 'info'>('');
}

/** Share of a limit. The fill turns to warning and critical at the given levels; the number is always shown. */
@Component({
  selector: 'app-meter',
  imports: [TranslatePipe],
  template: `
    <div class="meter">
      <div class="meter-label"><span>{{ label() | tr }}</span><strong>{{ text() || percent().toFixed(0) + '%' }}</strong></div>
      <div class="track" role="meter" [attr.aria-label]="label()" aria-valuemin="0" aria-valuemax="100" [attr.aria-valuenow]="percent().toFixed(0)">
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

/** One of a few views or time ranges. */
@Component({
  selector: 'app-tabs',
  imports: [TranslatePipe],
  template: `
    <div class="tabs" [class.line]="look() === 'line'" role="tablist">
      @for (o of options(); track o.value) {
        <button type="button" role="tab" [attr.aria-selected]="o.value === selected()" (click)="choose(o.value)">{{ o.label | tr }}</button>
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
}

/** Everything a list page needs. */
export const LIST_UI = [PageHeader, State, Empty, Pager, SortHeader, Toolbar, Filter, Badge, AsPipe] as const;
