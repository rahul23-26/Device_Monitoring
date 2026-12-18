import { ChangeDetectionStrategy, Component, computed, inject, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { RouterLink } from '@angular/router';
import { ApiClient, errorMessage } from '../../core/api-client';
import { AuthService } from '../../core/auth.service';
import { Loader } from '../../core/loader';
import { ProjectDto } from '../../core/registry.models';
import { Dialog, Feedback } from '../../shared/dialogs';
import { Kpi, LIST_UI } from '../../shared/ui';
import { REGISTRY_STYLES } from './registry-styles';

interface ProjectForm { id: string | null; organisationId: string | null; code: string; name: string; customer: string; description: string; isActive: boolean }

/** Projects group devices of one deployment for one customer. A device can be in several of them. */
@Component({
  selector: 'app-projects',
  imports: [LIST_UI, Kpi, Dialog, FormsModule, RouterLink],
  template: `
    <app-page-header heading="Projects" text="A project groups the devices of one installation. A device can belong to several projects, each with its own site and location.">
      @if (canManage) {<button type="button" class="btn primary" (click)="form.set({ id: null, organisationId: null, code: '', name: '', customer: '', description: '', isActive: true })"><app-icon name="plus" [size]="16" />{{ 'New Project' | tr }}</button>}
    </app-page-header>
    @if (error()) {<div class="form-error" role="alert">{{ error() }}</div>}
    <div class="stack">
      @if (projects.data(); as all) {
        <div class="kpis">
          <app-kpi label="Projects" icon="grid" [value]="all.length" />
          <app-kpi label="In use" icon="check-circle" [value]="active()" tone="good" />
          <app-kpi label="Devices in projects" icon="cpu" [value]="devices()" note="A device in two projects counts twice" />
        </div>
        <section class="card">
          @if (all.length) {
            <div class="table-wrap"><table><thead><tr><th>{{ 'Project' | tr }}</th><th>{{ 'Customer' | tr }}</th><th>{{ 'Description' | tr }}</th><th class="num">{{ 'Devices' | tr }}</th><th>{{ 'Status' | tr }}</th><th>{{ 'Created' | tr }}</th><th></th></tr></thead><tbody>
              @for (p of all; track p.id) {
                <tr>
                  <td><strong>{{ p.name }}</strong><small class="mono">{{ p.code }}</small></td>
                  <td>{{ p.customer ?? '–' }}</td>
                  <td>{{ p.description ?? '' }}</td>
                  <td class="num">@if (p.deviceCount) {<a routerLink="/registry" [queryParams]="{ projectId: p.id }">{{ p.deviceCount }}</a>} @else {0}</td>
                  <td><app-badge [value]="p.isActive ? 'Active' : 'Deprecated'" [text]="p.isActive ? 'In use' : 'Closed'" /></td>
                  <td class="nowrap">{{ p.createdAt | as: 'date' }}</td>
                  <td><div class="actions"><a class="btn small" routerLink="/errors" [queryParams]="{ projectId: p.id }">{{ 'Errors' | tr }}</a>@if (canManage) {<button type="button" class="btn small" (click)="form.set({ id: p.id, organisationId: p.organisationId ?? null, code: p.code, name: p.name, customer: p.customer ?? '', description: p.description ?? '', isActive: p.isActive })">{{ 'Edit' | tr }}</button>}</div></td>
                </tr>
              }
            </tbody></table></div>
          } @else {
            <app-empty icon="grid" heading="No project yet" text="Create a project, then add devices to it on the page of each device.">
              @if (canManage) {<button type="button" class="btn primary" (click)="form.set({ id: null, organisationId: null, code: '', name: '', customer: '', description: '', isActive: true })">{{ 'New Project' | tr }}</button>}
            </app-empty>
          }
        </section>
        <p class="tipbox"><app-icon name="info" [size]="16" /><span>{{ 'Who may see a device is decided by its organisation. A project is a way to group and filter devices inside what a person may already see.' | tr }}</span></p>
      } @else {<section class="card"><app-state [loader]="projects" /></section>}
    </div>

    @if (form(); as f) {
      <app-dialog [heading]="f.id ? 'Edit Project' : 'New Project'" (closed)="form.set(null)">
        <form (ngSubmit)="save(f)">
          <div class="form-grid">
            <label class="field"><span>{{ 'Code' | tr }}</span><input name="code" class="mono" required maxlength="48" placeholder="METRO-LINE-2" [(ngModel)]="f.code" /></label>
            <label class="field"><span>{{ 'Name' | tr }}</span><input name="name" required maxlength="128" [(ngModel)]="f.name" /></label>
          </div>
          <label class="field"><span>{{ 'Customer' | tr }}</span><input name="customer" maxlength="128" [(ngModel)]="f.customer" /></label>
          <label class="field"><span>{{ 'Description' | tr }}</span><textarea name="description" rows="3" maxlength="1024" [(ngModel)]="f.description"></textarea></label>
          <label class="check"><input type="checkbox" name="active" [(ngModel)]="f.isActive" /> {{ 'In use: devices can be added to it' | tr }}</label>
          <footer><button type="button" class="btn" (click)="form.set(null)">{{ 'Cancel' | tr }}</button><button class="btn primary" [disabled]="!f.code.trim() || !f.name.trim()">{{ 'Save Project' | tr }}</button></footer>
        </form>
      </app-dialog>
    }
  `,
  styles: [REGISTRY_STYLES],
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class Projects {
  private readonly api = inject(ApiClient);
  private readonly feedback = inject(Feedback);
  readonly canManage = inject(AuthService).can('devices.manage');
  readonly error = signal('');
  readonly form = signal<ProjectForm | null>(null);
  readonly projects = new Loader(() => this.api.get<ProjectDto[]>('projects')).load();
  readonly active = computed(() => (this.projects.data() ?? []).filter((p) => p.isActive).length);
  readonly devices = computed(() => (this.projects.data() ?? []).reduce((sum, p) => sum + p.deviceCount, 0));

  save(f: ProjectForm): void {
    // The organisation of an existing project is sent back as it is: this page does not move a project.
    const body = { code: f.code.trim(), name: f.name.trim(), customer: f.customer.trim() || null, description: f.description.trim() || null, organisationId: f.organisationId, isActive: f.isActive };
    (f.id ? this.api.put<ProjectDto>(`projects/${f.id}`, body) : this.api.post<ProjectDto>('projects', body)).subscribe({
      next: () => {
        this.form.set(null);
        this.error.set('');
        this.feedback.done('Project saved');
        this.projects.load();
      },
      error: (e: unknown) => {
        this.form.set(null);
        this.error.set(errorMessage(e));
      },
    });
  }
}
