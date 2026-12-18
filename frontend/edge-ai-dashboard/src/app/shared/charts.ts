import { ChangeDetectionStrategy, Component, DestroyRef, ElementRef, computed, inject, input, signal } from '@angular/core';
import { TranslatePipe } from '../core/preferences.service';
import { Icon } from './icons';
import { Hint, Tip } from './tip';

export interface Series {
  name: string;
  /** One value per time; null leaves a gap. */
  values: (number | null)[];
}

const HEIGHT = 216;
const PAD = { top: 14, right: 8, bottom: 26, left: 58 };
let charts = 0;

/** Clean axis steps: 1, 2 or 5 times a power of ten. */
export function ticks(max: number, count = 4): number[] {
  if (max <= 0) {
    return [0, 1];
  }
  const raw = max / count;
  const power = 10 ** Math.floor(Math.log10(raw));
  const step = [1, 2, 5, 10].map((m) => m * power).find((s) => s >= raw)!;
  return Array.from({ length: Math.ceil(max / step - 1e-9) + 1 }, (_, i) => +(i * step).toPrecision(12));
}

/** Time series with a crosshair, a legend for two or more series, an optional limit line and a table of the same data. */
@Component({
  selector: 'app-line-chart',
  imports: [TranslatePipe, Icon, Tip, Hint],
  template: `
    <figure class="chart">
      <figcaption>
        <span class="chart-title">{{ heading() | tr }}@if (hint()) { <app-hint [text]="hint()" />}</span>
        @if (series().length > 1) {
          <span class="legend">
            @for (s of series(); track s.name) {
              <span><i [style.background]="color($index)"></i>{{ s.name | tr }}</span>
            }
          </span>
        }
        <button type="button" class="icon-btn" [attr.aria-pressed]="table()" [attr.aria-label]="(table() ? 'Show as chart' : 'Show as table') | tr" [appTip]="table() ? 'Show as chart' : 'Show as table'" (click)="table.set(!table())"><app-icon [name]="table() ? 'activity' : 'table'" [size]="16" /></button>
      </figcaption>
      @if (table()) {
        <div class="chart-table">
          <table>
            <thead><tr><th>{{ 'Time' | tr }}</th>@for (s of series(); track s.name) {<th class="num">{{ s.name | tr }}</th>}</tr></thead>
            <tbody>
              @for (t of times(); track t; let row = $index) {
                <tr><td>{{ time(t, true) }}</td>@for (s of series(); track s.name) {<td class="num">{{ show(s.values[row]) }}</td>}</tr>
              }
            </tbody>
          </table>
        </div>
      } @else if (empty()) {
        <p class="chart-empty">{{ empties() | tr }}</p>
      } @else {
        <div class="plot" (pointermove)="move($event)" (pointerleave)="hover.set(null)">
          <svg [attr.viewBox]="'0 0 ' + width() + ' ' + height" [attr.width]="width()" [attr.height]="height" role="img" [attr.aria-label]="heading() | tr">
            <defs><linearGradient [attr.id]="id" x1="0" y1="0" x2="0" y2="1"><stop offset="0" [attr.stop-color]="color(0)" stop-opacity="0.2" /><stop offset="1" [attr.stop-color]="color(0)" stop-opacity="0.01" /></linearGradient></defs>
            @for (t of yTicks(); track t) {
              <line class="gridline" [attr.x1]="pad.left" [attr.x2]="width() - pad.right" [attr.y1]="y(t)" [attr.y2]="y(t)" />
              <text class="axis" [attr.x]="pad.left - 8" [attr.y]="y(t) + 4" text-anchor="end">{{ format()(t) }}</text>
            }
            @for (i of xTicks(); track i) {
              <text class="axis" [attr.x]="x(i)" [attr.y]="height - 6" [attr.text-anchor]="i === 0 ? 'start' : i === times().length - 1 ? 'end' : 'middle'">{{ time(times()[i]) }}</text>
            }
            @if (limit() !== null) {
              <line class="limit" [attr.x1]="pad.left" [attr.x2]="width() - pad.right" [attr.y1]="y(limit()!)" [attr.y2]="y(limit()!)" />
              <text class="axis" [attr.x]="width() - pad.right" [attr.y]="y(limit()!) - 5" text-anchor="end">{{ limitLabel() | tr }} {{ format()(limit()!) }}</text>
            }
            @if (series().length === 1) {
              <path [attr.d]="areas()" [attr.fill]="'url(#' + id + ')'" />
            }
            @for (d of lines(); track $index) {
              <path [attr.d]="d" fill="none" [attr.stroke]="color($index)" stroke-width="2" stroke-linejoin="round" stroke-linecap="round" />
            }
            @if (hover() !== null) {
              <line class="crosshair" [attr.x1]="x(hover()!)" [attr.x2]="x(hover()!)" [attr.y1]="pad.top" [attr.y2]="height - pad.bottom" />
              @for (s of series(); track s.name) {
                @if (s.values[hover()!] !== null) {
                  <circle class="dot" r="4" [attr.cx]="x(hover()!)" [attr.cy]="y(s.values[hover()!]!)" [attr.fill]="color($index)" />
                }
              }
            }
          </svg>
          @if (hover() !== null) {
            <div class="tip" [class.left]="x(hover()!) > width() / 2" [style.left.px]="x(hover()!)">
              <span>{{ time(times()[hover()!], true) }}</span>
              @for (s of series(); track s.name) {
                <span><i [style.background]="color($index)"></i>{{ s.name | tr }} <strong>{{ show(s.values[hover()!]) }}</strong></span>
              }
            </div>
          }
        </div>
      }
    </figure>
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class LineChart {
  readonly heading = input.required<string>();
  readonly times = input.required<string[]>();
  readonly series = input.required<Series[]>();
  readonly format = input<(value: number) => string>((v) => String(v));
  readonly limit = input<number | null>(null);
  readonly limitLabel = input('Limit');
  readonly hint = input('');
  readonly empties = input('No data in this period.');
  readonly id = `area-${++charts}`;
  readonly height = HEIGHT;
  readonly pad = PAD;
  readonly width = signal(480);
  readonly hover = signal<number | null>(null);
  readonly table = signal(false);
  readonly empty = computed(() => this.series().every((s) => s.values.every((v) => v === null)));
  readonly yTicks = computed(() => ticks(Math.max(this.limit() ?? 0, ...this.series().flatMap((s) => s.values.map((v) => v ?? 0)))));
  readonly xTicks = computed(() => {
    const last = this.times().length - 1;
    const wanted = Math.min(last, this.width() > 520 ? 4 : 2);
    return wanted <= 0 ? [0] : Array.from({ length: wanted + 1 }, (_, i) => Math.round((i * last) / wanted));
  });
  readonly lines = computed(() => this.series().map((s) => this.path(s.values)));
  readonly areas = computed(() => this.area(this.series()[0]?.values ?? []));

  constructor() {
    const element = inject<ElementRef<HTMLElement>>(ElementRef).nativeElement;
    if (typeof ResizeObserver !== 'undefined') {
      const observer = new ResizeObserver(([entry]) => this.width.set(Math.max(240, Math.round(entry.contentRect.width))));
      observer.observe(element);
      inject(DestroyRef).onDestroy(() => observer.disconnect());
    }
  }

  color(index: number): string {
    return `var(--series-${index + 1})`;
  }

  x(index: number): number {
    const last = this.times().length - 1;
    return PAD.left + (last <= 0 ? 0.5 : index / last) * (this.width() - PAD.left - PAD.right);
  }

  y(value: number): number {
    const top = this.yTicks().at(-1)!;
    return HEIGHT - PAD.bottom - (Math.min(value, top) / top) * (HEIGHT - PAD.top - PAD.bottom);
  }

  show(value: number | null | undefined): string {
    return value === null || value === undefined ? 'No data' : this.format()(value);
  }

  time(value: string, full = false): string {
    const long = Date.parse(this.times().at(-1)!) - Date.parse(this.times()[0]) > 86_400_000;
    return new Intl.DateTimeFormat('en-GB', full || long ? { day: '2-digit', month: 'short', hour: '2-digit', minute: '2-digit', ...(full ? { second: '2-digit' } : {}) } : { hour: '2-digit', minute: '2-digit' }).format(new Date(value));
  }

  move(event: PointerEvent): void {
    const left = (event.currentTarget as HTMLElement).getBoundingClientRect().left;
    const last = this.times().length - 1;
    const share = (event.clientX - left - PAD.left) / (this.width() - PAD.left - PAD.right);
    this.hover.set(Math.max(0, Math.min(last, Math.round(share * last))));
  }

  private path(values: (number | null)[]): string {
    let pen = 'M';
    return values
      .map((v, i) => {
        if (v === null) {
          pen = 'M';
          return '';
        }
        // A point between two gaps would be invisible without a length.
        const alone = (i === 0 || values[i - 1] === null) && (i === values.length - 1 || values[i + 1] === null);
        const part = `${pen}${this.x(i).toFixed(1)} ${this.y(v).toFixed(1)}${alone ? 'h0.01' : ''}`;
        pen = 'L';
        return part;
      })
      .join('');
  }

  private area(values: (number | null)[]): string {
    const base = this.y(0).toFixed(1);
    const parts: string[] = [];
    let start = -1;
    for (let i = 0; i <= values.length; i++) {
      const open = i < values.length && values[i] !== null;
      if (open && start < 0) {
        start = i;
      } else if (!open && start >= 0) {
        const points = values.slice(start, i).map((v, k) => `L${this.x(start + k).toFixed(1)} ${this.y(v!).toFixed(1)}`).join('');
        parts.push(`M${this.x(start).toFixed(1)} ${base}${points}L${this.x(i - 1).toFixed(1)} ${base}Z`);
        start = -1;
      }
    }
    return parts.join('');
  }
}

export interface BarItem {
  name: string;
  value: number;
  note?: string;
}

/** Ranked horizontal bars with the value at the end of each. */
@Component({
  selector: 'app-bars',
  imports: [Tip, TranslatePipe],
  template: `
    <ul class="bars">
      @for (item of items(); track item.name) {
        <li [appTip]="item.note || item.name">
          <span class="bar-name">{{ item.name | tr }}</span>
          <span class="bar-track"><span [style.width.%]="share(item.value)"></span></span>
          <strong>{{ format()(item.value) }}</strong>
        </li>
      }
    </ul>
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class Bars {
  readonly items = input.required<BarItem[]>();
  readonly format = input<(value: number) => string>((v) => String(v));
  readonly max = computed(() => Math.max(1e-9, ...this.items().map((i) => i.value)));

  share(value: number): number {
    return (value / this.max()) * 100;
  }
}
