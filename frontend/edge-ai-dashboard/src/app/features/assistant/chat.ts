import { ChangeDetectionStrategy, Component, ElementRef, Injectable, afterRenderEffect, computed, effect, inject, signal, untracked, viewChild } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { NavigationEnd, Router } from '@angular/router';
import { Subscription, filter } from 'rxjs';
import { ApiClient, errorMessage } from '../../core/api-client';
import { AssistantChatMessage, AssistantChatReplyDto, AssistantChatRequest } from '../../core/api.models';
import { AuthService } from '../../core/auth.service';
import { Features } from '../../core/features.service';
import { AsPipe } from '../../core/format';
import { Preferences, TranslatePipe } from '../../core/preferences.service';
import { Icon } from '../../shared/icons';
import { Tip } from '../../shared/tip';
import { assistantAvailable } from './assistant';
import { ChatText } from './chat-text';

/** One line of the conversation as the browser keeps it. A failed answer is shown but never sent back. */
export interface ChatLine {
  role: 'user' | 'assistant';
  content: string;
  suggestions?: string[];
  meta?: { model: string; tokens: number; costUsd: number };
  failed?: boolean;
}

/** Longest question the platform accepts. */
export const MAX_QUESTION = 2000;
/** Lines kept in this tab, and lines sent with a question: older ones cost tokens and rarely matter. */
const KEPT = 40;
const SENT = 12;

/**
 * The conversation with the AI assistant. It lives as long as the tab and belongs to the signed-in person: it is kept
 * in this tab's session storage under their id, and dropped at sign-out. The platform keeps nothing between questions
 * but the stored answers, so every question carries the last lines of the conversation.
 */
@Injectable({ providedIn: 'root' })
export class ChatStore {
  private readonly api = inject(ApiClient);
  private readonly auth = inject(AuthService);
  private readonly preferences = inject(Preferences);
  readonly lines = signal<ChatLine[]>([]);
  readonly busy = signal(false);
  readonly open = signal(false);
  private owner: string | null = null;
  private pending?: Subscription;

  constructor() {
    effect(() => {
      const user = this.auth.user()?.id ?? null;
      untracked(() => this.switchTo(user));
    });
  }

  /** Asks a question about the page at this console address. */
  ask(question: string, page: string): void {
    const content = question.trim().slice(0, MAX_QUESTION);
    if (!content || this.busy()) return;
    this.lines.update((l) => [...l, { role: 'user', content }]);
    this.send(page);
  }

  /** Drops the failed answer and sends the conversation again. */
  retry(page: string): void {
    if (this.busy() || !this.lines().at(-1)?.failed) return;
    this.lines.update((l) => l.slice(0, -1));
    this.send(page);
  }

  /** Starts a new conversation; an answer still on its way is discarded. */
  clear(): void {
    this.pending?.unsubscribe();
    this.busy.set(false);
    this.lines.set([]);
    this.persist();
  }

  private send(page: string): void {
    const messages: AssistantChatMessage[] = this.lines()
      .filter((l) => !l.failed)
      .slice(-SENT)
      .map(({ role, content }) => ({ role, content }));
    const request: AssistantChatRequest = { messages, language: this.preferences.language(), page };
    this.busy.set(true);
    this.persist();
    this.pending = this.api.post<AssistantChatReplyDto>('assistant/chat', request).subscribe({
      next: (r) => this.answer({ role: 'assistant', content: r.reply, suggestions: r.suggestions, meta: { model: r.model, tokens: r.inputTokens + r.outputTokens, costUsd: r.costUsd } }),
      error: (e: unknown) => this.answer({ role: 'assistant', content: errorMessage(e), failed: true }),
    });
  }

  private answer(line: ChatLine): void {
    this.busy.set(false);
    this.lines.update((l) => [...l, line]);
    this.persist();
  }

  private switchTo(user: string | null): void {
    if (user === this.owner) return;
    this.pending?.unsubscribe();
    this.busy.set(false);
    if (this.owner && !user) sessionStorage.removeItem(key(this.owner));
    this.owner = user;
    this.open.set(false);
    this.lines.set(user ? restore(user) : []);
  }

  private persist(): void {
    if (!this.owner) return;
    const kept = this.lines().slice(-KEPT);
    if (kept.length) sessionStorage.setItem(key(this.owner), JSON.stringify(kept));
    else sessionStorage.removeItem(key(this.owner));
  }
}

const key = (user: string) => `edgeai.chat.${user}`;

function restore(user: string): ChatLine[] {
  try {
    const lines = JSON.parse(sessionStorage.getItem(key(user)) ?? '[]') as unknown;
    return Array.isArray(lines) ? lines.filter((l): l is ChatLine => (l?.role === 'user' || l?.role === 'assistant') && typeof l?.content === 'string') : [];
  } catch {
    return [];
  }
}

/** Questions that fit the page: the record on it first, then the fleet. */
export function starters(path: string): string[] {
  const record = /^\/(devices|registry|deployments|models)\/[0-9a-f-]{36}(\/|$)/i.exec(path)?.[1];
  const first =
    record === 'devices' || record === 'registry'
      ? 'Is this device healthy?'
      : record === 'deployments'
        ? 'Why is this deployment in its current state?'
        : record === 'models'
          ? 'Is the newest version of this model ready for release?'
          : null;
  const fleet = ['Which devices need attention?', 'What happened in the last deployment?', 'Are there any drift alerts?', 'How do I deploy a model to the fleet?'];
  return first ? [first, ...fleet.slice(0, 3)] : fleet;
}

/** The chat with the AI assistant: a button at the bottom right of every page that opens the conversation. */
@Component({
  selector: 'app-chat',
  imports: [Icon, Tip, TranslatePipe, AsPipe, ChatText],
  template: `
    @if (ready()) {
      @if (!store.open()) {
        <button type="button" class="fab" (click)="show()" [attr.aria-label]="'Ask the AI Assistant' | tr" appTip="Ask the AI Assistant">
          <app-icon name="sparkles" [size]="22" />
          @if (store.busy()) {<span class="dot" aria-hidden="true"></span>}
        </button>
      } @else {
        <section class="chat" role="dialog" [attr.aria-label]="'AI Assistant' | tr" (keydown.escape)="hide()">
          <header>
            <span class="spark"><app-icon name="sparkles" [size]="18" /></span>
            <div class="title"><h2>{{ 'AI Assistant' | tr }}</h2><p>{{ 'Answers from the platform data you may see' | tr }}</p></div>
            <button type="button" class="icon-btn" (click)="store.clear()" [disabled]="!store.lines().length" [attr.aria-label]="'New Conversation' | tr" appTip="New Conversation"><app-icon name="refresh" [size]="18" /></button>
            <button type="button" class="icon-btn" (click)="hide()" [attr.aria-label]="'Close' | tr" appTip="Close"><app-icon name="x" [size]="18" /></button>
          </header>
          <div class="log" #log aria-live="polite">
            @if (!store.lines().length) {
              <div class="hello">
                <p>{{ 'Ask me about your devices, deployments, models and alerts. I answer from the live platform data.' | tr }}</p>
                <div class="chips">@for (q of starters(); track q) {<button type="button" class="chip" (click)="ask(text(q))">{{ q | tr }}</button>}</div>
              </div>
            }
            @for (line of store.lines(); track $index; let last = $last) {
              @if (line.role === 'user') {
                <div class="msg user">{{ line.content }}</div>
              } @else if (line.failed) {
                <div class="msg failed" role="alert">
                  <app-icon name="alert-circle" [size]="16" /><span>{{ line.content }}</span>
                  @if (last) {<button type="button" class="btn small" (click)="retry()" [disabled]="store.busy()">{{ 'Try Again' | tr }}</button>}
                </div>
              } @else {
                <div class="msg bot">
                  <app-chat-text [text]="line.content" />
                  @if (line.meta; as m) {<small class="meta">{{ m.model }} · {{ m.tokens | as: 'count' }} {{ 'tokens' | tr }} · {{ money(m.costUsd) }}</small>}
                </div>
                @if (last && !store.busy() && line.suggestions?.length) {
                  <div class="chips">@for (q of line.suggestions; track q) {<button type="button" class="chip" (click)="ask(q)">{{ q }}</button>}</div>
                }
              }
            }
            @if (store.busy()) {
              <div class="msg bot typing" role="status"><span class="dots" aria-hidden="true"><i></i><i></i><i></i></span>{{ 'Reading the platform data…' | tr }}</div>
            }
          </div>
          <form (submit)="$event.preventDefault(); send()">
            <textarea #box rows="1" [attr.maxlength]="max" [value]="draft()" (input)="typed(box)" (keydown.enter)="enter($event)" [placeholder]="'Ask about devices, deployments, models or alerts…' | tr" [attr.aria-label]="'Your question' | tr"></textarea>
            <button type="submit" class="send" [disabled]="!draft().trim() || store.busy()" [attr.aria-label]="'Send' | tr" appTip="Send"><app-icon name="send" [size]="17" /></button>
          </form>
          <p class="note">{{ 'The assistant reads only what your role may see and cannot change anything. Check important figures before you act.' | tr }}</p>
        </section>
      }
    }
  `,
  styles: `
    :host { position: fixed; right: 24px; bottom: 24px; z-index: 35; }
    .fab { position: relative; display: grid; place-items: center; width: 54px; height: 54px; border: 0; border-radius: 50%; background: var(--accent); color: var(--on-accent); box-shadow: var(--shadow-md); cursor: pointer; transition: transform .14s var(--ease), background .14s; }
    .fab:hover { background: var(--accent-hover); transform: translateY(-2px); }
    .fab .dot { position: absolute; top: 4px; right: 4px; width: 11px; height: 11px; border-radius: 50%; background: var(--warning); border: 2px solid var(--surface); animation: pulse 1.4s infinite; }
    .chat { display: flex; flex-direction: column; width: min(420px, calc(100vw - 32px)); height: min(640px, calc(100vh - 100px)); background: var(--surface); border: 1px solid var(--line); border-radius: 16px; box-shadow: var(--shadow-md); overflow: hidden; animation: enter .2s var(--ease) both; }
    header { display: flex; align-items: center; gap: 10px; padding: 12px 10px 12px 14px; border-bottom: 1px solid var(--line); }
    .spark { display: grid; place-items: center; width: 34px; height: 34px; border-radius: 10px; background: var(--indigo-soft); color: var(--indigo); flex: none; }
    .title { flex: 1; min-width: 0; }
    h2 { margin: 0; font-size: 15px; }
    .title p { margin: 1px 0 0; color: var(--muted); font-size: 12.5px; }
    .icon-btn:disabled { opacity: .45; cursor: default; background: none; }
    .log { flex: 1; overflow-y: auto; padding: 14px; display: flex; flex-direction: column; gap: 10px; overscroll-behavior: contain; }
    .hello p { margin: 0 0 12px; color: var(--muted); line-height: 1.55; }
    .msg { max-width: 90%; padding: 9px 13px; border-radius: 14px; line-height: 1.55; font-size: 14px; overflow-wrap: anywhere; animation: enter .18s var(--ease) both; }
    .user { align-self: flex-end; background: var(--accent); color: var(--on-accent); border-bottom-right-radius: 4px; white-space: pre-wrap; }
    .bot { align-self: flex-start; background: var(--sunken); border-bottom-left-radius: 4px; }
    .failed { align-self: flex-start; display: flex; flex-wrap: wrap; align-items: flex-start; gap: 8px; background: var(--critical-soft); border-bottom-left-radius: 4px; }
    .failed app-icon { color: var(--critical); margin-top: 3px; }
    .failed span { flex: 1; min-width: 160px; }
    .meta { display: block; margin-top: 6px; color: var(--muted); font-size: 11.5px; }
    .chips { display: flex; flex-wrap: wrap; gap: 6px; }
    .chip { border: 1px solid var(--line-strong); background: var(--surface); color: var(--text); border-radius: 999px; padding: 6px 12px; font: inherit; font-size: 12.5px; line-height: 1.35; text-align: left; cursor: pointer; transition: border-color .14s, color .14s; }
    .chip:hover { border-color: var(--accent); color: var(--accent); }
    .typing { display: flex; align-items: center; gap: 10px; color: var(--muted); font-size: 13px; }
    .dots { display: inline-flex; gap: 4px; }
    .dots i { width: 6px; height: 6px; border-radius: 50%; background: currentColor; animation: blink 1.2s infinite both; }
    .dots i:nth-child(2) { animation-delay: .2s; }
    .dots i:nth-child(3) { animation-delay: .4s; }
    @keyframes blink { 0%, 80%, 100% { opacity: .25; } 40% { opacity: 1; } }
    form { display: flex; align-items: flex-end; gap: 8px; padding: 10px 12px 6px; border-top: 1px solid var(--line); }
    textarea { flex: 1; resize: none; min-height: 40px; max-height: 132px; padding: 9px 12px; border: 1px solid var(--line-strong); border-radius: 12px; background: var(--surface); color: var(--text); font: inherit; font-size: 14px; line-height: 1.45; }
    textarea:focus { outline: 2px solid color-mix(in srgb, var(--accent) 45%, transparent); outline-offset: 0; border-color: var(--accent); }
    .send { display: grid; place-items: center; width: 40px; height: 40px; flex: none; border: 0; border-radius: 12px; background: var(--accent); color: var(--on-accent); cursor: pointer; }
    .send:disabled { opacity: .45; cursor: default; }
    .note { margin: 0; padding: 0 14px 10px; color: var(--muted); font-size: 11.5px; line-height: 1.45; }
    @media (max-width: 640px) {
      :host { right: 16px; bottom: 16px; }
      .chat { position: fixed; inset: 0; width: auto; height: auto; border-radius: 0; border: 0; }
    }
    @media print { :host { display: none; } }
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class Chat {
  readonly store = inject(ChatStore);
  private readonly api = inject(ApiClient);
  private readonly features = inject(Features);
  private readonly router = inject(Router);
  private readonly preferences = inject(Preferences);
  private readonly configured = signal(false);
  private readonly path = signal(this.router.url.split(/[?#]/)[0]);
  private readonly log = viewChild<ElementRef<HTMLElement>>('log');
  private readonly box = viewChild<ElementRef<HTMLTextAreaElement>>('box');
  readonly max = MAX_QUESTION;
  readonly draft = signal('');
  readonly ready = computed(() => this.features.on('assistant') && this.configured());
  readonly starters = computed(() => starters(this.path()));

  constructor() {
    void assistantAvailable(this.api).then((on) => this.configured.set(on));
    this.router.events.pipe(filter((e) => e instanceof NavigationEnd), takeUntilDestroyed()).subscribe((e) => {
      this.path.set(e.urlAfterRedirects.split(/[?#]/)[0]);
      // On a phone the chat covers the page: after a link was followed, show the page.
      if (globalThis.innerWidth <= 640) this.hide();
    });
    // Keep the newest line in view.
    afterRenderEffect(() => {
      this.store.lines();
      this.store.busy();
      const log = this.log()?.nativeElement;
      if (log) log.scrollTop = log.scrollHeight;
    });
  }

  show(): void {
    this.store.open.set(true);
    setTimeout(() => this.box()?.nativeElement.focus());
  }

  hide(): void {
    this.store.open.set(false);
  }

  ask(question: string): void {
    this.store.ask(question, this.router.url);
    setTimeout(() => this.box()?.nativeElement.focus());
  }

  send(): void {
    if (!this.draft().trim() || this.store.busy()) return;
    this.ask(this.draft());
    this.draft.set('');
    const box = this.box()?.nativeElement;
    if (box) {
      box.value = '';
      this.grow(box);
    }
  }

  retry(): void {
    this.store.retry(this.router.url);
  }

  /** A starter question in the language of the console, as the person would have typed it. */
  text(english: string): string {
    return this.preferences.text(english);
  }

  typed(box: HTMLTextAreaElement): void {
    this.draft.set(box.value);
    this.grow(box);
  }

  /** Enter sends; Shift+Enter, and Enter while an input method is composing, add to the text. */
  enter(event: Event): void {
    const key = event as KeyboardEvent;
    if (key.shiftKey || key.isComposing) return;
    event.preventDefault();
    this.send();
  }

  money(usd: number): string {
    return new Intl.NumberFormat('en-US', { style: 'currency', currency: 'USD', minimumFractionDigits: 2, maximumFractionDigits: 4 }).format(usd);
  }

  /** The box grows with the text up to a few lines, then scrolls. */
  private grow(box: HTMLTextAreaElement): void {
    box.style.height = 'auto';
    box.style.height = `${Math.min(box.scrollHeight + 2, 132)}px`;
  }
}
