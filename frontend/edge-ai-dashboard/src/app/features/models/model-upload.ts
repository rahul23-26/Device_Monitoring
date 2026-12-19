import { HttpEventType } from '@angular/common/http';
import { ChangeDetectionStrategy, Component, computed, inject, input, linkedSignal, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { RouterLink } from '@angular/router';
import { Observable, firstValueFrom } from 'rxjs';
import { ApiClient, Page, errorMessage } from '../../core/api-client';
import { ModelDto, ModelVersionDto, VerificationResultDto } from '../../core/api.models';
import { AuthService } from '../../core/auth.service';
import { DeviceClasses, shortClass } from '../../core/device-classes.service';
import { AsPipe, label } from '../../core/format';
import { Loader } from '../../core/loader';
import { TranslatePipe } from '../../core/preferences.service';
import { Feedback } from '../../shared/dialogs';
import { Icon } from '../../shared/icons';
import { Hint } from '../../shared/tip';
import { PageHeader, State } from '../../shared/ui';
import { Pipeline, Stage, StageState } from '../../shared/widgets';
import { TASK_TYPES } from './model-list';
import { proofs } from './proofs';

interface Step {
  name: string;
  text: string;
  state: StageState;
}

const steps = (): Step[] => [
  { name: 'Upload and Check', text: 'Format, size, inputs and outputs', state: 'waiting' },
  { name: 'Build Package', text: 'Model and description in one file', state: 'waiting' },
  { name: 'Sign', text: 'Proves where the model comes from', state: 'waiting' },
  { name: 'Verify', text: 'Checked the way a device does it', state: 'waiting' },
];

const NEW = 'new';
/** "1.2.0" -> "1.3.0" */
export function nextVersion(latest?: string | null): string {
  const parts = /^(\d+)\.(\d+)\.\d+/.exec(latest ?? '');
  return parts ? `${parts[1]}.${Number(parts[2]) + 1}.0` : '1.0.0';
}

/** Upload form, packaging and confirmation in one pass. A failed step can be repeated without uploading again. */
@Component({
  selector: 'app-model-upload',
  imports: [PageHeader, State, Pipeline, Icon, Hint, FormsModule, RouterLink, AsPipe, TranslatePipe],
  template: `
    <app-page-header heading="Model Packaging" text="Upload an AI model. It is checked, packaged and signed, so that only genuine models reach your devices." />
    @if (models.data(); as page) {
      @switch (phase()) {
        @case ('form') {
          <form class="split" (ngSubmit)="start()">
            <div class="card">
              @if (error()) {<div class="form-error" role="alert"><app-icon name="alert-circle" /><span>{{ error() }}</span></div>}
              <section class="part">
                <h2><span class="n">1</span>{{ 'Choose your model file' | tr }}</h2>
                <label class="drop" [class.over]="over()" [class.filled]="file()" (dragover)="$event.preventDefault(); over.set(true)" (dragleave)="over.set(false)" (drop)="drop($event)">
                  <input type="file" accept=".onnx,.tflite" [attr.aria-label]="'Model file' | tr" (change)="pick($any($event.target).files)" />
                  @if (file(); as f) {
                    <span class="state-icon good"><app-icon name="check-circle" [size]="24" /></span><strong>{{ f.name }}</strong>
                    <span class="checks"><span><app-icon name="check" [size]="14" />{{ formatOf(f) }} {{ 'format supported' | tr }}</span><span><app-icon name="check" [size]="14" />{{ f.size | as: 'bytes' }}</span></span>
                    <small>{{ 'Click or drop another file to replace it' | tr }}</small>
                  } @else {
                    <span class="state-icon"><app-icon name="upload" [size]="24" /></span><strong>{{ 'Drop your model here, or click to browse' | tr }}</strong><small>{{ 'ONNX or TensorFlow Lite (.onnx, .tflite)' | tr }}</small>
                  }
                </label>
                @if (fileError()) {<div class="form-error" role="alert"><app-icon name="alert-circle" /><span>{{ fileError() | tr }}</span></div>}
              </section>
              <section class="part">
                <h2><span class="n">2</span>{{ 'Describe it' | tr }}</h2>
                <div class="form-grid">
                  <label class="field"><span>{{ 'Model' | tr }}</span><select name="model" required [(ngModel)]="modelId">@for (m of page.items; track m.id) {<option [value]="m.id">{{ m.name }}</option>}<option value="new">+ {{ 'Create a new model' | tr }}</option></select></label>
                  <label class="field"><span>{{ 'Version' | tr }}</span><input name="version" required [(ngModel)]="version" /><small>{{ (versionValid() ? 'A number that was not used before' : 'Use three numbers, for example 1.2.0') | tr }}</small></label>
                </div>
                @if (modelId() === 'new') {
                  <div class="form-grid">
                    <label class="field"><span>{{ 'Name of the new model' | tr }}</span><input name="newName" maxlength="128" placeholder="pump-vibration-monitor" [(ngModel)]="newName" /></label>
                    <label class="field"><span>{{ 'Model type' | tr }}</span><select name="task" [(ngModel)]="taskType">@for (t of tasks; track t.value) {<option [value]="t.value">{{ t.label | tr }}</option>}</select></label>
                  </div>
                }
                <label class="field"><span>{{ 'What changed? (optional)' | tr }}</span><textarea name="notes" rows="2" maxlength="4000" [placeholder]="'Retrained with data from November' | tr" [(ngModel)]="notes"></textarea></label>
              </section>
              <section class="part">
                <h2><span class="n">3</span>{{ 'Where may it run?' | tr }}</h2>
                <div class="choices">
                  @for (c of classes.all(); track c.id) {
                    <label class="choice" [class.on]="targets().includes(c.id)"><input type="checkbox" [checked]="targets().includes(c.id)" (change)="toggle(c.id)" /><span><strong>{{ short(c.name) }}</strong><small>{{ c.deviceCount }} {{ (c.deviceCount === 1 ? 'device' : 'devices') | tr }} · {{ formats(c.supportedFormats) }}</small></span></label>
                  }
                </div>
              </section>
              <section class="part">
                <h2><span class="n">4</span>{{ 'Drift detection' | tr }} <small class="muted">{{ 'optional' | tr }}</small></h2>
                <label class="drop slim" [class.filled]="baselineName()"><input type="file" accept=".json" [attr.aria-label]="'Training statistics' | tr" (change)="pickBaseline($any($event.target).files)" /><app-icon [name]="baselineName() ? 'check-circle' : 'waves'" /><span><strong>{{ baselineName() || ('Add training statistics (.json)' | tr) }}</strong><small>{{ 'With them, the platform warns you when real inputs differ from the training data.' | tr }}</small></span></label>
                <details>
                  <summary>{{ 'Advanced: model inputs and outputs' | tr }}</summary>
                  <div class="form-grid advanced">
                    <label class="field"><span>{{ 'Inputs (JSON)' | tr }} <app-hint text="Name, data type and shape of each input. Use -1 for a variable size." /></span><textarea name="inputs" class="mono" rows="3" [(ngModel)]="inputs"></textarea></label>
                    <label class="field"><span>{{ 'Outputs (JSON)' | tr }}</span><textarea name="outputs" class="mono" rows="3" [(ngModel)]="outputs"></textarea></label>
                  </div>
                </details>
              </section>
              <div class="step-foot"><span class="support">{{ missing() | tr }}</span><button class="btn primary large" [disabled]="!ready()"><app-icon name="package" [size]="17" />{{ (auth.can('models.sign') ? 'Upload and Sign Model' : 'Upload and Package Model') | tr }}</button></div>
            </div>
            <aside class="card summary-card">
              <h2>{{ 'What happens next' | tr }}</h2>
              <ol class="next">@for (s of progress(); track s.name; let i = $index) {<li><span class="n">{{ i + 1 }}</span><div><strong>{{ s.name | tr }}</strong><small>{{ s.text | tr }}</small></div></li>}</ol>
              <p class="support">{{ 'This usually takes a few seconds. Nothing is sent to a device.' | tr }}</p>
            </aside>
          </form>
        }
        @case ('work') {
          <section class="card work" aria-live="polite">
            <span class="state-icon" [class.bad]="failed()"><app-icon [name]="failed() ? 'alert-circle' : 'package'" [size]="26" /></span>
            <h2>{{ (failed() ? 'This step did not work' : 'Preparing your model') | tr }}</h2>
            <p class="muted">@if (failed()) {{{ error() }}} @else if (progress()[0].state === 'active' && sent() < 100) {{{ 'Uploading' | tr }} {{ sent() }}%} @else {{{ current()?.text ?? '' | tr }}}</p>
            <app-pipeline [stages]="stages()" />
            @if (failed()) {
              <div class="actions">
                @if (created()) {<button type="button" class="btn primary" (click)="resume()"><app-icon name="refresh" [size]="16" />{{ 'Try Again' | tr }}</button><a class="btn" [routerLink]="['/models', created()!.modelId]">{{ 'View Model Details' | tr }}</a>}
                @else {<button type="button" class="btn primary" (click)="correct()"><app-icon name="arrow-left" [size]="16" />{{ 'Change Details' | tr }}</button>}
              </div>
            }
          </section>
        }
        @case ('done') {
          @if (created(); as v) {
            <section class="card done">
              <span class="seal"><app-icon [name]="signed() ? 'shield' : 'package'" [size]="34" /></span>
              <h2>{{ (signed() ? 'Your Model Is Signed and Verified' : 'Your Model Is Packaged') | tr }}</h2>
              <p class="muted">{{ (released() ? 'It is released and ready to deploy.' : signed() ? 'Release it to make it available for deployments.' : 'A person with the signing role must sign it before it can be deployed.') | tr }}</p>
              <dl>
                <div><dt>{{ 'Model' | tr }}</dt><dd>{{ v.modelName }}</dd></div>
                <div><dt>{{ 'Version' | tr }}</dt><dd><span class="ver">{{ v.version }}</span></dd></div>
                <div><dt>{{ 'File' | tr }}</dt><dd>{{ v.format | as: 'label' }}, {{ v.fileSizeBytes | as: 'bytes' }}</dd></div>
                <div><dt>{{ 'Compatible devices' | tr }}</dt><dd>{{ names(v) }}</dd></div>
                <div><dt>{{ 'Drift detection' | tr }}</dt><dd>{{ (v.hasBaselineStats ? 'Available' : 'Not available') | tr }}</dd></div>
              </dl>
              @if (verification(); as r) {<ul class="proof">@for (c of proofs(r.checks); track c.text) {<li><app-icon [name]="c.passed ? 'check' : 'x'" [size]="15" />{{ c.text | tr }}</li>}</ul>}
              <div class="actions">
                @if (released()) {
                  @if (auth.can('deployments.manage')) {<a class="btn primary large" routerLink="/deployments/new" [queryParams]="{ version: v.id }"><app-icon name="rocket" [size]="17" />{{ 'Deploy Model' | tr }}</a>}
                } @else if (signed()) {<button type="button" class="btn primary large" [disabled]="releasing()" (click)="release(v)"><app-icon name="check-circle" [size]="17" />{{ 'Release for Deployment' | tr }}</button>}
                <a class="btn large" [routerLink]="['/models', v.modelId]" [queryParams]="{ version: v.id }">{{ 'View Model Details' | tr }}</a>
                <button type="button" class="btn link large" (click)="again()">{{ 'Upload Another' | tr }}</button>
              </div>
            </section>
          }
        }
      }
    } @else {
      <div class="card"><app-state [loader]="models" /></div>
    }
  `,
  styles: `
    .part { padding-bottom: 14px; margin-bottom: 20px; border-bottom: 1px solid var(--line); }
    .part:last-of-type { border: 0; margin: 0; padding: 0; }
    .part h2 { font-size: 16px; display: flex; align-items: center; gap: 10px; margin-bottom: 14px; }
    .part h2 small { font-weight: 400; }
    .n { display: inline-grid; place-items: center; width: 24px; height: 24px; border-radius: 50%; background: var(--accent-soft); color: var(--accent); font-size: 12.5px; font-weight: 600; flex: none; }
    .drop { display: grid; justify-items: center; gap: 4px; border: 1.5px dashed var(--line-strong); border-radius: 12px; padding: 30px 20px; margin-bottom: 14px; cursor: pointer; position: relative; text-align: center; transition: background .16s, border-color .16s; }
    .drop small { color: var(--muted); }
    .drop strong { overflow-wrap: anywhere; }
    .drop:hover, .drop.over, .drop:focus-within { border-color: var(--accent); background: color-mix(in srgb, var(--accent-soft) 50%, transparent); }
    .drop.filled { border-style: solid; border-color: color-mix(in srgb, var(--fill-good) 45%, transparent); background: color-mix(in srgb, var(--good-soft) 45%, transparent); }
    .drop input { position: absolute; inset: 0; opacity: 0; width: 100%; height: 100%; cursor: pointer; }
    .drop .checks { display: flex; gap: 16px; color: var(--good); font-size: 13px; font-weight: 500; }
    .drop .checks span { display: flex; gap: 5px; align-items: center; }
    .drop.slim { display: flex; text-align: left; gap: 14px; padding: 14px 18px; justify-items: start; align-items: center; }
    .drop.slim app-icon { color: var(--accent); }
    .drop.slim.filled app-icon { color: var(--good); }
    .drop.slim small { display: block; }
    .state-icon { display: grid; place-items: center; width: 50px; height: 50px; border-radius: 14px; background: var(--accent-soft); color: var(--accent); margin-bottom: 8px; }
    .state-icon.good { background: var(--good-soft); color: var(--good); }
    .state-icon.bad { background: var(--critical-soft); color: var(--critical); }
    .choices { margin-bottom: 4px; }
    .advanced { padding-top: 8px; }
    .next { list-style: none; margin: 0 0 14px; padding: 0; display: grid; gap: 15px; }
    .next li { display: flex; gap: 12px; }
    .next small { display: block; color: var(--muted); }
    .next + p { margin: 0; padding-top: 14px; border-top: 1px solid var(--line); }
    .work, .done { display: grid; justify-items: center; text-align: center; padding: 44px 24px 40px; }
    .work h2, .done h2 { font-size: 22px; letter-spacing: -.018em; }
    .work p { min-height: 22px; margin: 6px 0 28px; max-width: 60ch; }
    .work app-pipeline { width: min(820px, 100%); }
    .work .actions { margin-top: 26px; }
    .seal { display: grid; place-items: center; width: 76px; height: 76px; border-radius: 50%; color: #fff; background: var(--fill-good); margin-bottom: 18px; box-shadow: 0 0 0 10px color-mix(in srgb, var(--fill-good) 14%, transparent); animation: seal .5s var(--ease); }
    @keyframes seal { from { transform: scale(.5); opacity: 0; } 60% { transform: scale(1.06); } }
    .done > p { margin: 6px 0 26px; }
    .done dl { display: flex; flex-wrap: wrap; justify-content: center; gap: 16px 40px; margin: 0 0 22px; padding: 18px 28px; background: var(--sunken); border-radius: 12px; text-align: left; }
    .done dt { color: var(--muted); font-size: 12.5px; }
    .done dd { margin: 2px 0 0; font-weight: 500; }
    .proof { list-style: none; display: flex; flex-wrap: wrap; justify-content: center; gap: 8px 22px; margin: 0 0 28px; padding: 0; color: var(--good); font-size: 13px; font-weight: 500; }
    .proof li { display: flex; gap: 6px; align-items: center; }
    .done .actions { justify-content: center; }
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class ModelUpload {
  readonly auth = inject(AuthService);
  readonly classes = inject(DeviceClasses).load();
  private readonly api = inject(ApiClient);
  private readonly feedback = inject(Feedback);
  readonly tasks = TASK_TYPES;
  readonly short = shortClass;
  /** Preselected model from the address. */
  readonly model = input<string>();
  readonly models = new Loader(() => this.api.get<Page<ModelDto>>('models', { status: 'Active', pageSize: 200, sort: 'name:asc' })).load();
  readonly modelId = linkedSignal(() => this.model() ?? this.models.data()?.items[0]?.id ?? NEW);
  readonly newName = signal('');
  readonly taskType = signal('anomaly-detection');
  readonly version = linkedSignal(() => nextVersion(this.models.data()?.items.find((m) => m.id === this.modelId())?.latestVersion));
  readonly file = signal<File | null>(null);
  readonly fileError = signal('');
  readonly inputs = signal('[{"name":"input","dtype":"float32","shape":[-1,16]}]');
  readonly outputs = signal('[{"name":"reconstruction_error","dtype":"float32","shape":[-1,1]}]');
  readonly targets = linkedSignal(() => this.classes.all().map((c) => c.id));
  readonly baseline = signal('');
  readonly baselineName = signal('');
  readonly notes = signal('');
  readonly over = signal(false);
  readonly sent = signal(0);
  readonly progress = signal(steps());
  readonly created = signal<ModelVersionDto | null>(null);
  readonly verification = signal<VerificationResultDto | null>(null);
  readonly error = signal('');
  readonly phase = signal<'form' | 'work' | 'done'>('form');
  readonly released = signal(false);
  readonly releasing = signal(false);
  readonly current = computed(() => this.progress().find((s) => s.state === 'active'));
  readonly failed = computed(() => this.progress().some((s) => s.state === 'failed'));
  readonly signed = computed(() => this.verification()?.isValid ?? false);
  readonly stages = computed<Stage[]>(() => this.progress().map((s, i) => ({ name: s.name, state: s.state, note: s.state === 'done' ? 'Done' : s.state === 'failed' ? 'Did not work' : s.state === 'active' ? 'Working' : 'Waiting', percent: i === 0 && s.state === 'active' ? this.sent() : undefined })));
  readonly versionValid = computed(() => /^\d+\.\d+\.\d+/.test(this.version()));
  /** The one thing that is still needed, in the order of the form. */
  readonly missing = computed(() => (!this.file() ? 'Choose a model file to continue.' : this.modelId() === NEW && !this.newName().trim() ? 'Give the new model a name.' : !this.versionValid() ? 'Enter a version number.' : this.targets().length === 0 ? 'Choose at least one device type.' : ''));
  readonly ready = computed(() => this.missing() === '');

  readonly formats = (list: string[]): string => list.map(label).join(', ');
  formatOf = (f: File): string => (/\.onnx$/i.test(f.name) ? 'ONNX' : 'TensorFlow Lite');
  names = (v: ModelVersionDto): string => v.targetDeviceClasses.map((c) => shortClass(c.name)).join(', ');
  readonly proofs = proofs;

  pick(files: FileList | null): void {
    const file = files?.item(0) ?? null;
    if (!file) return;
    this.fileError.set(!/\.(onnx|tflite)$/i.test(file.name) ? 'This file type is not supported. Choose an .onnx or .tflite file.' : file.size === 0 ? 'This file is empty. Export the model again.' : '');
    this.file.set(this.fileError() ? null : file);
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
    if (!this.ready()) return;
    this.error.set('');
    this.sent.set(0);
    this.progress.set(steps());
    this.phase.set('work');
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
        this.verification.set(result);
      },
    ];
    this.error.set('');
    for (const [i, action] of actions.slice(0, signing ? 3 : 1).entries()) {
      if (this.progress()[i + 1].state !== 'done' && !(await this.run(i + 1, action))) {
        return;
      }
    }
    // The finished steps stay on the screen for a moment before the result replaces them.
    setTimeout(() => this.phase.set('done'), 700);
  }

  correct(): void {
    this.phase.set('form');
    this.progress.set(steps());
  }

  release(v: ModelVersionDto): void {
    this.releasing.set(true);
    this.api.post(`models/${v.modelId}/versions/${v.id}/release`).subscribe({
      next: () => {
        this.releasing.set(false);
        this.released.set(true);
        this.feedback.done('Released. The model can be deployed now.');
      },
      error: (e) => {
        this.releasing.set(false);
        this.feedback.failed(e);
      },
    });
  }

  again(): void {
    this.created.set(null);
    this.verification.set(null);
    this.released.set(false);
    this.file.set(null);
    this.baseline.set('');
    this.baselineName.set('');
    this.notes.set('');
    this.newName.set('');
    this.models.load();
    this.correct();
  }

  private async run(index: number, action: () => Promise<unknown>): Promise<boolean> {
    this.set(index, 'active');
    try {
      await action();
      this.set(index, 'done');
      return true;
    } catch (e) {
      this.error.set(errorMessage(e));
      this.set(index, 'failed');
      return false;
    }
  }

  private set(index: number, state: StageState): void {
    this.progress.update((list) => list.map((s, i) => (i === index ? { ...s, state } : s)));
  }

  private call<T>(request: Observable<T>): Promise<T> {
    return firstValueFrom(request);
  }

  private async upload(): Promise<void> {
    if (this.modelId() === NEW) {
      const model = await this.call(this.api.post<ModelDto>('models', { name: this.newName().trim(), description: null, taskType: this.taskType() }));
      const version = this.version();
      this.models.data.update((page) => page && { ...page, items: [...page.items, model] });
      this.modelId.set(model.id);
      this.version.set(version);
    }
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
