import { HttpEventType } from '@angular/common/http';
import { ChangeDetectionStrategy, Component, computed, inject, input, linkedSignal, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { RouterLink } from '@angular/router';
import { Observable, firstValueFrom } from 'rxjs';
import { ApiClient, Page, errorMessage } from '../../core/api-client';
import { DeviceClassDto, ModelDto, ModelVersionDto, VerificationResultDto } from '../../core/api.models';
import { AuthService } from '../../core/auth.service';
import { AsPipe } from '../../core/format';
import { Loader } from '../../core/loader';
import { Empty, PageHeader, State } from '../../shared/ui';

interface Step {
  name: string;
  text: string;
  state: 'waiting' | 'running' | 'done' | 'failed';
}

const steps = (): Step[] => [
  { name: 'Upload and validate', text: 'The platform checks format, size, inputs and outputs', state: 'waiting' },
  { name: 'Build package', text: 'Model, manifest and checksums in one file', state: 'waiting' },
  { name: 'Sign', text: 'ECDSA signature over the manifest', state: 'waiting' },
  { name: 'Verify', text: 'Signature and every checksum, as a device does it', state: 'waiting' },
];

/** Upload form and packaging in one pass. A failed step can be repeated without uploading again. */
@Component({
  selector: 'app-model-upload',
  imports: [PageHeader, State, Empty, FormsModule, RouterLink, AsPipe],
  template: `
    <app-page-header heading="Upload and package" text="Upload a model file. The platform validates, packages, signs and verifies it." />
    @if (models.data(); as page) {
      @if (page.items.length) {
        <div class="split">
          <form class="card" (ngSubmit)="start()">
            @if (error()) {
              <div class="form-error" role="alert">{{ error() }}</div>
            }
            <fieldset [disabled]="busy() || !!created()">
              <div class="form-grid">
                <label class="field"><span>Model</span><select name="model" required [(ngModel)]="modelId">@for (m of page.items; track m.id) {<option [value]="m.id">{{ m.name }}</option>}</select></label>
                <label class="field"><span>Version</span><input name="version" required placeholder="1.2.0" pattern="[0-9]+\\.[0-9]+\\.[0-9]+.*" [(ngModel)]="version" /><small>Semantic version, not used before</small></label>
              </div>
              <label class="drop" [class.over]="over()" (dragover)="$event.preventDefault(); over.set(true)" (dragleave)="over.set(false)" (drop)="drop($event)">
                <input type="file" accept=".onnx,.tflite" (change)="pick($any($event.target).files)" />
                @if (file(); as f) {
                  <strong>{{ f.name }}</strong><span>{{ f.size | as: 'bytes' }}</span>
                } @else {
                  <strong>Choose a model file or drop it here</strong><span>.onnx or .tflite</span>
                }
              </label>
              <div class="form-grid">
                <label class="field"><span>Inputs (JSON)</span><textarea name="inputs" class="mono" rows="3" [(ngModel)]="inputs"></textarea><small>Name, data type and shape; -1 for a variable size</small></label>
                <label class="field"><span>Outputs (JSON)</span><textarea name="outputs" class="mono" rows="3" [(ngModel)]="outputs"></textarea></label>
              </div>
              <div class="field"><span>Device classes that may run it</span>
                @for (c of classes.data() ?? []; track c.id) {
                  <label class="check"><input type="checkbox" [checked]="targets().includes(c.id)" (change)="toggle(c.id)" /> {{ c.name }} <span class="muted">{{ c.supportedFormats.join(', ') }}</span></label>
                }
              </div>
              <label class="field"><span>Baseline statistics (JSON file, optional)</span><input type="file" accept=".json" (change)="pickBaseline($any($event.target).files)" /><small>{{ baselineName() || 'Mean, spread and histogram per input. Needed for drift monitoring.' }}</small></label>
              <label class="field"><span>Release notes</span><textarea name="notes" rows="2" maxlength="4000" [(ngModel)]="notes"></textarea></label>
            </fieldset>
            @if (!created()) {
              <button class="btn primary" [disabled]="!ready()">{{ busy() ? 'Working…' : auth.can('models.sign') ? 'Upload, package and sign' : 'Upload and package' }}</button>
            }
          </form>
          <section class="card" aria-live="polite">
            <h2>Progress</h2>
            <ol class="steps">
              @for (s of progress(); track s.name) {
                <li [class]="s.state"><strong>{{ s.name }}</strong><span class="muted">{{ s.state === 'running' && $index === 0 && sent() < 100 ? 'Uploaded ' + sent() + '%' : s.text }}</span></li>
              }
            </ol>
            @if (created(); as v) {
              @if (failed()) {
                <button type="button" class="btn" (click)="resume()">Repeat failed step</button>
              } @else if (!busy()) {
                <p class="hint">Version {{ v.version }} is ready. Release it so that it can be deployed.</p>
              }
              <a class="btn" [routerLink]="['/models', v.modelId]" [queryParams]="{ version: v.id }">Open version</a>
            }
          </section>
        </div>
      } @else {
        <div class="card"><app-empty heading="Create a model first" text="A version always belongs to a model."><a class="btn primary" routerLink="/models">Open the model registry</a></app-empty></div>
      }
    } @else {
      <div class="card"><app-state [loader]="models" /></div>
    }
  `,
  styles: `
    fieldset { border: 0; padding: 0; margin: 0; min-width: 0; }
    .drop { display: grid; justify-items: center; gap: 2px; border: 1.5px dashed var(--line); border-radius: 8px; padding: 22px; margin-bottom: 14px; cursor: pointer; color: var(--muted); position: relative; text-align: center; }
    .drop strong { color: var(--text); overflow-wrap: anywhere; }
    .drop.over, .drop:focus-within { border-color: var(--accent); background: var(--accent-soft); }
    .drop input { position: absolute; inset: 0; opacity: 0; width: 100%; height: 100%; cursor: pointer; }
    .steps { list-style: none; counter-reset: s; padding: 0; margin: 0 0 14px; }
    .steps li { counter-increment: s; display: grid; padding: 0 0 16px 38px; position: relative; }
    .steps li::before { content: counter(s); position: absolute; left: 0; width: 26px; height: 26px; border-radius: 50%; display: grid; place-items: center; background: var(--sunken); font-weight: 600; font-size: 13px; }
    .steps li.running::before { background: var(--accent); color: var(--on-accent); }
    .steps li.done::before { content: '✓'; background: var(--good-soft); color: var(--good); }
    .steps li.failed::before { content: '✕'; background: var(--critical-soft); color: var(--critical); }
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class ModelUpload {
  readonly auth = inject(AuthService);
  private readonly api = inject(ApiClient);
  /** Preselected model from the address. */
  readonly model = input<string>();
  readonly models = new Loader(() => this.api.get<Page<ModelDto>>('models', { status: 'Active', pageSize: 200, sort: 'name:asc' })).load();
  readonly classes = new Loader(() => this.api.get<DeviceClassDto[]>('device-classes')).load();
  readonly modelId = linkedSignal(() => this.model() ?? this.models.data()?.items[0]?.id ?? '');
  readonly version = signal('');
  readonly file = signal<File | null>(null);
  readonly inputs = signal('[{"name":"input","dtype":"float32","shape":[-1,16]}]');
  readonly outputs = signal('[{"name":"reconstruction_error","dtype":"float32","shape":[-1,1]}]');
  readonly targets = linkedSignal(() => (this.classes.data() ?? []).map((c) => c.id));
  readonly baseline = signal('');
  readonly baselineName = signal('');
  readonly notes = signal('');
  readonly over = signal(false);
  readonly sent = signal(0);
  readonly progress = signal(steps());
  readonly created = signal<ModelVersionDto | null>(null);
  readonly error = signal('');
  readonly busy = computed(() => this.progress().some((s) => s.state === 'running'));
  readonly failed = computed(() => this.progress().some((s) => s.state === 'failed'));
  readonly ready = computed(() => !this.busy() && !!this.file() && !!this.modelId() && /^\d+\.\d+\.\d+/.test(this.version()) && this.targets().length > 0);

  pick(files: FileList | null): void {
    const file = files?.item(0) ?? null;
    this.error.set(file && !/\.(onnx|tflite)$/i.test(file.name) ? 'Only .onnx and .tflite files can be uploaded.' : '');
    this.file.set(this.error() ? null : file);
  }

  drop(event: DragEvent): void {
    event.preventDefault();
    this.over.set(false);
    this.pick(event.dataTransfer?.files ?? null);
  }

  async pickBaseline(files: FileList | null): Promise<void> {
    const file = files?.item(0);
    this.baseline.set(file ? await file.text() : '');
    this.baselineName.set(file?.name ?? '');
  }

  toggle(id: string): void {
    this.targets.update((t) => (t.includes(id) ? t.filter((x) => x !== id) : [...t, id]));
  }

  async start(): Promise<void> {
    this.error.set('');
    this.progress.set(steps());
    if (await this.run(0, () => this.upload())) {
      await this.resume();
    }
  }

  /** Continues with the first step that is not done. */
  async resume(): Promise<void> {
    const version = this.created()!;
    const path = `models/${version.modelId}`;
    const body = { versionId: version.id };
    const signing = this.auth.can('models.sign');
    const actions: (() => Promise<unknown>)[] = [
      () => this.call(this.api.post(`${path}/versions/${version.id}/package`)),
      () => this.call(this.api.post(`${path}/sign`, body)),
      async () => {
        const result = await this.call(this.api.post<VerificationResultDto>(`${path}/verify`, body));
        if (!result.isValid) {
          throw new Error(result.checks.filter((c) => !c.passed).map((c) => c.detail).join(' '));
        }
      },
    ];
    this.error.set('');
    for (const [i, action] of actions.slice(0, signing ? 3 : 1).entries()) {
      if (this.progress()[i + 1].state !== 'done' && !(await this.run(i + 1, action))) {
        return;
      }
    }
  }

  private async run(index: number, action: () => Promise<unknown>): Promise<boolean> {
    this.set(index, 'running');
    try {
      await action();
      this.set(index, 'done');
      return true;
    } catch (e) {
      this.set(index, 'failed');
      this.error.set(errorMessage(e));
      return false;
    }
  }

  private set(index: number, state: Step['state']): void {
    this.progress.update((list) => list.map((s, i) => (i === index ? { ...s, state } : s)));
  }

  private call<T>(request: Observable<T>): Promise<T> {
    return firstValueFrom(request);
  }

  private upload(): Promise<void> {
    const form = new FormData();
    form.append('file', this.file()!);
    form.append('version', this.version().trim());
    form.append('inputSpec', this.inputs());
    form.append('outputSpec', this.outputs());
    this.targets().forEach((id) => form.append('targetDeviceClassIds', id));
    if (this.baseline()) form.append('baselineStats', this.baseline());
    if (this.notes().trim()) form.append('releaseNotes', this.notes().trim());
    return new Promise((resolve, reject) => {
      this.api.upload<ModelVersionDto>(`models/${this.modelId()}/versions`, form).subscribe({
        next: (event) => {
          if (event.type === HttpEventType.UploadProgress && event.total) {
            this.sent.set(Math.round((event.loaded / event.total) * 100));
          } else if (event.type === HttpEventType.Response) {
            this.created.set(event.body);
            resolve();
          }
        },
        error: reject,
      });
    });
  }
}
