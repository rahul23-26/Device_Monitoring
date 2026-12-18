import { ChangeDetectionStrategy, Component, DestroyRef, Directive, ElementRef, inject, input } from '@angular/core';
import { Preferences, TranslatePipe } from '../core/preferences.service';
import { Icon } from './icons';

const EDGE = 8;

/** Short explanation shown beside an element on hover and on keyboard focus. */
@Directive({
  selector: '[appTip]',
  host: { '(mouseenter)': 'show()', '(focus)': 'show()', '(mouseleave)': 'hide()', '(blur)': 'hide()', '(click)': 'hide()', '(document:keydown.escape)': 'hide()' },
})
export class Tip {
  private readonly element = inject<ElementRef<HTMLElement>>(ElementRef).nativeElement;
  private readonly preferences = inject(Preferences);
  readonly appTip = input.required<string>();
  readonly tipSide = input<'top' | 'right'>('top');
  private box?: HTMLElement;

  constructor() {
    inject(DestroyRef).onDestroy(() => this.hide());
  }

  show(): void {
    if (!this.appTip() || this.box) return;
    const box = document.createElement('div');
    box.className = 'tooltip';
    box.setAttribute('role', 'tooltip');
    box.textContent = this.preferences.text(this.appTip());
    document.body.append(box);
    this.box = box;
    const at = this.element.getBoundingClientRect();
    const size = box.getBoundingClientRect();
    const right = this.tipSide() === 'right';
    const left = right ? at.right + EDGE : at.left + at.width / 2 - size.width / 2;
    const above = at.top - size.height - EDGE;
    const top = right ? at.top + at.height / 2 - size.height / 2 : above < EDGE ? at.bottom + EDGE : above;
    box.style.left = `${Math.max(EDGE, Math.min(left, innerWidth - size.width - EDGE))}px`;
    box.style.top = `${Math.max(EDGE, top)}px`;
  }

  hide(): void {
    this.box?.remove();
    this.box = undefined;
  }
}

/** Small symbol beside a technical term that explains it. */
@Component({
  selector: 'app-hint',
  imports: [Icon, Tip, TranslatePipe],
  template: `<span tabindex="0" role="note" [attr.aria-label]="text() | tr" [appTip]="text()"><app-icon name="help" [size]="14" /></span>`,
  styles: `:host { display: inline-flex; vertical-align: middle; margin-left: 5px; } span { display: inline-flex; color: var(--muted); opacity: .75; border-radius: 50%; cursor: help; } span:hover { opacity: 1; }`,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class Hint {
  readonly text = input.required<string>();
}
