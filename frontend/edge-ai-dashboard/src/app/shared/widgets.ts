import { NgTemplateOutlet } from '@angular/common';
import { ChangeDetectionStrategy, Component, computed, inject, input, output } from '@angular/core';
import { RouterLink } from '@angular/router';
import { Preferences, TranslatePipe } from '../core/preferences.service';
import { Icon } from './icons';
import { Tip } from './tip';
import { Tone } from './ui';

export type SegmentTone = Tone | 'series-2' | 'series-3' | 'series-4';

export interface Segment {
  name: string;
  value: number;
  tone: SegmentTone;
}

const COLORS: Record<SegmentTone, string> = {
  good: 'var(--fill-good)', warning: 'var(--fill-warning)', critical: 'var(--fill-critical)', info: 'var(--series-1)', canary: 'var(--indigo-fill)', neutral: 'var(--fill-neutral)',
  'series-2': 'var(--series-2)', 'series-3': 'var(--series-3)', 'series-4': 'var(--series-4)',
};

const SIZE = 148;
const RADIUS = 60;
const STROKE = 14;
const GAP = 2;

/** Share of a whole: a ring with the total in the middle and a legend with every count, so colour is never the only signal. */
@Component({
  selector: 'app-donut',
  imports: [TranslatePipe],
  template: `
    <div class="donut">
      <svg [attr.viewBox]="'0 0 ' + size + ' ' + size" [attr.width]="size" [attr.height]="size" role="img" [attr.aria-label]="summary()">
        <circle [attr.cx]="centre" [attr.cy]="centre" [attr.r]="radius" fill="none" stroke="var(--sunken)" [attr.stroke-width]="stroke" />
        @for (a of arcs(); track a.name) {
          <circle [attr.cx]="centre" [attr.cy]="centre" [attr.r]="radius" fill="none" [attr.stroke]="a.color" [attr.stroke-width]="stroke" [attr.stroke-dasharray]="a.dash" [attr.stroke-dashoffset]="a.offset" [attr.transform]="'rotate(-90 ' + centre + ' ' + centre + ')'" />
        }
        <text class="total" [attr.x]="centre" [attr.y]="centre + 5" text-anchor="middle">{{ total() }}</text>
        <text class="caption" [attr.x]="centre" [attr.y]="centre + 24" text-anchor="middle">{{ label() | tr }}</text>
      </svg>
      <ul class="legend-list">
        @for (s of segments(); track s.name) {
          <li><i [style.background]="color(s.tone)"></i><span>{{ s.name | tr }}</span><strong>{{ s.value }}</strong><small>{{ share(s.value) }}</small></li>
        }
      </ul>
    </div>
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class Donut {
  readonly segments = input.required<Segment[]>();
  readonly label = input('');
  readonly size = SIZE;
  readonly centre = SIZE / 2;
  readonly radius = RADIUS;
  readonly stroke = STROKE;
  readonly total = computed(() => this.segments().reduce((sum, s) => sum + s.value, 0));
  private readonly preferences = inject(Preferences);
  readonly summary = computed(() => `${this.total()} ${this.preferences.text(this.label())}: ${this.segments().map((s) => `${this.preferences.text(s.name)} ${s.value}`).join(', ')}`);
  readonly arcs = computed(() => {
    const total = this.total();
    const length = 2 * Math.PI * RADIUS;
    const filled = this.segments().filter((s) => s.value > 0);
    const gap = filled.length > 1 ? GAP : 0;
    let offset = 0;
    return filled.map((s) => {
      const part = (s.value / total) * length;
      const arc = { name: s.name, color: COLORS[s.tone], dash: `${Math.max(0, part - gap).toFixed(2)} ${(length - part + gap).toFixed(2)}`, offset: (-offset).toFixed(2) };
      offset += part;
      return arc;
    });
  });

  color(tone: SegmentTone): string {
    return COLORS[tone];
  }

  share(value: number): string {
    return this.total() > 0 ? `${Math.round((value / this.total()) * 100)}%` : '';
  }
}

/** One thin bar split into parts, with the counts below it. */
@Component({
  selector: 'app-split-bar',
  imports: [TranslatePipe],
  template: `
    <div class="splitbar" role="img" [attr.aria-label]="summary()">@for (s of filled(); track s.name) {<span [style.flex-grow]="s.value" [style.background]="color(s.tone)"></span>}</div>
    @if (legend()) {<ul>@for (s of segments(); track s.name) {<li><i [style.background]="color(s.tone)"></i>{{ s.name | tr }} <strong>{{ s.value }}</strong></li>}</ul>}
  `,
  styles: `
    :host { display: block; }
    ul { list-style: none; display: flex; flex-wrap: wrap; gap: 6px 18px; margin: 12px 0 0; padding: 0; font-size: 13px; color: var(--muted); }
    li { display: flex; align-items: center; gap: 6px; }
    i { width: 8px; height: 8px; border-radius: 50%; }
    strong { color: var(--text); font-variant-numeric: tabular-nums; }
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class SplitBar {
  readonly segments = input.required<Segment[]>();
  readonly legend = input(true);
  readonly filled = computed(() => this.segments().filter((s) => s.value > 0));
  private readonly preferences = inject(Preferences);
  readonly summary = computed(() => this.segments().map((s) => `${this.preferences.text(s.name)}: ${s.value}`).join(', '));

  color(tone: SegmentTone): string {
    return COLORS[tone];
  }
}

/** Numbered steps of a task. Finished steps can be opened again until the task is locked. */
@Component({
  selector: 'app-stepper',
  imports: [TranslatePipe, Icon],
  template: `
    <ol class="stepper">
      @for (s of steps(); track s; let i = $index) {
        <li [class.done]="i < current()" [class.current]="i === current()">
          <button type="button" [disabled]="locked() || i >= current()" [attr.aria-current]="i === current() ? 'step' : null" (click)="chosen.emit(i)">
            <span class="dot">@if (i < current()) {<app-icon name="check" [size]="15" />} @else {{{ i + 1 }}}</span>
            <span class="name">{{ s | tr }}</span>
          </button>
        </li>
      }
    </ol>
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class Stepper {
  readonly steps = input.required<string[]>();
  readonly current = input.required<number>();
  readonly locked = input(false);
  readonly chosen = output<number>();
}

export type StageState = 'waiting' | 'active' | 'done' | 'failed' | 'undone' | 'paused' | 'stopped';

export interface Stage {
  name: string;
  state: StageState;
  note?: string;
  /** Finished share of this stage, 0 to 100. */
  percent?: number;
}

const STAGE_ICONS: Record<StageState, string> = { waiting: 'circle', active: 'loader', done: 'check', failed: 'x', undone: 'undo', paused: 'pause', stopped: 'minus' };

/** Where a process stands: prepared, first devices, health check, full rollout. Also used for the recovery after a fault. */
@Component({
  selector: 'app-pipeline',
  imports: [TranslatePipe, Icon, Tip],
  template: `
    <ol [class.compact]="compact()">
      @for (s of stages(); track s.name; let i = $index) {
        <li [class]="s.state" [attr.aria-current]="s.state === 'active' ? 'step' : null">
          @if (i > 0) {<span class="link"><span></span></span>}
          <span class="mark" [appTip]="compact() ? s.name : ''"><app-icon [name]="icon(s)" [size]="compact() ? 12 : 17" [spin]="s.state === 'active'" /></span>
          @if (!compact()) {
            <strong>{{ s.name | tr }}</strong>
            <small>{{ (s.note ?? '') | tr }}</small>
            @if (s.state === 'active' && s.percent !== undefined) {<span class="track"><span [style.width.%]="s.percent"></span></span>}
          }
        </li>
      }
    </ol>
  `,
  styles: `
    ol { list-style: none; display: flex; margin: 0; padding: 4px 0; }
    li { --c: var(--line-strong); flex: 1; position: relative; display: grid; justify-items: center; align-content: start; text-align: center; gap: 2px; padding: 0 6px; min-width: 0; }
    .mark { position: relative; z-index: 1; display: grid; place-items: center; width: 40px; height: 40px; border-radius: 50%; background: var(--surface); border: 2px solid var(--c); color: var(--muted); margin-bottom: 8px; transition: background .3s, border-color .3s, color .3s; }
    strong { font-size: 13.5px; line-height: 1.35; }
    .waiting strong { color: var(--muted); font-weight: 500; }
    small { color: var(--muted); min-height: 19px; text-wrap: balance; font-variant-numeric: tabular-nums; }
    .link { position: absolute; top: 19px; right: calc(50% + 26px); width: calc(100% - 52px); height: 2px; border-radius: 1px; background: var(--line); overflow: hidden; }
    .link span { display: block; height: 100%; background: var(--c); transform: scaleX(0); transform-origin: left; transition: transform .6s var(--ease); }
    li:not(.waiting) .link span { transform: none; }
    .done { --c: var(--fill-good); }
    .done .mark { background: var(--fill-good); color: #fff; }
    .active { --c: var(--indigo-fill); }
    .active .mark { background: var(--indigo-soft); color: var(--indigo); box-shadow: 0 0 0 5px color-mix(in srgb, var(--indigo-fill) 13%, transparent); }
    .active .link span { background: linear-gradient(90deg, var(--indigo-fill) 40%, color-mix(in srgb, var(--indigo-fill) 30%, transparent) 50%, var(--indigo-fill) 60%); background-size: 250% 100%; animation: flow 1.6s linear infinite; }
    .failed { --c: var(--fill-critical); }
    .failed .mark { background: var(--fill-critical); color: #fff; }
    .stopped { --c: var(--fill-neutral); }
    .stopped .mark { background: var(--sunken); }
    .undone, .paused { --c: var(--fill-warning); }
    .undone .mark, .paused .mark { background: var(--warning-soft); color: var(--warning); }
    .track { width: min(120px, 90%); height: 5px; margin-top: 4px; background: color-mix(in srgb, var(--indigo-fill) 18%, var(--surface)); }
    .track span { background: var(--indigo-fill); }
    @keyframes flow { from { background-position: 100% 0; } to { background-position: 0 0; } }
    .compact { padding: 0; width: max-content; }
    .compact li { flex: none; padding: 0; margin-right: 18px; }
    .compact li:last-child { margin-right: 0; }
    .compact .mark { width: 22px; height: 22px; margin: 0; border-width: 1.5px; box-shadow: none; }
    .compact .link { top: 10px; right: 24px; width: 14px; }
    @media (max-width: 700px) {
      ol:not(.compact) { flex-direction: column; gap: 14px; }
      ol:not(.compact) li { grid-template-columns: 40px 1fr; justify-items: start; text-align: left; column-gap: 14px; }
      ol:not(.compact) .mark { grid-row: 1 / span 3; margin: 0; }
      ol:not(.compact) .link { top: -14px; left: 25px; right: auto; width: 2px; height: 14px; }
    }
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class Pipeline {
  readonly stages = input.required<Stage[]>();
  readonly compact = input(false);

  icon(stage: Stage): string {
    return STAGE_ICONS[stage.state];
  }
}

export interface Cell {
  id: string;
  name: string;
  tone: Tone;
  note: string;
  icon?: string;
  busy?: boolean;
  link?: string;
}

const CELL_ICONS: Record<Tone, string> = { good: 'check', warning: 'warning', critical: 'x', info: 'arrow-down', canary: 'flask', neutral: 'minus' };

/** The fleet at a glance: one cell for each device, with its name and state on hover or focus. */
@Component({
  selector: 'app-cells',
  imports: [RouterLink, Icon, Tip, NgTemplateOutlet, TranslatePipe],
  template: `
    <div class="cells" [class.small]="small()" role="list">
      @for (c of cells(); track c.id) {
        <ng-template #mark><app-icon [name]="c.icon ?? icons[c.tone]" [size]="small() ? 11 : 14" /></ng-template>
        @if (c.link) {
          <a class="cell" role="listitem" [class]="c.tone" [class.busy]="c.busy" [routerLink]="c.link" [appTip]="c.name + ' · ' + (c.note | tr)" [attr.aria-label]="c.name + ', ' + (c.note | tr)"><ng-container [ngTemplateOutlet]="mark" /></a>
        } @else {
          <span class="cell" role="listitem" [class]="c.tone" [class.busy]="c.busy" [appTip]="c.name + ' · ' + (c.note | tr)" [attr.aria-label]="c.name + ', ' + (c.note | tr)"><ng-container [ngTemplateOutlet]="mark" /></span>
        }
      }
      @if (more() > 0) {<span class="more muted">+{{ more() }}</span>}
    </div>
  `,
  styles: `.more { align-self: center; font-size: 13px; padding-left: 4px; }`,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class Cells {
  readonly cells = input.required<Cell[]>();
  readonly small = input(false);
  /** Devices that are not drawn one by one. */
  readonly more = input(0);
  readonly icons = CELL_ICONS;
}
