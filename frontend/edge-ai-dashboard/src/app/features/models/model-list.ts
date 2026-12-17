import { ChangeDetectionStrategy, Component, inject, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { Router, RouterLink } from '@angular/router';
import { ApiClient, errorMessage } from '../../core/api-client';
import { ModelDto } from '../../core/api.models';
import { AuthService } from '../../core/auth.service';
import { ListLoader } from '../../core/loader';
import { Dialog } from '../../shared/dialogs';
import { LIST_UI } from '../../shared/ui';

export const TASK_TYPES = [
  { value: 'anomaly-detection', label: 'Anomaly detection' },
  { value: 'classification', label: 'Classification' },
  { value: 'regression', label: 'Regression' },
  { value: 'object-detection', label: 'Object detection' },
  { value: 'forecasting', label: 'Forecasting' },
];

@Component({
  selector: 'app-model-list',
  imports: [LIST_UI, Dialog, FormsModule, RouterLink],
  template: `
    <app-page-header heading="Model registry" text="Every model with its versions. Only signed, verified and released versions can be deployed.">
      @if (auth.can('models.manage')) {
        <button type="button" class="btn" (click)="creating.set(true)">New model</button>
        <a class="btn primary" routerLink="/models/upload">Upload version</a>
      }
    </app-page-header>
    <section class="card">
      <app-toolbar [list]="list" placeholder="Search models">
        <app-filter [list]="list" name="status" label="Status" [options]="['Active', 'Archived']" />
        <app-filter [list]="list" name="taskType" label="Task" [options]="tasks" />
      </app-toolbar>
      @if (list.data()) {
        @if (list.total() > 0) {
          <div class="table-wrap">
            <table>
              <thead><tr><th appSort="name" [list]="list">Name</th><th appSort="taskType" [list]="list">Task</th><th class="num">Versions</th><th>Latest</th><th appSort="status" [list]="list">Status</th><th appSort="updatedAt" [list]="list">Changed</th></tr></thead>
              <tbody>
                @for (m of list.items(); track m.id) {
                  <tr>
                    <td><a [routerLink]="['/models', m.id]">{{ m.name }}</a><small>{{ m.description }}</small></td>
                    <td>{{ task(m.taskType) }}</td><td class="num">{{ m.versionCount }}</td><td>{{ m.latestVersion || '–' }}</td><td><app-badge [value]="m.status" /></td><td>{{ m.updatedAt | as: 'ago' }}</td>
                  </tr>
                }
              </tbody>
            </table>
          </div>
          <app-pager [list]="list" />
        } @else if (list.filtered()) {
          <app-empty heading="No model matches" text="Change the search or the filters." />
        } @else {
          <app-empty heading="No models yet" text="Create a model, then upload its first version." />
        }
      } @else {
        <app-state [loader]="list" />
      }
    </section>
    @if (creating()) {
      <app-dialog heading="New model" (closed)="creating.set(false)">
        <form (ngSubmit)="create()">
          @if (error()) {
            <div class="form-error" role="alert">{{ error() }}</div>
          }
          <label class="field"><span>Name</span><input name="name" required maxlength="128" [(ngModel)]="name" /><small>For example vibration-anomaly-ae</small></label>
          <label class="field"><span>Task</span><select name="task" [(ngModel)]="taskType">@for (t of tasks; track t.value) {<option [value]="t.value">{{ t.label }}</option>}</select></label>
          <label class="field"><span>Description</span><textarea name="description" rows="3" maxlength="2000" [(ngModel)]="description"></textarea></label>
          <footer><button type="button" class="btn" (click)="creating.set(false)">Cancel</button><button class="btn primary" [disabled]="!name().trim()">Create model</button></footer>
        </form>
      </app-dialog>
    }
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class ModelList {
  readonly auth = inject(AuthService);
  private readonly api = inject(ApiClient);
  private readonly router = inject(Router);
  readonly tasks = TASK_TYPES;
  readonly list = new ListLoader<ModelDto>('models').load();
  readonly creating = signal(false);
  readonly name = signal('');
  readonly description = signal('');
  readonly taskType = signal('anomaly-detection');
  readonly error = signal('');

  task(value: string): string {
    return TASK_TYPES.find((t) => t.value === value)?.label ?? value;
  }

  create(): void {
    this.api.post<ModelDto>('models', { name: this.name().trim(), description: this.description().trim() || null, taskType: this.taskType() }).subscribe({
      next: (m) => void this.router.navigate(['/models', m.id]),
      error: (e: unknown) => this.error.set(errorMessage(e)),
    });
  }
}
