import { ChangeDetectionStrategy, Component, computed, inject, input, signal } from '@angular/core';
import { ApiClient, errorMessage } from '../../core/api-client';
import { AssistantAnswerDto, AssistantStatusDto } from '../../core/api.models';
import { Features } from '../../core/features.service';
import { AsPipe } from '../../core/format';
import { Preferences, TranslatePipe } from '../../core/preferences.service';
import { Icon } from '../../shared/icons';
import { Badge } from '../../shared/ui';

/** Whether the platform has a key for the language model; loaded once after sign-in. */
let status: Promise<AssistantStatusDto | null> | undefined;

/** True when the assistant is switched on and has a key. The cards and the chat stay hidden otherwise. */
export function assistantAvailable(api: ApiClient): Promise<boolean> {
  status ??= new Promise((resolve) => api.get<AssistantStatusDto>('assistant/status').subscribe({ next: resolve, error: () => resolve(null) }));
  return status.then((s) => !!s?.enabled && !!s?.configured);
}

/**
 * One question to the AI assistant about the record on the page. The browser sends only the record's id and the
 * language; the platform reads its own data, asks the model and stores the answer with its cost. The answer is
 * advice: the buttons that act stay where they are, and the note under the answer says so.
 */
@Component({
  selector: 'app-assistant',
  imports: [Icon, Badge, AsPipe, TranslatePipe],
  template: `
    @if (ready()) {
      <section class="card assistant" [attr.aria-busy]="busy()">
        <div class="head">
          <span class="spark"><app-icon name="sparkles" [size]="18" /></span>
          <div><h2>{{ heading() | tr }}</h2>@if (!answer()) {<p class="support">{{ (busy() ? 'Reading the platform data…' : intro()) | tr }}</p>}</div>
          <button type="button" class="btn" [disabled]="busy()" (click)="ask()">
            @if (busy()) {<app-icon name="loader" [size]="16" [spin]="true" />{{ 'Thinking…' | tr }}}
            @else if (answer()) {<app-icon name="refresh" [size]="16" />{{ 'Ask Again' | tr }}}
            @else {<app-icon name="sparkles" [size]="16" />{{ action() | tr }}}
          </button>
        </div>
        @if (error(); as e) {<div class="form-error" role="alert"><app-icon name="alert-circle" /><span>{{ e }}</span></div>}
        @if (busy() && !answer()) {<div class="skeleton wait"><span style="width: 70%"></span><span style="width: 92%"></span><span style="width: 55%"></span></div>}
        @if (answer(); as a) {
          <div class="answer">
            <div class="verdict"><app-badge [value]="tone(a)" [text]="word(a)" /><strong>{{ a.verdict }}</strong></div>
            <p class="text">{{ a.summary }}</p>
            @if (a.findings.length) {
              <ul class="findings">
                @for (f of a.findings; track $index) {
                  <li [class]="f.severity"><app-icon [name]="f.severity === 'critical' ? 'x-circle' : f.severity === 'warning' ? 'warning' : 'info'" [size]="17" /><div><strong>{{ f.title }}</strong><span>{{ f.detail }}</span></div></li>
                }
              </ul>
            }
            @if (a.actions.length) {
              <div class="next"><h3>{{ 'Suggested Next Steps' | tr }}</h3><ol>@for (s of a.actions; track $index) {<li>{{ s }}</li>}</ol></div>
            }
            <p class="foot">{{ 'Written by AI from the platform data. Check it against the figures on this page before you act.' | tr }} {{ 'Confidence' | tr }}: {{ a.confidence | tr }}. {{ a.model }}, {{ a.inputTokens + a.outputTokens | as: 'count' }} {{ 'tokens' | tr }}, {{ money(a.costUsd) }}@if (a.cached) { ({{ 'from cache' | tr }})}</p>
          </div>
        }
      </section>
    }
  `,
  styles: `
    :host { display: block; }
    .head { display: flex; align-items: center; gap: 14px; flex-wrap: wrap; }
    .head > div { flex: 1; min-width: 200px; }
    .head h2 { font-size: var(--t-card); }
    .head p { margin: 1px 0 0; }
    .spark { display: grid; place-items: center; width: 38px; height: 38px; border-radius: 11px; background: var(--indigo-soft); color: var(--indigo); flex: none; }
    .form-error { margin: 14px 0 0; }
    .wait { margin-top: 18px; }
    .answer { margin-top: 16px; padding-top: 16px; border-top: 1px solid var(--line); animation: enter .3s var(--ease) both; }
    .verdict { display: flex; align-items: center; gap: 12px; flex-wrap: wrap; margin-bottom: 8px; }
    .verdict strong { font-size: 16px; }
    .text { line-height: 1.6; margin: 0 0 14px; max-width: 90ch; }
    .findings { list-style: none; margin: 0 0 16px; padding: 0; display: grid; gap: 8px; }
    .findings li { display: flex; gap: 11px; padding: 11px 14px; border-radius: 10px; background: var(--sunken); }
    .findings app-icon { color: var(--accent); margin-top: 1px; }
    .findings .warning app-icon { color: var(--warning); }
    .findings .critical app-icon { color: var(--critical); }
    .findings div { display: grid; gap: 1px; }
    .findings strong { font-size: 13.5px; }
    .findings span { color: var(--muted); font-size: 13px; }
    .next h3 { font-size: 13.5px; margin: 0 0 6px; }
    .next ol { margin: 0 0 14px; padding-left: 20px; display: grid; gap: 4px; }
    .foot { margin: 0; color: var(--muted); font-size: 12.5px; }
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class Assistant {
  private readonly api = inject(ApiClient);
  private readonly prefs = inject(Preferences);
  private readonly features = inject(Features);
  /** Path under /api/assistant that answers the question, for example campaigns/{id}/explain. */
  readonly path = input.required<string>();
  readonly heading = input('AI Assistant');
  readonly action = input('Explain With AI');
  readonly intro = input('The assistant reads the records behind this page and explains them in plain words.');
  readonly busy = signal(false);
  readonly error = signal<string | null>(null);
  readonly answer = signal<AssistantAnswerDto | null>(null);
  private readonly configured = signal(false);
  readonly ready = computed(() => this.features.on('assistant') && this.configured());

  constructor() {
    void assistantAvailable(this.api).then((on) => this.configured.set(on));
  }

  ask(): void {
    this.busy.set(true);
    this.error.set(null);
    this.api.post<AssistantAnswerDto>(`assistant/${this.path()}?language=${this.prefs.language()}`).subscribe({
      next: (a) => {
        this.answer.set(a);
        this.busy.set(false);
      },
      error: (e: unknown) => {
        this.error.set(errorMessage(e));
        this.busy.set(false);
      },
    });
  }

  /** The verdict badge takes its colour from the worst finding, never from words in the verdict. */
  tone(a: AssistantAnswerDto): string {
    if (a.findings.some((f) => f.severity === 'critical')) return 'Critical';
    if (a.findings.some((f) => f.severity === 'warning')) return 'Warning';
    return 'Normal';
  }

  word(a: AssistantAnswerDto): string {
    return { Critical: 'Action needed', Warning: 'Attention', Normal: 'All good' }[this.tone(a)]!;
  }

  money(usd: number): string {
    return new Intl.NumberFormat('en-US', { style: 'currency', currency: 'USD', minimumFractionDigits: 2, maximumFractionDigits: 4 }).format(usd);
  }
}
