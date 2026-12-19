import { ChangeDetectionStrategy, Component, inject, signal } from '@angular/core';
import { Router, RouterLink } from '@angular/router';
import { ApiClient } from '../../core/api-client';
import { CampaignDto } from '../../core/api.models';
import { AuthService } from '../../core/auth.service';
import { ListLoader, Loader } from '../../core/loader';
import { Feedback } from '../../shared/dialogs';
import { Kpi, LIST_UI } from '../../shared/ui';
import { RUN_STATUS, SharedGroupDto, SharedTrainingResultDto, TrainingOverviewDto, TrainingRunDto, TrainingRunStatus, modelOf } from './training.models';

const SCOPES = [{ value: 'Device', label: 'Own model of a device' }, { value: 'Shared', label: 'Shared model' }];
const STATUSES = (Object.keys(RUN_STATUS) as TrainingRunStatus[]).map((value) => ({ value, label: RUN_STATUS[value].text }));

/**
 * Automatic training of every device: the readings each device sends, the model each one trains of its own readings (rolled out to it
 * by itself), the shared models of devices of one kind (distributed by a person), and every training run with its test result.
 */
@Component({
  selector: 'app-training',
  imports: [LIST_UI, Kpi, RouterLink],
  template: `
    <app-page-header heading="Automatic Training" text="Every device trains a model of its own readings, and devices of one kind with the same readings get a shared model. Each model is tested, signed and rolled out with automatic rollback, without creating models by hand.">
      @if (auth.can('system.manage')) {<a class="btn" routerLink="/settings"><app-icon name="settings" [size]="16" />{{ 'Training Settings' | tr }}</a>}
    </app-page-header>
    <div class="stack">
      @if (overview.data(); as o) {
        <div class="kpis">
          <app-kpi label="Devices sending readings" icon="cpu" [value]="devices(o)" note="For training" />
          <app-kpi label="Devices with their own model" icon="box" [value]="o.devicesWithOwnModel" [tone]="o.devicesWithOwnModel ? 'good' : 'neutral'" note="Trained on their readings" />
          <app-kpi label="Trainings" icon="activity" [value]="o.runsLast24Hours" note="Last 24 hours" />
          <app-kpi label="Waiting for distribution" icon="clock" [value]="o.awaitingApproval" [tone]="o.awaitingApproval ? 'attention' : 'neutral'" note="Shared models" />
        </div>

        <section class="card">
          <h2>{{ 'How It Works' | tr }}</h2>
          <dl class="facts">
            <dt>{{ 'Automatic training' | tr }}</dt><dd><app-badge [value]="o.settings.enabled ? 'Active' : 'Paused'" [text]="o.settings.enabled ? 'On' : 'Off'" /></dd>
            <dt>{{ 'On each device' | tr }}</dt><dd>{{ 'The agent keeps a reading every 10 seconds, sends them here, and trains a model of its own readings after 3 hours of readings, then again after each day of new ones. It tests the new model and the model in use on its newest readings and sends the new one only when it is better.' | tr }}</dd>
            <dt>{{ 'Own model of a device' | tr }}</dt><dd>{{ (o.settings.autoDeployDeviceModels ? 'Signed, tested again here on the readings of the device, and rolled out to that device by itself. If it fails there, the device goes back to its previous model.' : 'Signed and tested here, then waits for a person to distribute it (automatic rollout is off).') | tr }}</dd>
            <dt>{{ 'Shared model' | tr }}</dt><dd>{{ sharedText(o) | tr }}</dd>
            <dt>{{ 'Test' | tr }}</dt><dd>{{ testText(o) | tr }}</dd>
          </dl>
        </section>

        <section class="card">
          <h2>{{ 'Readings of Each Device' | tr }}</h2>
          @if (o.datasets.length) {
            <div class="table-wrap"><table>
              <thead><tr><th>{{ 'Device' | tr }}</th><th>{{ 'Class' | tr }}</th><th class="num">{{ 'Readings' | tr }} <app-hint text="Readings kept here, and on the device itself." /></th><th>{{ 'Inputs' | tr }}</th><th>{{ 'Last Reading' | tr }}</th><th>{{ 'Model in Use' | tr }}</th></tr></thead>
              <tbody>@for (d of o.datasets; track d.id) {
                <tr>
                  <td><a [routerLink]="['/devices', d.deviceId]">{{ d.deviceName }}</a><small class="mono">{{ d.deviceCode }}</small></td>
                  <td>{{ d.deviceClass }}@if (d.deviceCategory) {<small>{{ d.deviceCategory }}</small>}</td>
                  <td class="num">{{ d.sampleCount | as: 'count' }}@if (d.deviceSampleCount !== null) {<small>{{ 'on the device' | tr }}: {{ d.deviceSampleCount | as: 'count' }}</small>}</td>
                  <td><span [title]="d.features.join(', ')">{{ d.features.length }} {{ 'inputs' | tr }}</span><small class="mono">{{ d.schemaKey }}</small></td>
                  <td class="nowrap">{{ d.lastReadingAt | as: 'ago' }}</td>
                  <td>@if (d.currentModel) {<span class="ver">{{ d.currentModel }}</span>} @else {<span class="muted">{{ 'None' | tr }}</span>}
                    @if (d.ownModel) {<small><app-badge value="Successful" text="Own model" /></small>}</td>
                </tr>
              }</tbody>
            </table></div>
          } @else {<app-empty icon="cpu" heading="No readings yet" text="Devices with agent 0.3.0 or newer send a reading every 10 seconds. Their datasets appear here." />}
        </section>

        @if (o.sharedGroups.length) {
          <section class="card">
            <h2>{{ 'Devices That Can Share a Model' | tr }}</h2>
            <div class="table-wrap"><table>
              <thead><tr><th>{{ 'Class' | tr }}</th><th>{{ 'Inputs' | tr }}</th><th>{{ 'Devices' | tr }}</th><th class="num">{{ 'Readings' | tr }}</th><th>{{ 'Latest Training' | tr }}</th><th></th></tr></thead>
              <tbody>@for (g of o.sharedGroups; track g.groupKey) {
                <tr>
                  <td>{{ g.deviceClass }}@if (g.deviceCategory) {<small>{{ g.deviceCategory }}</small>}</td>
                  <td><span [title]="g.features.join(', ')">{{ g.features.length }} {{ 'inputs' | tr }}</span><small class="mono">{{ g.schemaKey }}</small></td>
                  <td><div class="chips">@for (c of g.deviceCodes; track c) {<span class="chip" [class.muted]="!g.readyDeviceCodes.includes(c)">{{ c }}</span>}</div>
                    <small>{{ g.readyDeviceCodes.length + ' of ' + g.deviceCodes.length + ' have enough readings' | tr }}</small></td>
                  <td class="num">{{ g.sampleCount | as: 'count' }}</td>
                  <td>@if (g.latestRun; as r) {<app-badge [value]="status[r.status].state" [text]="status[r.status].text" /><small>{{ r.startedAt | as: 'ago' }}</small>} @else {<span class="muted">{{ g.state | tr }}</span>}</td>
                  <td>@if (auth.can('models.manage')) {<button type="button" class="btn small" [disabled]="!g.ready || busy() === g.groupKey" (click)="train(g)"><app-icon [name]="busy() === g.groupKey ? 'loader' : 'activity'" [size]="14" [spin]="busy() === g.groupKey" />{{ 'Train Now' | tr }}</button>}</td>
                </tr>
              }</tbody>
            </table></div>
          </section>
        }
      } @else {<app-state [loader]="overview" />}

      <section class="card">
        <h2>{{ 'Training Runs' | tr }}</h2>
        <app-toolbar [list]="list"><app-filter [list]="list" name="scope" label="Model" [options]="scopes" /><app-filter [list]="list" name="status" label="Status" [options]="statuses" /></app-toolbar>
        @if (list.data()) {
          @if (list.total() > 0) {
            <div class="table-wrap"><table>
              <thead><tr><th>{{ 'Time' | tr }}</th><th>{{ 'Trained' | tr }}</th><th>{{ 'Model' | tr }}</th><th class="num">{{ 'False Alarms' | tr }} <app-hint text="Share of the newest normal readings the model flagged in its test; the model in use, when it was tested on the same readings." /></th><th>{{ 'Status' | tr }}</th><th></th></tr></thead>
              <tbody>@for (r of list.items(); track r.id) {
                <tr>
                  <td class="nowrap">{{ r.startedAt | as: 'date' }}</td>
                  <td>@if (r.scope === 'Device') {
                      @if (r.deviceId) {<a [routerLink]="['/devices', r.deviceId]">{{ r.deviceCode }}</a>} @else {<span>{{ r.deviceCode }}</span>}
                      <small>{{ 'On the device, own readings' | tr }}</small>
                    } @else {
                      {{ r.deviceClass }}<small>{{ 'Here, shared by ' + r.deviceCodes.length + ' devices' | tr }}</small>
                    }
                    <small>{{ r.samples + ' readings, ' + r.features.length + ' inputs' | tr }}@if (r.leftOut.length) {; {{ 'left out' | tr }}: {{ r.leftOut.join(', ') }}}</small></td>
                  <td>@if (r.modelId) {<a [routerLink]="['/models', r.modelId]">{{ r.modelName }}</a> <span class="ver">{{ r.modelVersion }}</span>} @else {<span class="muted">{{ modelOf(r) || '–' }}</span>}</td>
                  <td class="num">@if (r.falseAlarmRate !== null) {<strong>{{ r.falseAlarmRate | as: 'percent' }}</strong>}
                    @if (r.currentFalseAlarmRate !== null) {<small>{{ 'in use' | tr }} {{ r.currentModelVersion }}: {{ r.currentFalseAlarmRate | as: 'percent' }}</small>}
                    @for (d of r.deviceResults; track d.deviceCode) {<small [class.muted]="!d.fits">{{ d.deviceCode }}: {{ d.falseAlarmRate | as: 'percent' }}</small>}</td>
                  <td><app-badge [value]="status[r.status].state" [text]="status[r.status].text" /><small>{{ r.reason }}</small></td>
                  <td><div class="actions">
                    @if (r.status === 'AwaitingApproval' && auth.can('deployments.manage')) {<button type="button" class="btn small primary" (click)="distribute(r)"><app-icon name="rocket" [size]="14" />{{ 'Distribute' | tr }}</button>}
                    @if (r.campaignId && auth.can('deployments.read')) {<a class="btn small" [routerLink]="['/deployments', r.campaignId]"><app-icon name="radio" [size]="14" />{{ 'Rollout' | tr }}</a>}
                  </div></td>
                </tr>
              }</tbody>
            </table></div>
            <app-pager [list]="list" />
          } @else {<app-empty icon="activity" heading="No training yet" [text]="list.filtered() ? 'Change the filter to see more.' : 'A device trains its first model once it has 3 hours of readings.'" />}
        } @else {<app-state [loader]="list" />}
      </section>
    </div>
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class Training {
  readonly auth = inject(AuthService);
  private readonly api = inject(ApiClient);
  private readonly feedback = inject(Feedback);
  private readonly router = inject(Router);
  readonly status = RUN_STATUS;
  readonly scopes = SCOPES;
  readonly statuses = STATUSES;
  readonly modelOf = modelOf;
  readonly busy = signal('');
  readonly overview = new Loader(() => this.api.get<TrainingOverviewDto>('training/overview')).load();
  readonly list = new ListLoader<TrainingRunDto>('training/runs');

  constructor() {
    this.list.load();
  }

  sharedText(o: TrainingOverviewDto): string {
    return `Trained here for devices of one class with the same readings, once at least ${o.settings.sharedMinDevices} of them have ${o.settings.minSamples} readings each. Readings that describe the machine rather than its behaviour are left out. A person distributes it, and the rollout is approved like any other.`;
  }

  testText(o: TrainingOverviewDto): string {
    return `A model may flag at most ${+(o.settings.maxFalseAlarmRate * 100).toFixed(2)}% of the newest normal readings.`;
  }

  devices(o: TrainingOverviewDto): number {
    return new Set(o.datasets.map((d) => d.deviceId)).size;
  }

  train(g: SharedGroupDto): void {
    this.busy.set(g.groupKey);
    this.api.post<SharedTrainingResultDto>(`training/shared/${encodeURIComponent(g.groupKey)}/train`).subscribe({
      next: (result) => {
        this.busy.set('');
        const run = result.runs[0];
        this.feedback.done(run ? `${RUN_STATUS[run.status].text}: ${run.reason}` : 'Nothing to train');
        this.overview.load();
        this.list.load();
      },
      error: (e) => {
        this.busy.set('');
        this.feedback.failed(e);
      },
    });
  }

  async distribute(r: TrainingRunDto): Promise<void> {
    const devices = r.scope === 'Shared' ? r.deviceResults.filter((d) => d.fits).map((d) => d.deviceCode) : [r.deviceCode ?? ''];
    const answer = await this.feedback.confirm({
      title: 'Distribute the model',
      text: `${modelOf(r)}`,
      confirm: 'Prepare Rollout',
      points: [`Goes to: ${devices.join(', ')}`, 'A rollout is prepared; start it on its page (after approval, where required).', 'Health checks and automatic rollback apply as in every rollout.'],
    });
    if (answer === null) return;
    this.api.post<CampaignDto>(`training/runs/${r.id}/distribute`).subscribe({
      next: (campaign) => {
        this.feedback.done('Rollout prepared');
        void this.router.navigate(['/deployments', campaign.id]);
      },
      error: (e) => this.feedback.failed(e),
    });
  }
}
