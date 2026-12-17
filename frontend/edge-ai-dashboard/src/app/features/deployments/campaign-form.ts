import { ChangeDetectionStrategy, Component, computed, effect, inject, input, linkedSignal, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { Router, RouterLink } from '@angular/router';
import { catchError, forkJoin, map, of, switchMap } from 'rxjs';
import { ApiClient, Page, errorMessage } from '../../core/api-client';
import { CampaignDto, DeviceGroupDto, ModelDto, ModelVersionDto, ValidationReportDto } from '../../core/api.models';
import { Loader } from '../../core/loader';
import { Feedback } from '../../shared/dialogs';
import { Badge, Empty, PageHeader, State } from '../../shared/ui';
import { Decisions } from './decisions';

@Component({
  selector: 'app-campaign-form',
  imports: [PageHeader, State, Empty, Badge, FormsModule, RouterLink],
  template: `
    <app-page-header heading="New campaign" text="The version goes to the canary devices first. If they stay healthy, all others follow; if not, it is rolled back." />
    @if (versions.data(); as list) {
      @if (list.length) {
        <div class="split">
          <form class="card" (ngSubmit)="check()">
            @if (error()) {<div class="form-error" role="alert">{{ error() }}</div>}
            <fieldset [disabled]="!!draft()">
              <div class="form-grid">
                <label class="field"><span>Name</span><input name="name" required maxlength="128" [(ngModel)]="name" /></label>
                <label class="field"><span>Released version</span><select name="version" [(ngModel)]="versionId">@for (v of list; track v.id) {<option [value]="v.id">{{ v.modelName }} {{ v.version }}</option>}</select></label>
              </div>
              <div class="field"><span>Device groups</span>
                @for (g of groups.data() ?? []; track g.id) {
                  <label class="check"><input type="checkbox" [checked]="groupIds().includes(g.id)" (change)="toggle(g.id)" /> {{ g.name }} <span class="muted">{{ g.deviceCount }} device(s)</span></label>
                } @empty {<span class="muted">No groups. Create one under Device groups.</span>}
              </div>
              <div class="form-grid">
                <label class="field"><span>Canary share (%)</span><input type="number" name="canary" min="1" max="100" [(ngModel)]="canaryPercent" /><small>At least one device</small></label>
                <label class="field"><span>Watch the canary for (s)</span><input type="number" name="window" min="10" max="86400" [(ngModel)]="healthWindowSeconds" /></label>
                <label class="field"><span>Highest error rate (%)</span><input type="number" name="errors" min="0" max="100" step="0.1" [(ngModel)]="maxErrorPercent" /></label>
                <label class="field"><span>Highest latency, 95th percentile (ms)</span><input type="number" name="latency" min="1" [(ngModel)]="maxP95LatencyMs" /></label>
                <label class="field"><span>Fewest requests to judge</span><input type="number" name="samples" min="0" [(ngModel)]="minInferenceSamples" /></label>
                <label class="field"><span>Start at (optional)</span><input type="datetime-local" name="schedule" [(ngModel)]="scheduledAt" /></label>
              </div>
              <label class="check"><input type="checkbox" name="auto" [(ngModel)]="autoRollback" /> Roll back automatically when the canary fails</label>
            </fieldset>
            <p></p>
            @if (!draft()) {
              <button class="btn primary" [disabled]="busy() || !ready()">{{ busy() ? 'Checking…' : 'Check devices' }}</button>
            }
          </form>
          <section class="card" aria-live="polite">
            <h2>Check before start</h2>
            @if (report(); as r) {
              <dl class="facts">
                <dt>Devices</dt><dd>{{ r.deviceCount }}</dd><dt>Canary</dt><dd>{{ r.canaryCount }} device(s)</dd>
                <dt>Not compatible</dt><dd>{{ r.incompatibleCount }}</dd><dt>In maintenance</dt><dd>{{ r.maintenanceCount }}</dd><dt>Offline now</dt><dd>{{ r.offlineCount }}</dd>
              </dl>
              <p></p>
              @for (d of rejected(); track d.deviceId) {<div class="check"><app-badge value="Failed" /> {{ d.deviceName }}: {{ d.reason }}</div>}
              <p class="hint">{{ !r.isValid ? 'The campaign cannot start. Change the groups or the version.' : draft()!.approvalRequired ? 'The devices are ready. A second person must approve before the start.' : 'The campaign can start.' }}</p>
              <div class="actions">
                @if (r.isValid && draft()!.approvalRequired) {<button type="button" class="btn primary" [disabled]="busy()" (click)="decisions.ask(draft()!.id, open)">Ask for approval</button>}
                @else if (r.isValid && !scheduledAt()) {<button type="button" class="btn primary" [disabled]="busy()" (click)="start()">Start rollout</button>}
                <a class="btn" [routerLink]="['/deployments', draft()!.id]">{{ scheduledAt() ? 'Open scheduled campaign' : 'Keep as draft' }}</a>
              </div>
            } @else {<p class="muted">Shows which devices take part and whether each one can run the version. Nothing is sent yet.</p>}
          </section>
        </div>
      } @else {<div class="card"><app-empty heading="No released version" text="Sign, verify and release a model version first."><a class="btn primary" routerLink="/models">Open the model registry</a></app-empty></div>}
    } @else {<div class="card"><app-state [loader]="versions" /></div>}
  `,
  styles: `fieldset { border: 0; padding: 0; margin: 0; min-width: 0; }`,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class CampaignForm {
  readonly decisions = inject(Decisions);
  private readonly api = inject(ApiClient);
  private readonly router = inject(Router);
  private readonly feedback = inject(Feedback);
  readonly version = input<string>();
  readonly versions = new Loader(() =>
    this.api.get<Page<ModelDto>>('models', { status: 'Active', pageSize: 200, sort: 'name:asc' }).pipe(
      switchMap((page) => (page.items.length ? forkJoin(page.items.map((m) => this.api.get<ModelVersionDto[]>(`models/${m.id}/versions`))) : of([]))),
      map((lists) => lists.flat().filter((v) => v.status === 'Released')),
    ),
  ).load();
  readonly groups = new Loader(() => this.api.get<DeviceGroupDto[]>('device-groups')).load();
  readonly versionId = linkedSignal(() => this.version() ?? this.versions.data()?.[0]?.id ?? '');
  readonly name = signal('');
  readonly groupIds = signal<string[]>([]);
  readonly canaryPercent = signal(10);
  readonly healthWindowSeconds = signal(60);
  readonly maxErrorPercent = signal(5);
  readonly maxP95LatencyMs = signal(500);
  readonly minInferenceSamples = signal(20);
  readonly autoRollback = signal(true);
  readonly scheduledAt = signal('');
  readonly draft = signal<CampaignDto | null>(null);
  readonly report = signal<ValidationReportDto | null>(null);
  readonly busy = signal(false);
  readonly open = () => void this.router.navigate(['/deployments', this.draft()!.id]);
  readonly error = signal('');
  readonly ready = computed(() => this.name().trim() !== '' && this.versionId() !== '' && this.groupIds().length > 0);
  readonly rejected = computed(() => (this.report()?.devices ?? []).filter((d) => !d.isCompatible).slice(0, 20));

  constructor() {
    effect(() => {
      const v = this.versions.data()?.find((x) => x.id === this.versionId());
      if (v && !this.name()) {
        this.name.set(`${v.modelName} ${v.version}`);
      }
    });
  }

  toggle(id: string): void {
    this.groupIds.update((g) => (g.includes(id) ? g.filter((x) => x !== id) : [...g, id]));
  }

  /** Saves the campaign as a draft and asks the platform to check every device. */
  check(): void {
    this.busy.set(true);
    this.error.set('');
    const body = {
      name: this.name().trim(), modelVersionId: this.versionId(), deviceGroupIds: this.groupIds(), canaryPercent: this.canaryPercent(), healthWindowSeconds: this.healthWindowSeconds(), maxErrorRate: this.maxErrorPercent() / 100,
      maxP95LatencyMs: this.maxP95LatencyMs(), minInferenceSamples: this.minInferenceSamples(), autoRollback: this.autoRollback(), scheduledAt: this.scheduledAt() ? new Date(this.scheduledAt()).toISOString() : null,
    };
    this.api.post<CampaignDto>('deployments', body).pipe(
      switchMap((c) => this.api.post<ValidationReportDto>(`deployments/${c.id}/validate`).pipe(
        map((report) => ({ c, report })),
        catchError((e) => { this.error.set(errorMessage(e)); return of({ c, report: null }); }),
      )),
    ).subscribe({
      next: ({ c, report }) => {
        this.draft.set(c);
        this.report.set(report);
        this.busy.set(false);
      },
      error: (e: unknown) => {
        this.error.set(errorMessage(e));
        this.busy.set(false);
      },
    });
  }

  async start(): Promise<void> {
    const r = this.report()!;
    if ((await this.feedback.confirm({ title: 'Start rollout', text: `${r.canaryCount} canary device(s) receive the version now, then the other ${r.deviceCount - r.canaryCount} if the canary stays healthy.`, confirm: 'Start rollout' })) === null) {
      return;
    }
    this.api.post(`deployments/${this.draft()!.id}/start`).subscribe({ next: this.open, error: (e) => this.feedback.failed(e) });
  }
}
