import { ChangeDetectionStrategy, Component, computed, effect, inject, signal, untracked } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { Router, RouterLink } from '@angular/router';
import { forkJoin, map, of } from 'rxjs';
import { ApiClient, Page, errorMessage } from '../../core/api-client';
import { DeviceSummaryDto, ModelDto, ModelVersionDto } from '../../core/api.models';
import { AuthService } from '../../core/auth.service';
import { shortClass } from '../../core/device-classes.service';
import { ListLoader, Loader } from '../../core/loader';
import { Dialog } from '../../shared/dialogs';
import { LIST_UI } from '../../shared/ui';

export const TASK_TYPES = [
  { value: 'anomaly-detection', label: 'Anomaly detection', icon: 'activity' },
  { value: 'classification', label: 'Classification', icon: 'tag' },
  { value: 'regression', label: 'Regression', icon: 'trending-up' },
  { value: 'object-detection', label: 'Object detection', icon: 'eye' },
  { value: 'forecasting', label: 'Forecasting', icon: 'bar-chart' },
];
export const taskOf = (value: string) => TASK_TYPES.find((t) => t.value === value) ?? { value, label: value, icon: 'box' };

const FLEET_LIMIT = 200;

@Component({
  selector: 'app-model-list',
  imports: [LIST_UI, Dialog, FormsModule, RouterLink],
  template: `
    <app-page-header heading="Model Registry" text="All your AI models and their versions. Only signed and verified versions can reach a device.">
      @if (auth.can('models.manage')) {
        <button type="button" class="btn" (click)="creating.set(true)"><app-icon name="plus" [size]="16" />{{ 'New Model' | tr }}</button>
        <a class="btn primary" routerLink="/models/upload"><app-icon name="upload" [size]="16" />{{ 'Upload Model' | tr }}</a>
      }
    </app-page-header>
    <section class="card">
      <app-toolbar [list]="list" placeholder="Search models">
        <app-filter [list]="list" name="taskType" label="Model Type" [options]="tasks" />
        <app-filter [list]="list" name="status" label="Status" [options]="['Active', 'Archived']" />
      </app-toolbar>
      @if (list.data()) {
        @if (list.total() > 0) {
          <div class="table-wrap">
            <table>
              <thead><tr><th appSort="name" [list]="list">{{ 'Model Name' | tr }}</th><th>{{ 'Latest Version' | tr }}</th><th appSort="taskType" [list]="list">{{ 'Model Type' | tr }}</th><th>{{ 'Compatible Devices' | tr }}</th><th>{{ 'Signature' | tr }} <app-hint text="A digital signature proves that the model comes from you and was not changed. Devices refuse models without it." /></th><th>{{ 'Deployment' | tr }}</th><th appSort="updatedAt" [list]="list">{{ 'Updated' | tr }}</th></tr></thead>
              <tbody>
                @for (m of list.items(); track m.id) {
                  <tr class="go" (click)="open($event, m)">
                    <td><div class="model"><span class="tile"><app-icon [name]="task(m.taskType).icon" /></span><div><a [routerLink]="['/models', m.id]">{{ m.name }}</a><small>{{ m.description }}</small></div></div></td>
                    <td>@if (m.latestVersion) {<span class="ver">{{ m.latestVersion }}</span><small>{{ m.versionCount }} {{ (m.versionCount === 1 ? 'version' : 'versions') | tr }}</small>} @else {<span class="muted">{{ 'No version yet' | tr }}</span>}</td>
                    <td>{{ task(m.taskType).label | tr }}</td>
                    @if (latest(m); as v) {
                      <td><div class="chips">@for (c of v.targetDeviceClasses; track c.id) {<span class="chip"><app-icon name="cpu" [size]="13" />{{ short(c.name) }}</span>}</div></td>
                      <td><app-badge [value]="v.latestSignature?.verificationStatus ?? 'Pending'" [text]="signature(v)" /></td>
                      <td>@if (running(m); as n) {<app-badge value="Healthy" [text]="'On ' + n + (n === 1 ? ' device' : ' devices')" />} @else {<app-badge [value]="v.status" />}@if (m.status === 'Archived') {<small>{{ 'Archived' | tr }}</small>}</td>
                    } @else {<td class="muted">–</td><td class="muted">–</td><td><app-badge [value]="m.status" /></td>}
                    <td class="nowrap">{{ m.updatedAt | as: 'ago' }}</td>
                  </tr>
                }
              </tbody>
            </table>
          </div>
          <app-pager [list]="list" />
        } @else if (list.filtered()) {
          <app-empty icon="search" heading="No model matches" text="Change the search or clear the filters." />
        } @else {
          <app-empty icon="box" heading="No models yet" text="Upload your first AI model to get started.">
            @if (auth.can('models.manage')) {<a class="btn primary" routerLink="/models/upload">{{ 'Upload Model' | tr }}</a>}
          </app-empty>
        }
      } @else {
        <app-state [loader]="list" />
      }
    </section>
    @if (creating()) {
      <app-dialog heading="New Model" (closed)="creating.set(false)">
        <form (ngSubmit)="create()">
          <p class="muted">{{ 'A model keeps all its versions together. You upload the first version next.' | tr }}</p>
          @if (error()) {
            <div class="form-error" role="alert">{{ error() }}</div>
          }
          <label class="field"><span>{{ 'Model name' | tr }}</span><input name="name" required maxlength="128" placeholder="pump-vibration-monitor" [(ngModel)]="name" /></label>
          <label class="field"><span>{{ 'Model type' | tr }}</span><select name="task" [(ngModel)]="taskType">@for (t of tasks; track t.value) {<option [value]="t.value">{{ t.label | tr }}</option>}</select></label>
          <label class="field"><span>{{ 'Description' | tr }}</span><textarea name="description" rows="3" maxlength="2000" [(ngModel)]="description"></textarea></label>
          <footer><button type="button" class="btn" (click)="creating.set(false)">{{ 'Cancel' | tr }}</button><button class="btn primary" [disabled]="!name().trim()">{{ 'Create Model' | tr }}</button></footer>
        </form>
      </app-dialog>
    }
  `,
  styles: `
    .model { display: flex; gap: 13px; align-items: center; min-width: 230px; }
    .model a { color: var(--text); font-weight: 600; }
    .model a:hover { color: var(--accent); }
    .model small { display: -webkit-box; -webkit-line-clamp: 2; -webkit-box-orient: vertical; overflow: hidden; max-width: 46ch; }
    .tile { display: grid; place-items: center; width: 38px; height: 38px; border-radius: 10px; background: var(--indigo-soft); color: var(--indigo); flex: none; }
    .chips { max-width: 250px; }
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class ModelList {
  readonly auth = inject(AuthService);
  private readonly api = inject(ApiClient);
  private readonly router = inject(Router);
  readonly tasks = TASK_TYPES;
  readonly task = taskOf;
  readonly short = shortClass;
  readonly list = new ListLoader<ModelDto>('models').load();
  /** The newest version of each listed model; the list itself carries only its number. */
  private readonly versions = new Loader(() => {
    const items = this.list.items();
    return items.length ? forkJoin(items.map((m) => this.api.get<ModelVersionDto[]>(`models/${m.id}/versions`))).pipe(map((lists) => new Map(lists.map((v, i) => [items[i].id, v])))) : of(new Map<string, ModelVersionDto[]>());
  });
  private readonly fleet = new Loader(() => this.api.get<Page<DeviceSummaryDto>>('devices', { pageSize: FLEET_LIMIT }));
  private readonly installed = computed(() => {
    const counts = new Map<string, number>();
    for (const d of this.fleet.data()?.items ?? []) if (d.currentModelVersionId) counts.set(d.currentModelVersionId, (counts.get(d.currentModelVersionId) ?? 0) + 1);
    return counts;
  });
  readonly creating = signal(false);
  readonly name = signal('');
  readonly description = signal('');
  readonly taskType = signal('anomaly-detection');
  readonly error = signal('');

  constructor() {
    if (this.auth.can('devices.read')) this.fleet.load();
    effect(() => {
      this.list.items();
      untracked(() => this.versions.load());
    });
  }

  latest = (m: ModelDto): ModelVersionDto | undefined => this.versions.data()?.get(m.id)?.find((v) => v.version === m.latestVersion) ?? this.versions.data()?.get(m.id)?.[0];
  running = (m: ModelDto): number => (this.versions.data()?.get(m.id) ?? []).reduce((sum, v) => sum + (this.installed().get(v.id) ?? 0), 0);

  signature(v: ModelVersionDto): string {
    const status = v.latestSignature?.verificationStatus;
    return !status ? 'Not signed' : status === 'Verified' ? 'Signed and verified' : status === 'Failed' ? 'Signature invalid' : 'Signed, not verified';
  }

  open(event: MouseEvent, m: ModelDto): void {
    if (!(event.target as HTMLElement).closest('a, [role=note]')) void this.router.navigate(['/models', m.id]);
  }

  create(): void {
    this.api.post<ModelDto>('models', { name: this.name().trim(), description: this.description().trim() || null, taskType: this.taskType() }).subscribe({
      next: (m) => void this.router.navigate(['/models/upload'], { queryParams: { model: m.id } }),
      error: (e: unknown) => this.error.set(errorMessage(e)),
    });
  }
}
