import { ChangeDetectionStrategy, Component, effect, inject, input, signal, untracked } from '@angular/core';
import { ApiClient } from '../../core/api-client';
import { EvaluationDto, ModelVersionDto } from '../../core/api.models';
import { AsPipe } from '../../core/format';
import { Loader } from '../../core/loader';
import { TranslatePipe } from '../../core/preferences.service';
import { Dialog, Feedback } from '../../shared/dialogs';
import { Icon } from '../../shared/icons';
import { Hint } from '../../shared/tip';
import { Badge, Empty, State } from '../../shared/ui';
import { Assistant } from '../assistant/assistant';

/** Quality and speed of every version, measured by the platform on generated samples. */
@Component({
  selector: 'app-evaluations',
  imports: [Badge, State, Empty, Dialog, Icon, Hint, AsPipe, TranslatePipe, Assistant],
  template: `
    <section class="card">
      <div class="card-head">
        <h2>{{ 'Quality Tests' | tr }}</h2>
        @if (manage() && version(); as v) {<div class="actions"><label class="limit">{{ 'Anomaly threshold' | tr }}<app-hint text="A sample with a higher score counts as an anomaly. Use the value the devices will use: 1.0 for the demo models; for a trained model see its release notes." /><input type="number" min="0.01" step="0.01" [value]="threshold()" (input)="threshold.set(+$any($event.target).value || 1)" /></label><button type="button" class="btn small" [disabled]="busy()" (click)="run(v)"><app-icon [name]="busy() ? 'loader' : 'flask'" [spin]="busy()" [size]="14" />{{ busy() ? ('Testing…' | tr) : ('Test Version' | tr) + ' ' + v.version }}</button></div>}
      </div>
      @if (results.data(); as list) {
        @if (list.length) {
          <div class="table-wrap"><table>
            <thead><tr><th>{{ 'Version' | tr }}</th><th>{{ 'Result' | tr }}</th><th class="num">{{ 'Accuracy' | tr }} <app-hint text="How well the model separates normal from abnormal samples: 1.000 is perfect, 0.500 is guessing (AUC)." /></th><th class="num">{{ 'Precision' | tr }} <app-hint text="Share of raised alarms that were real." /></th><th class="num">{{ 'Recall' | tr }} <app-hint text="Share of real anomalies that were found." /></th><th class="num">{{ 'False Alarms' | tr }}</th><th class="num">{{ 'Latency' | tr }} <app-hint text="95% of all test inferences were faster than this." /></th><th>{{ 'Tested' | tr }}</th><th></th></tr></thead>
            <tbody>@for (e of list; track e.id) {
              <tr><td><span class="ver">{{ e.version }}</span></td><td><app-badge [value]="e.passed ? 'Pass' : 'Fail'" /></td><td class="num">{{ e.metrics.auc | as: 'three' }}</td><td class="num">{{ e.metrics.precision | as: 'percent' }}</td><td class="num">{{ e.metrics.recall | as: 'percent' }}</td><td class="num">{{ e.metrics.falseAlarmRate | as: 'percent' }}</td>
                <td class="num">{{ e.metrics.latencyP95Ms | as: 'ms' }}</td><td class="nowrap">{{ e.createdAt | as: 'ago' }}</td><td><div class="actions"><button type="button" class="btn small" (click)="chosen.set(e)">{{ 'View Checks' | tr }}</button></div></td></tr>
            }</tbody>
          </table></div>
        } @else {<app-empty icon="flask" heading="Not tested yet" text="A test runs the model on normal and abnormal samples and measures how well and how fast it answers." />}
      } @else {<app-state [loader]="results" [lines]="3" />}
    </section>
    @if (version(); as v) {
      <app-assistant class="gap" [path]="'models/' + modelId() + '/versions/' + v.id + '/review'" heading="Ready for Release?" [action]="'Review Version ' + v.version" intro="The assistant compares the test results with earlier versions and their deployments, and tells you whether this version should go to the fleet." />
    }
    @if (chosen(); as e) {
      <app-dialog [heading]="'Test of Version ' + e.version" [wide]="true" (closed)="chosen.set(null)">
        <div class="body"><div class="table-wrap"><table>
          <thead><tr><th>{{ 'Check' | tr }}</th><th>{{ 'Needed' | tr }}</th><th>{{ 'Measured' | tr }}</th><th>{{ 'Result' | tr }}</th></tr></thead>
          <tbody>@for (c of e.checks; track c.name) {<tr><td>{{ c.name | as: 'plain' }}</td><td>{{ c.limit | tr }}</td><td>{{ c.measured | tr }}</td><td><app-badge [value]="c.passed ? 'Pass' : 'Fail'" /></td></tr>}</tbody>
        </table></div><p class="support after">{{ 'Data set' | tr }} {{ e.dataset }}, {{ e.sampleCount }} {{ 'generated samples' | tr }}</p></div>
      </app-dialog>
    }
  `,
  styles: `:host { display: grid; gap: 18px; } .after { margin: 14px 0 0; } .limit { display: inline-flex; align-items: center; color: var(--muted); font-size: 13px; font-weight: 500; } .limit input { width: 84px; min-height: 30px; padding: 3px 8px; margin-left: 9px; font-size: 13px; }`,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class Evaluations {
  private readonly api = inject(ApiClient);
  private readonly feedback = inject(Feedback);
  readonly modelId = input.required<string>();
  readonly version = input<ModelVersionDto>();
  readonly manage = input(false);
  readonly busy = signal(false);
  readonly threshold = signal(1);
  readonly chosen = signal<EvaluationDto | null>(null);
  readonly results = new Loader(() => this.api.get<EvaluationDto[]>(`models/${this.modelId()}/evaluations`));

  constructor() {
    effect(() => {
      this.modelId();
      untracked(() => this.results.load());
    });
  }

  run(v: ModelVersionDto): void {
    this.busy.set(true);
    this.api.post<EvaluationDto>(`models/${this.modelId()}/versions/${v.id}/evaluate?threshold=${this.threshold()}`).subscribe({
      next: (e) => {
        this.busy.set(false);
        this.chosen.set(e);
        this.results.load();
      },
      error: (e) => {
        this.busy.set(false);
        this.feedback.failed(e);
      },
    });
  }
}
