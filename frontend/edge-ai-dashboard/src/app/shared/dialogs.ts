import { ChangeDetectionStrategy, Component, ElementRef, Injectable, computed, effect, inject, input, output, signal, viewChild } from '@angular/core';
import { errorMessage } from '../core/api-client';
import { TranslatePipe } from '../core/preferences.service';
import { Icon } from './icons';

export interface Confirmation {
  title: string;
  text: string;
  confirm: string;
  /** What will happen, one line each. */
  points?: string[];
  danger?: boolean;
  /** Asks for a reason, which is recorded in the audit log. */
  reason?: string;
  /** The user must type this text first. For actions that cannot be undone. */
  type?: string;
}

interface Toast {
  id: number;
  text: string;
  failed: boolean;
}

/** Confirmation dialogs and short messages. */
@Injectable({ providedIn: 'root' })
export class Feedback {
  readonly question = signal<Confirmation | null>(null);
  readonly toasts = signal<Toast[]>([]);
  private answer?: (value: string | null) => void;
  private nextId = 1;

  /** Resolves to the reason (or an empty text) when confirmed, to null when cancelled. */
  confirm(question: Confirmation): Promise<string | null> {
    this.answer?.(null);
    this.question.set(question);
    return new Promise((resolve) => (this.answer = resolve));
  }

  close(value: string | null): void {
    this.question.set(null);
    this.answer?.(value);
    this.answer = undefined;
  }

  done(text: string): void {
    this.toast(text, false, 4000);
  }

  failed(error: unknown): void {
    this.toast(typeof error === 'string' ? error : errorMessage(error), true, 9000);
  }

  dismiss(id: number): void {
    this.toasts.update((list) => list.filter((t) => t.id !== id));
  }

  private toast(text: string, failed: boolean, milliseconds: number): void {
    const id = this.nextId++;
    this.toasts.update((list) => [...list.slice(-3), { id, text, failed }]);
    setTimeout(() => this.dismiss(id), milliseconds);
  }
}

/** Window above the page. The browser keeps the focus inside and closes it on Escape. */
@Component({
  selector: 'app-dialog',
  imports: [Icon, TranslatePipe],
  template: `
    <dialog #dialog [class.wide]="wide()" [attr.aria-label]="heading() | tr" (cancel)="$event.preventDefault(); closed.emit()">
      <header>
        <h2>{{ heading() | tr }}</h2>
        <button type="button" class="icon-btn" [attr.aria-label]="'Close' | tr" (click)="closed.emit()"><app-icon name="x" /></button>
      </header>
      <ng-content />
    </dialog>
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class Dialog {
  readonly heading = input.required<string>();
  readonly wide = input(false);
  readonly closed = output<void>();
  private readonly dialog = viewChild.required<ElementRef<HTMLDialogElement>>('dialog');

  constructor() {
    effect(() => {
      const element = this.dialog().nativeElement;
      if (!element.open) {
        element.showModal?.();
      }
    });
  }
}

/** Shows what the Feedback service asks or reports. Used once, in the root component. */
@Component({
  selector: 'app-feedback',
  imports: [Dialog, Icon, TranslatePipe],
  template: `
    @if (feedback.question(); as q) {
      <app-dialog [heading]="q.title" (closed)="finish(null)">
        <form (submit)="$event.preventDefault(); finish(reason())">
          <p class="muted">{{ q.text | tr }}</p>
          @if (q.points; as points) {<ul class="points">@for (p of points; track p) {<li><app-icon name="check" [size]="15" />{{ p | tr }}</li>}</ul>}
          @if (q.reason) {
            <label class="field"><span>{{ q.reason | tr }}</span>
              <textarea rows="3" maxlength="500" required [value]="reason()" (input)="reason.set($any($event.target).value)"></textarea>
            </label>
          }
          @if (q.type) {
            <label class="field"><span>Type <strong>{{ q.type }}</strong> to confirm</span>
              <input autocomplete="off" [value]="typed()" (input)="typed.set($any($event.target).value)" />
            </label>
          }
          <footer>
            <button type="button" class="btn" (click)="finish(null)">{{ 'Cancel' | tr }}</button>
            <button type="submit" class="btn" [class.danger]="q.danger" [class.primary]="!q.danger" [disabled]="!ready()">{{ q.confirm | tr }}</button>
          </footer>
        </form>
      </app-dialog>
    }
    <div class="toasts" aria-live="polite">
      @for (t of feedback.toasts(); track t.id) {
        <div class="toast" [class.failed]="t.failed" [attr.role]="t.failed ? 'alert' : 'status'">
          <app-icon [name]="t.failed ? 'alert-circle' : 'check-circle'" [size]="19" />
          <span>@if (t.failed) {<strong>{{ 'That did not work' | tr }}</strong>}{{ t.text | tr }}</span>
          <button type="button" class="icon-btn" [attr.aria-label]="'Dismiss' | tr" (click)="feedback.dismiss(t.id)"><app-icon name="x" [size]="15" /></button>
        </div>
      }
    </div>
  `,
  styles: `.points { list-style: none; margin: 0 0 16px; padding: 0; display: grid; gap: 7px; } .points li { display: flex; gap: 9px; align-items: baseline; } .points app-icon { color: var(--good); position: relative; top: 2px; }`,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class FeedbackHost {
  readonly feedback = inject(Feedback);
  readonly reason = signal('');
  readonly typed = signal('');
  readonly ready = computed(() => {
    const q = this.feedback.question();
    return !!q && (!q.reason || this.reason().trim().length >= 3) && (!q.type || this.typed() === q.type);
  });

  finish(value: string | null): void {
    this.reason.set('');
    this.typed.set('');
    this.feedback.close(value?.trim() ?? null);
  }
}
