import { ChangeDetectionStrategy, Component, DestroyRef, computed, effect, inject, input, signal, untracked } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { RouterLink } from '@angular/router';
import { Subscription, interval } from 'rxjs';
import { ApiClient } from '../../core/api-client';
import { CampaignDto, HistoryEntryDto, RollbackDetailDto, TargetDto, TargetStatus, WaveSummaryDto } from '../../core/api.models';
import { AuthService } from '../../core/auth.service';
import { Features } from '../../core/features.service';
import { AsPipe, duration } from '../../core/format';
import { LiveService } from '../../core/live.service';
import { ListLoader, Loader } from '../../core/loader';
import { Feedback } from '../../shared/dialogs';
import { Documents } from '../../shared/documents';
import { Crumbs } from '../../layout/crumbs.service';
import { LIST_UI, Meter } from '../../shared/ui';
import { Decisions } from './decisions';
import { Assistant } from '../assistant/assistant';

const RUNNING = ['Canary', 'InProgress', 'RollingBack', 'Paused'];
const STATUSES: TargetStatus[] = ['Healthy', 'Installed', 'Installing', 'Verifying', 'Downloading', 'Notified', 'Pending', 'Skipped', 'RolledBack', 'Failed'];
const ROLLBACK_LIMIT_SECONDS = 120;

@Component({
  selector: 'app-rollout',
  imports: [LIST_UI, Meter, RouterLink, Documents, Assistant],
  template: `
    @if (campaign.data(); as c) {
      <app-page-header [heading]="c.name" [text]="c.modelName + ' ' + c.version + ' to ' + groupNames(c)">
        <app-badge [value]="c.status" />
        @if (auth.can('deployments.manage')) {
          @if (editable(c)) {
            @if (!c.approvalRequired || c.approval?.status === 'Approved') {<button type="button" class="btn primary" (click)="start(c)">Start</button>}
            @else if (c.approval?.status !== 'Pending') {<button type="button" class="btn primary" (click)="decisions.ask(c.id, reload)">Ask for approval</button>}
            <button type="button" class="btn" (click)="cancel(c)">Cancel campaign</button>}
          @if (c.status === 'Canary') {<button type="button" class="btn" (click)="promote(c)">Promote now</button>}
          @if (c.status === 'Canary' || c.status === 'InProgress') {<button type="button" class="btn" (click)="act('pause', 'Campaign paused')">Pause</button>}
          @if (c.status === 'Paused') {<button type="button" class="btn primary" (click)="act('resume', 'Campaign resumed')">Resume</button>}
        }
        @if (auth.can('deployments.rollback') && canRollBack(c)) {<button type="button" class="btn danger" (click)="rollback(c)">Roll back</button>}
      </app-page-header>
      <div class="stack">
        @if (editable(c) && c.approvalRequired) {
          <section class="card approval">
            <div><strong>Approval by a second person</strong>
              @if (c.approval; as a) {
                <p>Asked by {{ a.requestedByName }} {{ a.requestedAt | as: 'ago' }}.@if (a.decidedByName) { Decided by {{ a.decidedByName }} {{ a.decidedAt | as: 'ago' }}.}@if (a.decisionComment) { {{ a.decisionComment }}}</p>
              } @else {<p>Nobody was asked yet. Devices receive nothing before the approval.</p>}
            </div>
            <div class="actions">
              @if (c.approval; as a) {
                <app-badge [value]="a.status" />
                @if (a.status === 'Pending') {
                  @if (a.requestedBy === auth.user()?.id) {<button type="button" class="btn" (click)="decisions.withdraw(a, reload)">Withdraw request</button>}
                  @else if (auth.can('deployments.approve')) {<button type="button" class="btn primary" (click)="decisions.approve(a, reload)">Approve</button><button type="button" class="btn" (click)="decisions.reject(a, reload)">Reject</button>}
                }
              } @else {<app-badge value="NotRequested" />}
            </div>
          </section>
        }
        @if (c.failureReason) {<div class="form-error" role="alert"><strong>Canary failed.</strong> {{ c.failureReason }}</div>}
        <ol class="stages">
          @for (s of stages(); track s.name) {<li [class]="s.state"><strong>{{ s.name }}</strong><span>{{ s.text }}</span></li>}
        </ol>
        <app-assistant [path]="'campaigns/' + c.id + '/explain'" heading="What happened here" action="Explain this campaign" intro="The assistant reads the canary checks, failed devices, rollback and timeline of this campaign and explains them in plain words." />
        <div class="grid">
          @for (w of c.waves; track w.wave) {
            <section class="card">
              <div class="card-head"><h2>{{ w.wave === 'Canary' ? 'Canary devices' : 'Remaining devices' }}</h2><span class="muted">{{ w.total }} device(s)</span></div>
              <app-meter label="Updated and healthy" [value]="w.total ? (healthy(w) / w.total) * 100 : 0" [text]="healthy(w) + ' of ' + w.total" [warnAt]="101" [criticalAt]="101" />
              <div class="actions">@for (s of counts(w); track s[0]) {<span><app-badge [value]="s[0]" /> {{ s[1] }}</span>}</div>
            </section>
          } @empty {<section class="card"><h2>Not started</h2><p class="muted">Devices are assigned when the campaign starts.</p></section>}
          <section class="card">
            <div class="card-head"><h2>Canary health</h2>@if (c.latestHealth; as h) {<app-badge [value]="h.verdict" />}</div>
            @if (c.latestHealth; as h) {
              <p>{{ h.reason }}</p>
              <dl class="facts">
                <dt>Error rate</dt><dd>{{ h.errorRate | as: 'percent' }}, limit {{ c.maxErrorRate | as: 'percent' }}</dd>
                <dt>Latency (95th percentile)</dt><dd>{{ h.p95LatencyMs | as: 'ms' }}, limit {{ c.maxP95LatencyMs }} ms</dd>
                <dt>Requests</dt><dd>{{ h.inferenceCount | as: 'count' }}, needs {{ c.minInferenceSamples }}</dd>
                <dt>Time watched</dt><dd>{{ h.elapsedSeconds | as: 'duration' }} of {{ c.healthWindowSeconds | as: 'duration' }}</dd>
                <dt>Checked</dt><dd>{{ h.evaluatedAt | as: 'ago' }}</dd>
              </dl>
            } @else {<p class="muted">The first check follows after the canary devices have installed the version.</p>}
          </section>
          @if (rollbackDetail.data(); as r) {
            <section class="card">
              <div class="card-head"><h2>Rollback</h2><app-badge [value]="r.record.status" /></div>
              <dl class="facts">
                <dt>Trigger</dt><dd>{{ r.record.triggerType === 'Auto' ? 'Automatic' : 'Manual' }}: {{ r.record.triggerReason }}</dd>
                <dt>Version</dt><dd>{{ r.record.fromVersion }} back to {{ r.record.toVersion || 'the previous version of each device' }}</dd>
                <dt>Devices</dt><dd>{{ r.record.devicesRolledBack }} of {{ r.record.devicesTotal }} restored, {{ r.record.devicesFailed }} failed</dd>
                <dt>Duration</dt><dd><strong>{{ r.record.durationMs == null ? 'Running' : span(r.record.durationMs / 1000) }}</strong>, limit {{ r.record.slaSeconds || limit }} s</dd>
              </dl>
            </section>
          }
        </div>
        <section class="card">
          <h2>Devices</h2>
          <app-toolbar [list]="targets" placeholder="Search devices"><app-filter [list]="targets" name="status" label="Status" [options]="statuses" /><app-filter [list]="targets" name="wave" label="Wave" [options]="['Canary', 'Full']" /></app-toolbar>
          @if (targets.data()) {
            @if (targets.total() > 0) {
              <div class="table-wrap"><table>
                <thead><tr><th>Device</th><th>Class</th><th>Wave</th><th>Status</th><th class="num">Health check</th><th class="num">Attempts</th><th>Changed</th><th></th></tr></thead>
                <tbody>
                  @for (t of targets.items(); track t.id) {
                    <tr><td><a [routerLink]="['/devices', t.deviceId]">{{ t.deviceName }}</a><small>{{ t.lastError }}</small></td><td>{{ t.deviceClassCode }}</td><td>{{ t.wave }}</td><td><app-badge [value]="t.status" /></td>
                      <td class="num">{{ t.healthCheckLatencyMs == null ? '–' : t.healthCheckLatencyMs + ' ms' }}</td><td class="num">{{ t.attemptCount }}</td><td class="nowrap">{{ t.updatedAt | as: 'ago' }}</td>
                      <td>@if (t.status === 'Failed' && running(c) && auth.can('deployments.manage')) {<button type="button" class="btn small" (click)="retry(t)">Retry</button>}</td></tr>
                  }
                </tbody>
              </table></div>
              <app-pager [list]="targets" />
            } @else {<app-empty heading="No devices" [text]="targets.filtered() ? 'Change the filters.' : 'Devices appear when the campaign starts.'" />}
          } @else {<app-state [loader]="targets" />}
        </section>
        <section class="card">
          <h2>Timeline, newest first</h2>
          @if (timeline(); as events) {
            <ol class="timeline">
              @for (e of events; track e.id) {<li><time>{{ e.occurredAt | as: 'date' }}</time><span>{{ e.eventType | as: 'words' }}</span><span class="muted">{{ e.actorType }}@if (e.toStatus) {, {{ e.toStatus | as: 'words' }}}</span></li>}
            </ol>
          } @else {<app-state [loader]="history" [lines]="4" />}
        </section>
        @if (features.on('documents')) {<app-documents entityType="DeploymentCampaign" [entityId]="c.id" [manage]="auth.can('deployments.manage')" />}
      </div>
    } @else {<div class="card"><app-state [loader]="campaign" [lines]="8" /></div>}
  `,
  styles: `
    .approval { display: flex; justify-content: space-between; align-items: center; gap: 16px; flex-wrap: wrap; }
    .approval p { margin: 2px 0 0; color: var(--muted); }
    .stages { list-style: none; display: grid; grid-template-columns: repeat(auto-fit, minmax(150px, 1fr)); gap: 8px; margin: 0; padding: 0; }
    .stages li { display: grid; background: var(--surface); border: 1px solid var(--line); border-top: 4px solid var(--line); border-radius: 6px; padding: 10px 12px; }
    .stages span { color: var(--muted); font-size: 13px; }
    .stages .done { border-top-color: var(--fill-good); }
    .stages .active { border-top-color: var(--series-1); background: var(--accent-soft); }
    .stages .failed { border-top-color: var(--fill-critical); }
    .timeline { list-style: none; margin: 0; padding: 0; max-height: 320px; overflow: auto; }
    .timeline li { display: grid; grid-template-columns: 180px 1fr 1fr; gap: 12px; padding: 5px 0; border-bottom: 1px solid var(--line); }
    @media (max-width: 700px) { .timeline li { grid-template-columns: 1fr; gap: 0; } }
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class Rollout {
  readonly auth = inject(AuthService);
  readonly features = inject(Features);
  readonly decisions = inject(Decisions);
  private readonly api = inject(ApiClient);
  private readonly live = inject(LiveService);
  private readonly feedback = inject(Feedback);
  private readonly destroyRef = inject(DestroyRef);
  private readonly crumbs = inject(Crumbs);
  readonly id = input.required<string>();
  readonly statuses = STATUSES;
  readonly limit = ROLLBACK_LIMIT_SECONDS;
  readonly span = duration;
  readonly campaign = new Loader(() => this.api.get<CampaignDto>(`deployments/${this.id()}`));
  readonly history = new Loader(() => this.api.get<HistoryEntryDto[]>(`deployments/${this.id()}/history`));
  readonly rollbackDetail = new Loader(() => this.api.get<RollbackDetailDto>(`rollbacks/${this.campaign.data()!.latestRollbackId}`));
  readonly targets: ListLoader<TargetDto> = new ListLoader<TargetDto>(() => `deployments/${this.id()}/targets`);
  /** Newest first: the outcome is visible without scrolling. */
  readonly timeline = computed(() => this.history.data()?.slice().reverse());
  private readonly changed = signal(0);
  private stream?: Subscription;

  readonly stages = computed(() => {
    const c = this.campaign.data();
    if (!c) return [];
    const back = c.status === 'RollingBack' || c.status === 'RolledBack';
    const canaryDone = !!c.canaryPassedAt;
    const failed = back || c.status === 'Failed';
    return [
      { name: 'Started', text: c.startedAt ? new Date(c.startedAt).toLocaleString('en-GB') : 'Not started', state: c.startedAt ? 'done' : 'active' },
      { name: `Canary ${c.canaryPercent}%`, text: canaryDone ? 'Passed' : failed ? 'Failed' : c.status === 'Canary' ? 'Watching health' : 'Waiting', state: canaryDone ? 'done' : failed ? 'failed' : c.status === 'Canary' ? 'active' : '' },
      { name: 'All devices', text: c.status === 'Successful' ? 'Updated' : c.status === 'InProgress' ? 'Updating' : failed ? 'Stopped' : 'Waiting', state: c.status === 'Successful' ? 'done' : c.status === 'InProgress' ? 'active' : '' },
      back
        ? { name: 'Rollback', text: c.status === 'RolledBack' ? 'Previous version restored' : 'Restoring previous version', state: c.status === 'RolledBack' ? 'done' : 'active' }
        : { name: 'Finished', text: c.completedAt && c.startedAt ? `After ${duration((Date.parse(c.completedAt) - Date.parse(c.startedAt)) / 1000)}` : 'Open', state: c.status === 'Successful' ? 'done' : '' },
    ];
  });

  constructor() {
    effect(() => this.crumbs.set(this.campaign.data()?.name));
    effect(() => {
      const id = this.id();
      untracked(() => {
        this.refresh();
        this.stream?.unsubscribe();
        this.stream = this.live.events(`deployments/${id}/stream`, ['snapshot', 'campaign', 'target', 'health', 'rollback']).pipe(takeUntilDestroyed(this.destroyRef)).subscribe((e) => {
          if (e.type !== 'snapshot') this.changed.update((n) => n + 1);
        });
      });
    });
    // A rollout to many devices sends many events; the page reloads at most once a second.
    let seen = 0;
    interval(1000).pipe(takeUntilDestroyed()).subscribe(() => {
      if (this.changed() !== seen) {
        seen = this.changed();
        this.refresh();
      }
    });
    effect(() => {
      if (this.campaign.data()?.latestRollbackId) untracked(() => this.rollbackDetail.load());
    });
  }

  healthy = (w: WaveSummaryDto): number => w.byStatus['Healthy'] ?? 0;
  groupNames = (c: CampaignDto): string => c.groups.map((g) => g.name).join(', ');
  readonly reload = () => this.refresh();
  editable = (c: CampaignDto): boolean => c.status === 'Draft' || c.status === 'Scheduled';
  running = (c: CampaignDto): boolean => RUNNING.includes(c.status);
  canRollBack = (c: CampaignDto): boolean => ['Canary', 'InProgress', 'Paused', 'Successful'].includes(c.status);
  counts = (w: WaveSummaryDto): [string, number][] => STATUSES.filter((s) => w.byStatus[s]).map((s) => [s, w.byStatus[s]]);

  async start(c: CampaignDto): Promise<void> {
    if ((await this.feedback.confirm({ title: 'Start rollout', text: `${c.modelName} ${c.version} goes to ${c.canaryPercent}% of the devices in ${this.groupNames(c)} first.`, confirm: 'Start rollout' })) !== null) this.act('start', 'Rollout started');
  }

  async cancel(c: CampaignDto): Promise<void> {
    if ((await this.feedback.confirm({ title: `Cancel ${c.name}`, text: 'The campaign cannot be started afterwards.', confirm: 'Cancel campaign', danger: true })) !== null) this.act('cancel', 'Campaign cancelled');
  }

  async promote(c: CampaignDto): Promise<void> {
    if ((await this.feedback.confirm({ title: 'Promote now', text: `The health check of the canary is skipped and all ${c.targetsTotal} devices receive the version.`, confirm: 'Send to all devices', danger: true })) !== null) this.act('promote', 'Sent to all devices');
  }

  async rollback(c: CampaignDto): Promise<void> {
    const reason = await this.feedback.confirm({ title: `Roll back ${c.version}`, text: 'Every device that received this version returns to its previous one.', confirm: 'Roll back', danger: true, reason: 'Reason' });
    if (reason !== null) this.act('rollback', 'Rollback started', { reason });
  }

  retry(t: TargetDto): void {
    this.act(`targets/${t.id}/retry`, `Sent again to ${t.deviceName}`);
  }

  act(action: string, message: string, body: unknown = {}): void {
    this.api.post(`deployments/${this.id()}/${action}`, body).subscribe({
      next: () => {
        this.feedback.done(message);
        this.refresh();
      },
      error: (e) => this.feedback.failed(e),
    });
  }

  private refresh(): void {
    this.campaign.load();
    this.targets.load();
    this.history.load();
  }
}
