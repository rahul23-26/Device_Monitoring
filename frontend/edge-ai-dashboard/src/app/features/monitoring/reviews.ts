import { ChangeDetectionStrategy, Component, inject } from '@angular/core';
import { RouterLink } from '@angular/router';
import { ApiClient } from '../../core/api-client';
import { AnomalyReviewDto, ReviewQualityDto, ReviewStatus } from '../../core/api.models';
import { AuthService } from '../../core/auth.service';
import { ListLoader, Loader } from '../../core/loader';
import { Feedback } from '../../shared/dialogs';
import { LIST_UI } from '../../shared/ui';

@Component({
  selector: 'app-reviews',
  imports: [LIST_UI, RouterLink],
  template: `
    <app-page-header heading="Anomaly review" text="People judge what the models report. The verdicts show how far a model can be trusted and can be exported as labelled data." />
    <div class="stack">
      @if (quality.data(); as rows) {
        @if (rows.length) {
          <section class="card">
            <h2>Agreement with the models</h2>
            <div class="table-wrap"><table>
              <thead><tr><th>Model version</th><th class="num">Open</th><th class="num">Confirmed</th><th class="num">False alarms</th><th class="num">Share confirmed</th></tr></thead>
              <tbody>@for (q of rows; track q.modelVersionId) {<tr><td>{{ q.modelName }} {{ q.version }}</td><td class="num">{{ q.open }}</td><td class="num">{{ q.confirmed }}</td><td class="num">{{ q.falseAlarms }}</td><td class="num">{{ q.precision | as: 'percent' }}</td></tr>}</tbody>
            </table></div>
          </section>
        }
      }
      <section class="card">
        <app-toolbar [list]="list"><app-filter [list]="list" name="status" label="Status" [options]="['Open', 'Confirmed', 'FalseAlarm']" /></app-toolbar>
        @if (list.data()) {
          @if (list.total() > 0) {
            <div class="table-wrap"><table>
              <thead><tr><th>Device</th><th>Model</th><th>Period</th><th class="num">Anomalies</th><th class="num">Highest score</th><th>Status</th><th></th></tr></thead>
              <tbody>@for (r of list.items(); track r.id) {
                <tr><td><a [routerLink]="['/devices', r.deviceId]">{{ r.deviceName }}</a></td><td>{{ r.modelName }} {{ r.version }}</td><td class="nowrap">{{ r.windowStart | as: 'date' }}</td><td class="num">{{ r.anomalyCount }} of {{ r.inferenceCount }}</td><td class="num">{{ r.maxScore | as: 'three' }}</td>
                  <td><app-badge [value]="r.status" /><small>{{ r.reviewedByName }}{{ r.note ? ': ' + r.note : '' }}</small></td>
                  <td>@if (auth.can('reviews.manage')) {<div class="actions">
                    @if (r.status !== 'Confirmed') {<button type="button" class="btn small" (click)="decide(r, 'Confirmed')">Real fault</button>}
                    @if (r.status !== 'FalseAlarm') {<button type="button" class="btn small" (click)="decide(r, 'FalseAlarm')">False alarm</button>}
                  </div>}</td></tr>
              }</tbody>
            </table></div>
            <app-pager [list]="list" />
          } @else {<app-empty heading="Nothing to review" [text]="list.filters()['status'] === 'Open' ? 'Every reported anomaly was judged.' : list.filtered() ? 'Change the filter.' : 'Anomalies reported by devices appear here.'" />}
        } @else {<app-state [loader]="list" />}
      </section>
    </div>
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class Reviews {
  readonly auth = inject(AuthService);
  private readonly api = inject(ApiClient);
  private readonly feedback = inject(Feedback);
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
