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
      <section class="card assistant" [class.open]="answer()">
        <div class="card-head">
          <h2><app-icon name="sparkles" [size]="18" /> {{ heading() | tr }}</h2>
          <div class="actions">
            @if (answer(); as a) {<span class="muted small">{{ a.model }} · {{ a.inputTokens + a.outputTokens | as: 'count' }} {{ 'tokens' | tr }} · {{ money(a.costUsd) }}@if (a.cached) { · {{ 'from cache' | tr }}}</span>}
            <button type="button" class="btn" [class.primary]="!answer()" [disabled]="busy()" (click)="ask()">
              @if (busy()) {<app-icon name="refresh" [size]="16" [spin]="true" /> {{ 'Thinking…' | tr }}}
              @else if (answer()) {<app-icon name="refresh" [size]="16" /> {{ 'Ask again' | tr }}}
              @else {<app-icon name="sparkles" [size]="16" /> {{ action() | tr }}}
            </button>
          </div>
        </div>
        @if (error(); as e) {<p class="form-error" role="alert">{{ e }}</p>}
        @if (answer(); as a) {
          <div class="verdict"><app-badge [value]="tone(a)" /><strong>{{ a.verdict }}</strong><span class="muted">{{ 'Confidence' | tr }}: {{ a.confidence | tr }}</span></div>
          <p class="summary">{{ a.summary }}</p>
          @if (a.findings.length) {
            <ul class="findings">
              @for (f of a.findings; track $index) {
                <li [class]="f.severity"><app-icon [name]="f.severity === 'critical' ? 'x-circle' : f.severity === 'warning' ? 'warning' : 'info'" [size]="16" /><div><strong>{{ f.title }}</strong><span>{{ f.detail }}</span></div></li>
              }
            </ul>
          }
          @if (a.actions.length) {
            <div class="next"><strong>{{ 'Suggested next steps' | tr }}</strong><ol>@for (s of a.actions; track $index) {<li>{{ s }}</li>}</ol></div>
          }
          <p class="muted small">{{ 'Written by the language model from the platform data at the time of asking. Check it against the figures on this page before acting.' | tr }}</p>
        } @else if (!busy() && !error()) {
          <p class="muted">{{ intro() | tr }}</p>
        }
      </section>
    }
  `,
  styles: `
    .assistant h2 { display: flex; align-items: center; gap: 8px; }
    .assistant h2 app-icon { color: var(--accent); }
    .assistant .actions { display: flex; align-items: center; gap: 12px; flex-wrap: wrap; }
    .verdict { display: flex; align-items: center; gap: 12px; flex-wrap: wrap; margin-bottom: 8px; }
    .verdict strong { font-size: 1.05rem; }
    .summary { font-size: 1.02rem; line-height: 1.55; margin: 0 0 12px; }
    .findings { list-style: none; margin: 0 0 12px; padding: 0; display: grid; gap: 8px; }
    .findings li { display: flex; gap: 10px; padding: 10px 12px; border-radius: var(--radius-sm, 8px); background: var(--surface-2, var(--sunken)); border-left: 3px solid var(--muted); }
    .findings li.warning { border-left-color: var(--warning); }
    .findings li.warning app-icon { color: var(--warning); }
    .findings li.critical { border-left-color: var(--critical); }
    .findings li.critical app-icon { color: var(--critical); }
    .findings li.info app-icon { color: var(--info, var(--accent)); }
    .findings li div { display: grid; gap: 2px; }
    .findings li span { color: var(--muted); font-size: 0.93rem; }
    .next ol { margin: 6px 0 12px; padding-left: 22px; display: grid; gap: 4px; }
    .small { font-size: 0.85rem; }
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class Assistant {
  private readonly api = inject(ApiClient);
  private readonly prefs = inject(Preferences);
  private readonly features = inject(Features);
  /** Path under /api/assistant that answers the question, for example campaigns/{id}/explain. */
  readonly path = input.required<string>();
  readonly heading = input('AI assistant');
  readonly action = input('Explain with AI');
  readonly intro = input('The assistant reads the platform records behind this page and explains them in plain words.');
  readonly busy = signal(false);
  readonly error = signal<string | null>(null);
  readonly answer = signal<AssistantAnswerDto | null>(null);
  private readonly configured = signal(false);
  readonly ready = computed(() => this.features.on('assistant') && this.configured());

  constructor() {
    status ??= new Promise((resolve) => this.api.get<AssistantStatusDto>('assistant/status').subscribe({ next: resolve, error: () => resolve(null) }));
    void status.then((s) => this.configured.set(!!s?.enabled && !!s?.configured));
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
    return 'Info';
  }

  money(usd: number): string {
    return new Intl.NumberFormat('en-US', { style: 'currency', currency: 'USD', minimumFractionDigits: 2, maximumFractionDigits: 4 }).format(usd);
  }
}
