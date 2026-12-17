import { ChangeDetectionStrategy, Component, inject } from '@angular/core';
import { RouterLink } from '@angular/router';
import { ApiClient } from '../../core/api-client';
import { AnomalyReviewDto, ReviewQualityDto, ReviewStatus } from '../../core/api.models';
import { AuthService } from '../../core/auth.service';
import { ListLoader, Loader } from '../../core/loader';
import { Feedback } from '../../shared/dialogs';
import { LIST_UI } from '../../shared/ui';

const WORDS: Record<ReviewStatus, string> = { Open: 'To review', Confirmed: 'Real fault', FalseAlarm: 'False alarm' };

@Component({
  selector: 'app-reviews',
  imports: [LIST_UI, RouterLink],
  template: `
    <app-page-header heading="Anomaly Review" text="Your AI models report unusual sensor values. Decide whether each one was a real fault, so that the models can learn." />
    <div class="stack">
      <section class="card">
        <app-toolbar [list]="list"><app-filter [list]="list" name="status" label="Status" [options]="options" /></app-toolbar>
        @if (list.data()) {
          @if (list.total() > 0) {
            <div class="table-wrap"><table>
              <thead><tr><th>{{ 'Device' | tr }}</th><th>{{ 'Time' | tr }}</th><th class="num">{{ 'Anomalies' | tr }}</th><th class="num">{{ 'Highest Score' | tr }} <app-hint text="How unusual the values were. The model reports an anomaly above its threshold." /></th><th>{{ 'Model' | tr }}</th><th>{{ 'Status' | tr }}</th><th></th></tr></thead>
              <tbody>@for (r of list.items(); track r.id) {
                <tr><td><a [routerLink]="['/devices', r.deviceId]">{{ r.deviceName }}</a></td><td class="nowrap">{{ r.windowStart | as: 'date' }}</td><td class="num">{{ r.anomalyCount + ' of ' + r.inferenceCount | tr }}</td><td class="num">{{ r.maxScore | as: 'two' }}</td><td>{{ r.modelName }}<small class="mono">{{ r.version }}</small></td>
                  <td><app-badge [value]="tone[r.status]" [text]="words[r.status]" />@if (r.reviewedByName) {<small>{{ r.reviewedByName }}{{ r.note ? ': ' + r.note : '' }}</small>}</td>
                  <td>@if (auth.can('reviews.manage')) {<div class="actions">
                    @if (r.status !== 'Confirmed') {<button type="button" class="btn small" (click)="decide(r, 'Confirmed')"><app-icon name="warning" [size]="14" />{{ 'Real Fault' | tr }}</button>}
                    @if (r.status !== 'FalseAlarm') {<button type="button" class="btn small" (click)="decide(r, 'FalseAlarm')"><app-icon name="check" [size]="14" />{{ 'False Alarm' | tr }}</button>}
                  </div>}</td></tr>
              }</tbody>
            </table></div>
            <app-pager [list]="list" />
          } @else {<app-empty icon="eye" heading="Nothing to review" [text]="list.filters()['status'] === 'Open' ? 'Every reported anomaly has been reviewed.' : list.filtered() ? 'Change the filter to see more.' : 'Anomalies that your devices report appear here.'" />}
        } @else {<app-state [loader]="list" />}
      </section>
      @if (quality.data(); as rows) {
        @if (rows.length) {
          <section class="card">
            <h2>{{ 'How Often the Models Were Right' | tr }}</h2>
            <div class="table-wrap"><table>
              <thead><tr><th>{{ 'Model' | tr }}</th><th class="num">{{ 'To Review' | tr }}</th><th class="num">{{ 'Real Faults' | tr }}</th><th class="num">{{ 'False Alarms' | tr }}</th><th class="num">{{ 'Right' | tr }}</th></tr></thead>
              <tbody>@for (q of rows; track q.modelVersionId) {<tr><td>{{ q.modelName }} <span class="ver">{{ q.version }}</span></td><td class="num">{{ q.open }}</td><td class="num">{{ q.confirmed }}</td><td class="num">{{ q.falseAlarms }}</td><td class="num"><strong>{{ q.precision | as: 'percent' }}</strong></td></tr>}</tbody>
            </table></div>
          </section>
        }
      }
    </div>
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class Reviews {
  readonly auth = inject(AuthService);
  private readonly api = inject(ApiClient);
  private readonly feedback = inject(Feedback);
  readonly words = WORDS;
  readonly tone: Record<ReviewStatus, string> = { Open: 'Open', Confirmed: 'Critical', FalseAlarm: 'Disabled' };
  readonly options = Object.entries(WORDS).map(([value, label]) => ({ value, label }));
  readonly list = new ListLoader<AnomalyReviewDto>('reviews');
  readonly quality = new Loader(() => this.api.get<ReviewQualityDto[]>('reviews/quality')).load();

  constructor() {
    this.list.filter('status', 'Open');
  }

  decide(r: AnomalyReviewDto, decision: ReviewStatus): void {
    this.api.put(`reviews/${r.id}`, { decision, note: r.note ?? null }).subscribe({
      next: () => {
        this.feedback.done(decision === 'Confirmed' ? 'Recorded as a real fault' : 'Recorded as a false alarm');
        this.list.load();
        this.quality.load();
      },
      error: (e) => this.feedback.failed(e),
    });
  }
}
