import { ChangeDetectionStrategy, Component, inject, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { RouterLink } from '@angular/router';
import { ApiClient, errorMessage } from '../../core/api-client';
import { AuthService } from '../../core/auth.service';
import { Loader } from '../../core/loader';
import { DeviceCategoryDto, IntegrationMode, MODES, ManufacturerDto, modeLabel } from '../../core/registry.models';
import { SectionTabs } from '../../layout/section-tabs';
import { Dialog, Feedback } from '../../shared/dialogs';
import { LIST_UI, Tabs } from '../../shared/ui';
import { REGISTRY_STYLES } from './registry-styles';

interface CategoryForm { id: string | null; code: string; name: string; description: string; sortOrder: number; isActive: boolean }
interface TypeForm { id: string | null; categoryId: string; code: string; name: string; defaultIntegrationMode: IntegrationMode; description: string; isActive: boolean }
interface MakerForm { id: string | null; name: string; website: string; notes: string }

/** The kinds of device the platform knows. They are rows of the database, so a new kind needs no new release. */
@Component({
  selector: 'app-taxonomy',
  imports: [LIST_UI, Tabs, Dialog, FormsModule, RouterLink, SectionTabs],
  template: `
    <app-page-header heading="Categories & Types" text="The kinds of device this platform knows. Add a category or a type here; nothing in the software has to change for it.">
      @if (canManage) {
        @if (view() === 'makers') {<button type="button" class="btn primary" (click)="maker.set({ id: null, name: '', website: '', notes: '' })"><app-icon name="plus" [size]="16" />{{ 'New Manufacturer' | tr }}</button>}
        @else {<button type="button" class="btn primary" (click)="category.set({ id: null, code: '', name: '', description: '', sortOrder: next(), isActive: true })"><app-icon name="plus" [size]="16" />{{ 'New Category' | tr }}</button>}
      }
    </app-page-header>
    <app-section-tabs of="/registry" />
    <app-tabs [options]="views" [(selected)]="view" />
    @if (error()) {<div class="form-error" role="alert">{{ error() }}</div>}
    <div class="stack">
      @if (view() === 'kinds') {
        @if (categories.data(); as all) {
          @for (c of all; track c.id) {
            <section class="card" [class.off]="!c.isActive">
              <div class="card-head">
                <h2>{{ c.name }} <span class="mono muted">{{ c.code }}</span>@if (!c.isActive) {<app-badge value="Deprecated" text="Not in use" />}</h2>
                @if (canManage) {<div class="actions"><button type="button" class="btn small" (click)="type.set({ id: null, categoryId: c.id, code: '', name: '', defaultIntegrationMode: 'PROTOCOL_CONNECTED_DEVICE', description: '', isActive: true })"><app-icon name="plus" [size]="14" />{{ 'New Type' | tr }}</button><button type="button" class="btn small" (click)="category.set({ id: c.id, code: c.code, name: c.name, description: c.description ?? '', sortOrder: c.sortOrder, isActive: c.isActive })">{{ 'Edit' | tr }}</button></div>}
              </div>
              @if (c.description) {<p class="muted">{{ c.description }}</p>}
              @if (c.types.length) {
                <div class="table-wrap"><table><thead><tr><th>{{ 'Device Type' | tr }}</th><th>{{ 'Usually reached as' | tr }}</th><th class="num">{{ 'Devices' | tr }}</th><th></th></tr></thead><tbody>
                  @for (t of c.types; track t.id) {<tr><td><strong>{{ t.name }}</strong>@if (!t.isActive) { <app-badge value="Deprecated" text="Not in use" />}<small class="mono">{{ t.code }}</small></td><td><span class="chip">{{ mode(t.defaultIntegrationMode) | tr }}</span></td>
                    <td class="num">@if (t.deviceCount) {<a routerLink="/registry" [queryParams]="{ deviceTypeId: t.id }">{{ t.deviceCount }}</a>} @else {0}</td>
                    <td>@if (canManage) {<button type="button" class="btn small" (click)="type.set({ id: t.id, categoryId: t.categoryId, code: t.code, name: t.name, defaultIntegrationMode: t.defaultIntegrationMode, description: t.description ?? '', isActive: t.isActive })">{{ 'Edit' | tr }}</button>}</td></tr>}
                </tbody></table></div>
              } @else {<p class="muted">{{ 'No device type in this category yet.' | tr }}</p>}
            </section>
          } @empty {<section class="card"><app-empty icon="layers" heading="No category" text="Run the seed script 004_device_taxonomy.sql, or add the first category here." /></section>}
        } @else {<section class="card"><app-state [loader]="categories" /></section>}
      } @else {
        <section class="card">
          @if (manufacturers.data(); as makers) {
            @if (makers.length) {
              <div class="table-wrap"><table><thead><tr><th>{{ 'Manufacturer' | tr }}</th><th>{{ 'Website' | tr }}</th><th>{{ 'Notes' | tr }}</th><th class="num">{{ 'Devices' | tr }}</th><th></th></tr></thead><tbody>
                @for (m of makers; track m.id) {<tr><td><strong>{{ m.name }}</strong></td><td class="mono">{{ m.website ?? '–' }}</td><td>{{ m.notes ?? '' }}</td><td class="num">{{ m.deviceCount }}</td><td>@if (canManage) {<button type="button" class="btn small" (click)="maker.set({ id: m.id, name: m.name, website: m.website ?? '', notes: m.notes ?? '' })">{{ 'Edit' | tr }}</button>}</td></tr>}
              </tbody></table></div>
            } @else {<app-empty icon="building" heading="No manufacturer" text="A manufacturer is entered once and then chosen on each of its devices." />}
          } @else {<app-state [loader]="manufacturers" />}
        </section>
      }
    </div>

    @if (category(); as f) {
      <app-dialog [heading]="f.id ? 'Edit Category' : 'New Category'" (closed)="category.set(null)">
        <form (ngSubmit)="save(f.id ? api.put('registry/categories/' + f.id, body(f)) : api.post('registry/categories', body(f)), 'Category saved')">
          <div class="form-grid">
            <label class="field"><span>{{ 'Code' | tr }}</span><input name="code" class="mono" required maxlength="48" placeholder="INDUSTRIAL_IOT" [(ngModel)]="f.code" /></label>
            <label class="field"><span>{{ 'Name' | tr }}</span><input name="name" required maxlength="128" [(ngModel)]="f.name" /></label>
          </div>
          <label class="field"><span>{{ 'Description' | tr }}</span><textarea name="description" rows="3" maxlength="1024" [(ngModel)]="f.description"></textarea></label>
          <label class="field"><span>{{ 'Position in lists' | tr }}</span><input type="number" name="sort" min="0" max="9999" [(ngModel)]="f.sortOrder" /></label>
          <label class="check"><input type="checkbox" name="active" [(ngModel)]="f.isActive" /> {{ 'In use: offered when a device is registered' | tr }}</label>
          <footer><button type="button" class="btn" (click)="category.set(null)">{{ 'Cancel' | tr }}</button><button class="btn primary" [disabled]="!f.code.trim() || !f.name.trim()">{{ 'Save Category' | tr }}</button></footer>
        </form>
      </app-dialog>
    }
    @if (type(); as f) {
      <app-dialog [heading]="f.id ? 'Edit Device Type' : 'New Device Type'" (closed)="type.set(null)">
        <form (ngSubmit)="save(f.id ? api.put('registry/device-types/' + f.id, body(f)) : api.post('registry/device-types', body(f)), 'Device type saved')">
          <label class="field"><span>{{ 'Category' | tr }}</span><select name="category" required [(ngModel)]="f.categoryId">@for (c of categories.data() ?? []; track c.id) {<option [value]="c.id">{{ c.name }}</option>}</select></label>
          <div class="form-grid">
            <label class="field"><span>{{ 'Code' | tr }}</span><input name="code" class="mono" required maxlength="48" placeholder="PLC" [(ngModel)]="f.code" /></label>
            <label class="field"><span>{{ 'Name' | tr }}</span><input name="name" required maxlength="128" [(ngModel)]="f.name" /></label>
          </div>
          <label class="field"><span>{{ 'Usually reached as' | tr }}</span><select name="mode" [(ngModel)]="f.defaultIntegrationMode">@for (m of modes; track m.value) {<option [value]="m.value">{{ m.label | tr }}</option>}</select><small>{{ 'A suggestion for the registration. Each device keeps its own setting.' | tr }}</small></label>
          <label class="field"><span>{{ 'Description' | tr }}</span><textarea name="description" rows="3" maxlength="1024" [(ngModel)]="f.description"></textarea></label>
          <label class="check"><input type="checkbox" name="active" [(ngModel)]="f.isActive" /> {{ 'In use: offered when a device is registered' | tr }}</label>
          <footer><button type="button" class="btn" (click)="type.set(null)">{{ 'Cancel' | tr }}</button><button class="btn primary" [disabled]="!f.code.trim() || !f.name.trim()">{{ 'Save Device Type' | tr }}</button></footer>
        </form>
      </app-dialog>
    }
    @if (maker(); as f) {
      <app-dialog [heading]="f.id ? 'Edit Manufacturer' : 'New Manufacturer'" (closed)="maker.set(null)">
        <form (ngSubmit)="save(f.id ? api.put('registry/manufacturers/' + f.id, body(f)) : api.post('registry/manufacturers', body(f)), 'Manufacturer saved')">
          <label class="field"><span>{{ 'Name' | tr }}</span><input name="name" required maxlength="128" [(ngModel)]="f.name" /></label>
          <label class="field"><span>{{ 'Website' | tr }}</span><input name="website" maxlength="256" placeholder="https://" [(ngModel)]="f.website" /></label>
          <label class="field"><span>{{ 'Notes' | tr }}</span><textarea name="notes" rows="3" maxlength="1024" [(ngModel)]="f.notes"></textarea></label>
          <footer><button type="button" class="btn" (click)="maker.set(null)">{{ 'Cancel' | tr }}</button><button class="btn primary" [disabled]="!f.name.trim()">{{ 'Save Manufacturer' | tr }}</button></footer>
        </form>
      </app-dialog>
    }
  `,
  styles: [REGISTRY_STYLES, `.card.off { opacity: .72; } app-tabs { display: block; margin-bottom: 16px; }`],
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class Taxonomy {
  readonly api = inject(ApiClient);
  private readonly feedback = inject(Feedback);
  readonly canManage = inject(AuthService).can('system.manage');
  readonly modes = MODES;
  readonly mode = modeLabel;
  readonly views = [{ value: 'kinds', label: 'Categories and Types' }, { value: 'makers', label: 'Manufacturers' }];
  readonly view = signal('kinds');
  readonly error = signal('');
  readonly categories = new Loader(() => this.api.get<DeviceCategoryDto[]>('registry/categories')).load();
  readonly manufacturers = new Loader(() => this.api.get<ManufacturerDto[]>('registry/manufacturers')).load();
  readonly category = signal<CategoryForm | null>(null);
  readonly type = signal<TypeForm | null>(null);
  readonly maker = signal<MakerForm | null>(null);

  next = (): number => Math.max(0, ...(this.categories.data() ?? []).map((c) => c.sortOrder)) + 10;

  /** The form without its id, and with empty texts as "not entered". */
  body(form: CategoryForm | TypeForm | MakerForm): Record<string, unknown> {
    const { id: _, ...fields } = form;
    return Object.fromEntries(Object.entries(fields).map(([key, value]) => [key, typeof value === 'string' ? value.trim() || (key === 'code' || key === 'name' ? '' : null) : value]));
  }

  save(request: ReturnType<ApiClient['post']>, message: string): void {
    request.subscribe({
      next: () => {
        this.close();
        this.error.set('');
        this.feedback.done(message);
        this.categories.load();
        this.manufacturers.load();
      },
      error: (e: unknown) => {
        this.close();
        this.error.set(errorMessage(e));
      },
    });
  }

  private close(): void {
    this.category.set(null);
    this.type.set(null);
    this.maker.set(null);
  }
}
