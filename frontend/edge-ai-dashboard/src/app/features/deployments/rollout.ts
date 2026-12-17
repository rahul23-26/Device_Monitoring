import { ChangeDetectionStrategy, Component, DestroyRef, computed, effect, inject, input, signal, untracked } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { RouterLink } from '@angular/router';
import { Subscription, interval } from 'rxjs';
import { ApiClient, Page } from '../../core/api-client';
import { CampaignDto, HistoryEntryDto, RollbackDetailDto, TargetDto, TargetStatus } from '../../core/api.models';
import { AuthService } from '../../core/auth.service';
import { DeviceClasses } from '../../core/device-classes.service';
import { Features } from '../../core/features.service';
import { duration, label, plain } from '../../core/format';
import { LiveService } from '../../core/live.service';
import { ListLoader, Loader } from '../../core/loader';
import { Feedback } from '../../shared/dialogs';
import { Documents } from '../../shared/documents';
import { Crumbs } from '../../layout/crumbs.service';
import { LIST_UI, Option, Tabs } from '../../shared/ui';
import { Cells, Pipeline, SplitBar } from '../../shared/widgets';
import { Assistant } from '../assistant/assistant';
import { Decisions } from './decisions';
import { canaryChecks } from './canary-checks';
import { cellsOf, eventText, eventTone, groupNames, healthyTargets, isEditable, isRunning, outcome, recoveryOf, stagesOf, took } from './stages';

const STATUSES: TargetStatus[] = ['Healthy', 'Installed', 'Installing', 'Verifying', 'Downloading', 'Notified', 'Pending', 'Skipped', 'RolledBack', 'Failed'];
const CELL_LIMIT = 200;

interface Banner {
  tone: 'good' | 'warning' | 'critical' | 'info';
  icon: string;
  title: string;
  text: string;
}

@Component({
  selector: 'app-rollout',
  imports: [LIST_UI, Tabs, RouterLink, Documents, Assistant, Pipeline, Cells, SplitBar],
  template: `
    @if (campaign.data(); as c) {
      <app-page-header [heading]="c.name" [text]="c.modelName + ' ' + c.version + ' → ' + groups(c)">
        <app-badge beside [value]="c.status" />
        @if (auth.can('deployments.manage')) {
          @if (editable(c)) {
            <button type="button" class="btn" (click)="cancel(c)">{{ 'Cancel Deployment' | tr }}</button>
            @if (!c.approvalRequired || c.approval?.status === 'Approved') {<button type="button" class="btn primary" (click)="start(c)"><app-icon name="play" [size]="15" />{{ 'Start Deployment' | tr }}</button>}
            @else if (c.approval?.status !== 'Pending') {<button type="button" class="btn primary" (click)="decisions.ask(c.id, reload)">{{ 'Ask for Approval' | tr }}</button>}
          }
          @if (c.status === 'Canary') {<button type="button" class="btn" (click)="promote(c)">{{ 'Skip Health Check' | tr }}</button>}
          @if (c.status === 'Canary' || c.status === 'InProgress') {<button type="button" class="btn" (click)="act('pause', 'Deployment paused')"><app-icon name="pause" [size]="15" />{{ 'Pause' | tr }}</button>}
          @if (c.status === 'Paused') {<button type="button" class="btn primary" (click)="act('resume', 'Deployment resumed')"><app-icon name="play" [size]="15" />{{ 'Resume' | tr }}</button>}
        }
        @if (auth.can('deployments.rollback') && canRollBack(c)) {<button type="button" class="btn danger-quiet" (click)="rollback(c)"><app-icon name="undo" [size]="15" />{{ 'Roll Back' | tr }}</button>}
      </app-page-header>
      <div class="stack">
        @if (editable(c) && c.approvalRequired) {
          <section class="card approval">
            <span class="avatar-like"><app-icon name="check-square" [size]="20" /></span>
            <div><strong>{{ 'Approval by a second person' | tr }}</strong>
              @if (c.approval; as a) {
                <p>{{ 'Requested by' | tr }} {{ a.requestedByName }} {{ a.requestedAt | as: 'ago' }}.@if (a.decidedByName) { {{ 'Decided by' | tr }} {{ a.decidedByName }} {{ a.decidedAt | as: 'ago' }}.}@if (a.decisionComment) { “{{ a.decisionComment }}”}</p>
              } @else {<p>{{ 'Nobody was asked yet. Devices receive nothing before the approval.' | tr }}</p>}
            </div>
            <div class="actions">
              @if (c.approval; as a) {
                <app-badge [value]="a.status" />
                @if (a.status === 'Pending') {
                  @if (a.requestedBy === auth.user()?.id) {<button type="button" class="btn" (click)="decisions.withdraw(a, reload)">{{ 'Withdraw Request' | tr }}</button>}
                  @else if (auth.can('deployments.approve')) {<button type="button" class="btn" (click)="decisions.reject(a, reload)">{{ 'Reject' | tr }}</button><button type="button" class="btn primary" (click)="decisions.approve(a, reload)">{{ 'Approve' | tr }}</button>}
                }
              } @else {<app-badge value="NotRequested" />}
            </div>
          </section>
        }
        @if (banner(); as b) {
          <section class="banner" [class]="b.tone" [attr.role]="b.tone === 'critical' ? 'alert' : 'status'">
            <span class="banner-icon"><app-icon [name]="b.icon" [size]="20" /></span>
            <div><h2>{{ b.title | tr }}</h2><p>{{ b.text | tr }}</p></div>
          </section>
        }

        <section class="card">
          <div class="card-head"><h2>{{ 'Deployment Progress' | tr }}</h2>@if (c.startedAt) {<span class="support">{{ 'Started' | tr }} {{ c.startedAt | as: 'ago' }}@if (c.completedAt) {, {{ 'finished after' | tr }} {{ span(c.startedAt, c.completedAt) }}}</span>}</div>
          <app-pipeline [stages]="stages()" />
          @if (c.targetsTotal) {
            <div class="fleet">
              <div><h3>{{ 'Devices' | tr }}</h3><app-split-bar [segments]="parts()" /></div>
              @if (cells().length) {<app-cells [cells]="cells()" [more]="c.targetsTotal - cells().length" />}
            </div>
          }
        </section>

        @if (rollbackDetail.data(); as r) {
          <section class="card">
            <div class="card-head"><h2>{{ 'Recovery' | tr }}</h2><app-badge [value]="r.record.status" [text]="recoveryWords[r.record.status]" /></div>
            <app-pipeline [stages]="recovery()" />
            <dl class="recovery">
              <div class="wide"><dt>{{ 'What went wrong' | tr }}</dt><dd>{{ r.record.triggerReason | as: 'plain' }}</dd></div>
              <div><dt>{{ 'Affected devices' | tr }}</dt><dd>{{ r.record.devicesTotal }}</dd></div>
              <div><dt>{{ 'Faulty version' | tr }}</dt><dd><span class="ver">{{ r.record.fromVersion }}</span></dd></div>
              <div><dt>{{ 'Restored version' | tr }}</dt><dd>@if (r.record.toVersion) {<span class="ver">{{ r.record.toVersion }}</span>} @else {{{ 'Previous version of each device' | tr }}}</dd></div>
              <div><dt>{{ 'Recovery time' | tr }}</dt><dd>{{ r.record.durationMs == null ? ('Running' | tr) : seconds(r.record.durationMs / 1000) }} <small class="muted">{{ 'limit' | tr }} {{ seconds(r.record.slaSeconds) }}</small></dd></div>
            </dl>
          </section>
        }

        <div class="split">
          <section class="card">
            <div class="card-head"><h2>{{ 'Health Check Results' | tr }}</h2>@if (c.latestHealth; as h) {<app-badge [value]="h.verdict" />}</div>
            @if (c.latestHealth; as h) {
              <p class="muted">{{ h.reason | as: 'plain' }}</p>
              <div class="table-wrap"><table>
                <thead><tr><th>{{ 'Check' | tr }}</th><th class="num">{{ 'Measured' | tr }}</th><th class="num">{{ 'Limit' | tr }}</th><th>{{ 'Result' | tr }}</th></tr></thead>
                <tbody>@for (row of checks(); track row.name) {<tr><td>{{ row.name | tr }}</td><td class="num">{{ row.measured | tr }}</td><td class="num">{{ row.limit | tr }}</td><td><app-badge [value]="row.state" [text]="row.state === 'Skipped' ? 'Stopped early' : ''" /></td></tr>}</tbody>
              </table></div>
            } @else {<app-empty icon="heart-pulse" heading="No health check yet" text="The first check follows as soon as the canary devices have installed the version." />}
          </section>
          <section class="card">
            <h2>{{ 'Safety Plan' | tr }}</h2>
            <dl class="facts">
              <dt>{{ 'First devices' | tr }}</dt><dd>{{ c.canaryPercent }}%</dd>
              <dt>{{ 'Watched for' | tr }}</dt><dd>{{ seconds(c.healthWindowSeconds) }}</dd>
              <dt>{{ 'Error limit' | tr }}</dt><dd>{{ +(c.maxErrorRate * 100).toFixed(2) }}%</dd>
              <dt>{{ 'Latency limit' | tr }}</dt><dd>{{ c.maxP95LatencyMs }} ms</dd>
              <dt>{{ 'If it fails' | tr }}</dt><dd>{{ (c.autoRollback ? 'Automatic rollback' : 'Stop and wait for a person') | tr }}</dd>
              <dt>{{ 'Device groups' | tr }}</dt><dd>{{ groups(c) }}</dd>
              @if (c.scheduledAt) {<dt>{{ 'Scheduled for' | tr }}</dt><dd>{{ c.scheduledAt | as: 'date' }}</dd>}
            </dl>
          </section>
        </div>

        <app-assistant [path]="'campaigns/' + c.id + '/explain'" heading="AI Explanation" action="Explain This Deployment" intro="Get a plain-language summary of what happened, why, and what to do next." />

        <section class="card">
          <app-tabs [options]="tabs()" look="line" [(selected)]="tab" (changed)="open($event)" />
          @switch (tab()) {
            @case ('devices') {
              <app-toolbar [list]="targets" placeholder="Search devices"><app-filter [list]="targets" name="status" label="Status" [options]="statuses" /><app-filter [list]="targets" name="wave" label="Stage" [options]="[{ value: 'Canary', label: 'Canary devices' }, { value: 'Full', label: 'Remaining devices' }]" /></app-toolbar>
              @if (targets.data()) {
                @if (targets.total() > 0) {
                  <div class="table-wrap"><table>
                    <thead><tr><th>{{ 'Device' | tr }}</th><th>{{ 'Device Type' | tr }}</th><th>{{ 'Stage' | tr }}</th><th>{{ 'Status' | tr }}</th><th class="num">{{ 'Health Check' | tr }} <app-hint text="Time of one test inference on the device after the installation." /></th><th>{{ 'Last Change' | tr }}</th><th></th></tr></thead>
                    <tbody>
                      @for (t of targets.items(); track t.id) {
                        <tr><td><a [routerLink]="['/devices', t.deviceId]">{{ t.deviceName }}</a>@if (t.lastError) {<small>{{ t.lastError | as: 'plain' }}</small>}</td><td>{{ classes.name(t.deviceClassCode) }}</td><td>{{ (t.wave === 'Canary' ? 'Canary' : 'Full rollout') | tr }}</td><td><app-badge [value]="t.status" /></td>
                          <td class="num">{{ t.healthCheckLatencyMs | as: 'ms' }}</td><td class="nowrap">{{ t.updatedAt | as: 'ago' }}@if (t.attemptCount > 1) {<small>{{ t.attemptCount }} {{ 'attempts' | tr }}</small>}</td>
                          <td>@if (t.status === 'Failed' && running(c) && auth.can('deployments.manage')) {<button type="button" class="btn small" (click)="retry(t)">{{ 'Try Again' | tr }}</button>}</td></tr>
                      }
                    </tbody>
                  </table></div>
                  <app-pager [list]="targets" />
                } @else {<app-empty icon="cpu" [heading]="targets.filtered() ? 'No device matches' : 'No devices yet'" [text]="targets.filtered() ? 'Change the search or clear the filters.' : 'Devices are assigned when the deployment starts.'" />}
              } @else {<app-state [loader]="targets" />}
            }
            @case ('activity') {
              @if (history.data()) {
                <label class="check"><input type="checkbox" [checked]="everyStep()" (change)="everyStep.set($any($event.target).checked)" /> {{ 'Include every device step' | tr }}</label>
                <ol class="timeline">
                  @for (e of timeline(); track e.id) {<li [class]="e.tone"><span class="what">{{ e.text | tr }}</span><time>{{ e.at | as: 'date' }}</time>@if (e.more) {<span class="more">{{ e.more | tr }}</span>}</li>}
                  @empty {<li>{{ 'No activity yet.' | tr }}</li>}
                </ol>
              } @else {<app-state [loader]="history" [lines]="4" />}
            }
          }
        </section>
        @if (features.on('documents')) {<app-documents entityType="DeploymentCampaign" [entityId]="c.id" [manage]="auth.can('deployments.manage')" />}
      </div>
    } @else {<div class="card"><app-state [loader]="campaign" [lines]="8" /></div>}
  `,
  styles: `
    .approval { display: flex; align-items: center; gap: 16px; flex-wrap: wrap; }
    .approval > div:nth-child(2) { flex: 1; min-width: 240px; }
    .approval p { margin: 2px 0 0; color: var(--muted); }
    .avatar-like { display: grid; place-items: center; width: 40px; height: 40px; border-radius: 12px; background: var(--indigo-soft); color: var(--indigo); flex: none; }
    .fleet { display: grid; grid-template-columns: minmax(240px, 2fr) 3fr; gap: 20px 36px; align-items: start; margin-top: 22px; padding-top: 20px; border-top: 1px solid var(--line); }
    .fleet:not(:has(app-cells)) { grid-template-columns: 1fr; }
    .recovery { display: grid; grid-template-columns: 2.2fr repeat(4, 1fr); gap: 18px 28px; margin: 22px 0 0; padding-top: 20px; border-top: 1px solid var(--line); }
    .recovery dt { color: var(--muted); font-size: 12.5px; margin-bottom: 3px; }
    .recovery dd { margin: 0; font-weight: 500; }
    .recovery small { font-weight: 400; }
    .timeline { margin-top: 14px; max-height: 460px; overflow: auto; }
    @media (max-width: 1000px) { .fleet { grid-template-columns: 1fr; } .recovery { grid-template-columns: repeat(auto-fit, minmax(150px, 1fr)); } .recovery .wide { grid-column: 1 / -1; } }
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class Rollout {
  readonly auth = inject(AuthService);
  readonly features = inject(Features);
  readonly decisions = inject(Decisions);
  readonly classes = inject(DeviceClasses).load();
  private readonly api = inject(ApiClient);
  private readonly live = inject(LiveService);
  private readonly feedback = inject(Feedback);
  private readonly destroyRef = inject(DestroyRef);
  private readonly crumbs = inject(Crumbs);
  readonly id = input.required<string>();
  readonly statuses = STATUSES;
  readonly seconds = duration;
  readonly span = took;
  readonly groups = groupNames;
  readonly editable = isEditable;
  readonly running = isRunning;
  readonly recoveryWords: Record<string, string> = { InProgress: 'Restoring', Completed: 'Recovered', PartiallyCompleted: 'Partly recovered', Failed: 'Not recovered' };
  readonly tab = signal('devices');
  readonly tabs = computed<Option[]>(() => [{ value: 'devices', label: 'Devices', count: this.campaign.data()?.targetsTotal }, { value: 'activity', label: 'Activity' }]);
  readonly everyStep = signal(false);
  readonly campaign = new Loader(() => this.api.get<CampaignDto>(`deployments/${this.id()}`));
  readonly history = new Loader(() => this.api.get<HistoryEntryDto[]>(`deployments/${this.id()}/history`));
  readonly rollbackDetail = new Loader(() => this.api.get<RollbackDetailDto>(`rollbacks/${this.campaign.data()!.latestRollbackId}`));
  readonly fleet = new Loader(() => this.api.get<Page<TargetDto>>(`deployments/${this.id()}/targets`, { pageSize: CELL_LIMIT }));
  readonly targets: ListLoader<TargetDto> = new ListLoader<TargetDto>(() => `deployments/${this.id()}/targets`);
  readonly cells = computed(() => cellsOf(this.fleet.data()?.items ?? []));
  readonly stages = computed(() => (this.campaign.data() ? stagesOf(this.campaign.data()!) : []));
  readonly parts = computed(() => (this.campaign.data() ? outcome(this.campaign.data()!) : []));
  readonly recovery = computed(() => (this.rollbackDetail.data() ? recoveryOf(this.rollbackDetail.data()!.record) : []));

  /** What the reader must know first: finished, recovered, stopped or on hold. */
  readonly banner = computed<Banner | null>(() => {
    const c = this.campaign.data();
    if (!c) return null;
    const version = `${c.modelName} ${c.version}`;
    const record = this.rollbackDetail.data()?.record;
    switch (c.status) {
      case 'Successful':
        return { tone: 'good', icon: 'check-circle', title: 'Deployment Complete', text: `${healthyTargets(c)} of ${c.targetsTotal} devices are running ${version} and report healthy. It took ${took(c.startedAt, c.completedAt)}.` };
      case 'RolledBack':
        return record && record.devicesFailed > 0
          ? { tone: 'warning', icon: 'undo', title: 'Rolled Back, Some Devices Need Attention', text: `${record.devicesRolledBack} of ${record.devicesTotal} devices run their previous version again. Check the others below.` }
          : { tone: 'good', icon: 'shield', title: 'Fleet Recovered', text: `${version} did not work as expected. The previous version is back on ${record ? (record.devicesRolledBack === 1 ? 'the affected device' : `all ${record.devicesRolledBack} affected devices`) : 'the affected devices'}${record?.durationMs != null ? ` after ${duration(record.durationMs / 1000)}` : ''}.${record && record.devicesTotal < c.targetsTotal ? ' The other devices were never touched.' : ''}` };
      case 'RollingBack':
        return { tone: 'warning', icon: 'undo', title: 'Restoring the Previous Version', text: `${plain(c.failureReason) || 'The deployment was stopped.'} Devices return to the version that worked before.` };
      case 'Failed':
        return { tone: 'critical', icon: 'alert-circle', title: 'Deployment Failed', text: `${plain(c.failureReason) || 'The canary devices did not pass the health check.'} Roll back to restore the previous version.` };
      case 'Paused':
        return { tone: 'warning', icon: 'pause', title: 'Deployment Paused', text: 'No further device is updated until you resume.' };
      default:
        return null;
    }
  });

  /** Each figure of the last health check beside its limit. */
  readonly checks = computed(() => {
    const c = this.campaign.data();
    return c?.latestHealth ? canaryChecks(c, c.latestHealth) : [];
  });

  /** Newest first. Single device steps are left out unless asked for. */
  readonly timeline = computed(() => {
    const names = new Map((this.fleet.data()?.items ?? []).map((t) => [t.id, t.deviceName]));
    return (this.history.data() ?? [])
      .filter((e) => this.everyStep() || e.eventType.startsWith('campaign.'))
      .map((e) => {
        const device = e.targetId ? (names.get(e.targetId) ?? 'Device') : '';
        const reason = (e.details as { reason?: string } | null)?.reason;
        return { id: e.id, at: e.occurredAt, tone: eventTone(e.eventType), text: device && e.toStatus ? `${device}: ${label(e.toStatus).toLowerCase()}` : device ? `${eventText(e.eventType)}: ${device}` : eventText(e.eventType), more: typeof reason === 'string' ? plain(reason) : '' };
      })
      .reverse();
  });
  private readonly changed = signal(0);
  private stream?: Subscription;
  readonly reload = () => this.refresh();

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

  canRollBack = (c: CampaignDto): boolean => ['Canary', 'InProgress', 'Paused', 'Successful', 'Failed'].includes(c.status) && (c.status !== 'Failed' || !c.latestRollbackId);

  open(tab: string): void {
    if (tab === 'devices') this.targets.load();
    if (tab === 'activity') this.history.load();
  }

  async start(c: CampaignDto): Promise<void> {
    if ((await this.feedback.confirm({ title: 'Start Deployment', text: `${c.modelName} ${c.version} goes out in safe steps.`, confirm: 'Start Deployment', points: [`${c.canaryPercent}% of the devices in ${groupNames(c)} receive it first`, `Their health is watched for ${duration(c.healthWindowSeconds)}`, c.autoRollback ? 'If something is wrong, the previous version is restored' : 'If something is wrong, the deployment stops'] })) !== null) {
      this.act('start', 'Deployment started');
    }
  }

  async cancel(c: CampaignDto): Promise<void> {
    if ((await this.feedback.confirm({ title: 'Cancel Deployment', text: `${c.name} cannot be started afterwards. No device has received anything yet.`, confirm: 'Cancel Deployment', danger: true })) !== null) this.act('cancel', 'Deployment cancelled');
  }

  async promote(c: CampaignDto): Promise<void> {
    if ((await this.feedback.confirm({ title: 'Skip the Health Check?', text: `All ${c.targetsTotal} devices receive the version now, without waiting for the result of the first devices.`, confirm: 'Send to All Devices', danger: true })) !== null) this.act('promote', 'Sent to all devices');
  }

  async rollback(c: CampaignDto): Promise<void> {
    const reason = await this.feedback.confirm({ title: `Roll Back ${c.version}`, text: 'Every device that received this version returns to its previous one. This usually takes less than a minute.', confirm: 'Roll Back', danger: true, reason: 'Why are you rolling back?' });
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
    this.fleet.load();
    this.open(this.tab());
  }
}
