import { ChangeDetectionStrategy, Component, computed, input, output } from '@angular/core';
import { TranslatePipe } from '../core/preferences.service';

export type SegmentTone = 'good' | 'warning' | 'critical' | 'info' | 'neutral' | 'series-2' | 'series-3' | 'series-4';

export interface Segment {
  name: string;
  value: number;
  tone: SegmentTone;
}

const COLORS: Record<SegmentTone, string> = {
  good: 'var(--fill-good)', warning: 'var(--fill-warning)', critical: 'var(--fill-critical)', info: 'var(--series-1)', neutral: 'var(--muted)',
  'series-2': 'var(--series-2)', 'series-3': 'var(--series-3)', 'series-4': 'var(--series-4)',
};

const SIZE = 132;
const RADIUS = 52;
const STROKE = 16;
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
        <text class="total" [attr.x]="centre" [attr.y]="centre + 2" text-anchor="middle">{{ total() }}</text>
        <text class="caption" [attr.x]="centre" [attr.y]="centre + 20" text-anchor="middle">{{ label() | tr }}</text>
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
  readonly summary = computed(() => `${this.total()} ${this.label()}: ${this.segments().map((s) => `${s.name} ${s.value}`).join(', ')}`);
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

/** Numbered steps of a task. Finished steps can be opened again until the task is locked. */
@Component({
  selector: 'app-stepper',
  imports: [TranslatePipe],
  template: `
    <ol class="stepper">
      @for (s of steps(); track s; let i = $index) {
        <li [class.done]="i < current()" [class.current]="i === current()">
          <button type="button" [disabled]="locked() || i >= current()" [attr.aria-current]="i === current() ? 'step' : null" (click)="chosen.emit(i)">
            <span class="dot">{{ i < current() ? '✓' : i + 1 }}</span>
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
