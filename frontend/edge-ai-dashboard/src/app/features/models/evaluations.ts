import { ChangeDetectionStrategy, Component, effect, inject, input, signal, untracked } from '@angular/core';
import { ApiClient } from '../../core/api-client';
import { EvaluationDto, ModelVersionDto } from '../../core/api.models';
import { AsPipe } from '../../core/format';
import { Loader } from '../../core/loader';
import { Dialog, Feedback } from '../../shared/dialogs';
import { Badge, State } from '../../shared/ui';
import { Assistant } from '../assistant/assistant';

/** Quality and speed of every version, measured by the platform on generated samples. */
@Component({
  selector: 'app-evaluations',
  imports: [Badge, State, Dialog, AsPipe, Assistant],
  template: `
    <section class="card">
      <div class="card-head">
        <h2>Quality of the versions</h2>
        @if (manage() && version(); as v) {<label class="field inline"><span>Anomaly threshold</span><input type="number" min="0.01" step="0.01" [value]="threshold()" (input)="threshold.set(+$any($event.target).value || 1)" title="Score above which a sample counts as anomalous: the device setting. 1.0 for the demo models; a trained model's suggested value is in its release notes." /></label><button type="button" class="btn" [disabled]="busy()" (click)="run(v)">{{ busy() ? 'Testing…' : 'Test version ' + v.version }}</button>}
      </div>
      @if (results.data(); as list) {
        @if (list.length) {
          <div class="table-wrap"><table>
            <thead><tr><th>Version</th><th>Result</th><th class="num">Separation (AUC)</th><th class="num">Precision</th><th class="num">Recall</th><th class="num">False alarms</th><th class="num">Latency, 95th percentile</th><th class="num">Samples</th><th>Tested</th><th></th></tr></thead>
            <tbody>@for (e of list; track e.id) {
              <tr><td>{{ e.version }}</td><td><app-badge [value]="e.passed ? 'Pass' : 'Fail'" /></td><td class="num">{{ e.metrics.auc | as: 'three' }}</td><td class="num">{{ e.metrics.precision | as: 'percent' }}</td><td class="num">{{ e.metrics.recall | as: 'percent' }}</td><td class="num">{{ e.metrics.falseAlarmRate | as: 'percent' }}</td>
                <td class="num">{{ e.metrics.latencyP95Ms | as: 'ms' }}</td><td class="num">{{ e.sampleCount }}</td><td class="nowrap">{{ e.createdAt | as: 'ago' }}</td><td><button type="button" class="btn small" (click)="chosen.set(e)">Checks</button></td></tr>
            }</tbody>
          </table></div>
        } @else {<p class="muted">No version was tested yet. The test runs the model on generated normal and abnormal samples.</p>}
      } @else {<app-state [loader]="results" [lines]="3" />}
    </section>
    @if (version(); as v) {
      <app-assistant [path]="'models/' + modelId() + '/versions/' + v.id + '/review'" heading="Ready for release?" [action]="'Review version ' + v.version" intro="The assistant weighs the test results, the earlier versions, their rollouts and the drift alerts, and says whether this version should go to the fleet." />
    }
    @if (chosen(); as e) {
      <app-dialog [heading]="'Test of version ' + e.version" [wide]="true" (closed)="chosen.set(null)">
        <div class="body"><div class="table-wrap"><table>
          <thead><tr><th>Check</th><th>Needed</th><th>Measured</th><th>Result</th></tr></thead>
          <tbody>@for (c of e.checks; track c.name) {<tr><td>{{ c.name }}</td><td>{{ c.limit }}</td><td>{{ c.measured }}</td><td><app-badge [value]="c.passed ? 'Pass' : 'Fail'" /></td></tr>}</tbody>
        </table></div><p></p><p class="muted">Data set {{ e.dataset }}, {{ e.sampleCount }} generated samples.</p></div>
      </app-dialog>
    }
  `,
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
