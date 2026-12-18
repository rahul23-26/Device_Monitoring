import { ChangeDetectionStrategy, Component, computed, effect, inject, input, linkedSignal, signal, untracked } from '@angular/core';
import { JsonPipe } from '@angular/common';
import { RouterLink } from '@angular/router';
import { Observable } from 'rxjs';
import { ApiClient } from '../../core/api-client';
import { CompatibilityDto, ModelDto, ModelVersionDto, ModelVersionStatus, VerificationResultDto } from '../../core/api.models';
import { AuthService } from '../../core/auth.service';
import { shortClass } from '../../core/device-classes.service';
import { save } from '../../core/download';
import { Features } from '../../core/features.service';
import { AsPipe } from '../../core/format';
import { Loader } from '../../core/loader';
import { TranslatePipe } from '../../core/preferences.service';
import { Dialog, Feedback } from '../../shared/dialogs';
import { Documents } from '../../shared/documents';
import { Icon } from '../../shared/icons';
import { Hint } from '../../shared/tip';
import { Badge, Empty, PageHeader, State } from '../../shared/ui';
import { Pipeline, Stage } from '../../shared/widgets';
import { Crumbs } from '../../layout/crumbs.service';
import { ModelInspection } from '../registry/model-inspection';
import { Evaluations } from './evaluations';
import { taskOf } from './model-list';
import { proofs } from './proofs';

const LIFECYCLE: ModelVersionStatus[] = ['Uploaded', 'Packaged', 'Signed', 'Verified', 'Released'];

/** What the version needs next, as a title and one sentence. */
const NEXT: Record<ModelVersionStatus, [string, string]> = {
  Uploaded: ['Build the package', 'The file was checked. Package it so that it can be signed.'],
  Packaged: ['Sign the package', 'Devices install only models with a valid signature.'],
  Signed: ['Verify the signature', 'Check the package the way a device does it.'],
  Verified: ['Release the version', 'The signature is valid. Release it to make it available for deployments.'],
  Released: ['Ready to deploy', 'This version is signed, verified and released.'],
  Deprecated: ['Retired', 'No new deployment can use this version. Devices that run it keep running it.'],
  Revoked: ['Withdrawn', 'Devices refuse this version. Choose another one.'],
};

@Component({
  selector: 'app-model-detail',
  imports: [PageHeader, State, Empty, Badge, Dialog, Pipeline, Icon, Hint, RouterLink, JsonPipe, AsPipe, TranslatePipe, Evaluations, Documents, ModelInspection],
  template: `
    @if (model.data(); as m) {
      <app-page-header [heading]="m.name" [text]="m.description ?? ''">
        <span beside class="chip"><app-icon [name]="task(m.taskType).icon" [size]="14" />{{ task(m.taskType).label | tr }}</span>
        @if (m.status === 'Archived') {<app-badge beside value="Archived" />}
        @if (auth.can('models.manage')) {
          <button type="button" class="btn" (click)="archive(m)"><app-icon name="archive" [size]="15" />{{ (m.status === 'Active' ? 'Archive Model' : 'Restore Model') | tr }}</button>
          <a class="btn primary" routerLink="/models/upload" [queryParams]="{ model: m.id }"><app-icon name="upload" [size]="16" />{{ 'Upload New Version' | tr }}</a>
        }
      </app-page-header>
    }
    @if (versions.data(); as list) {
      @if (list.length) {
        <div class="layout">
          <section class="card versions">
            <h2>{{ 'Versions' | tr }}</h2>
            <ul>
              @for (v of list; track v.id) {
                <li><button type="button" [class.on]="v.id === selected()?.id" [attr.aria-current]="v.id === selected()?.id" (click)="choice.set(v.id)"><span><span class="ver">{{ v.version }}</span><small>{{ v.createdAt | as: 'ago' }}</small></span><app-badge [value]="v.status" /></button></li>
              }
            </ul>
          </section>
          @if (selected(); as v) {
            <div class="stack">
              <section class="card">
                <div class="card-head"><h2>{{ 'Version' | tr }} <span class="mono">{{ v.version }}</span></h2><app-badge [value]="v.status" /></div>
                <app-pipeline [stages]="lifecycle(v)" />
                <div class="step">
                  <div><strong>{{ next(v)[0] | tr }}</strong><p class="muted">{{ next(v)[1] | tr }}</p></div>
                  <div class="actions">
                    @if (v.status === 'Uploaded' && auth.can('models.manage')) {<button type="button" class="btn primary" [disabled]="busy()" (click)="act(v, 'package', 'Package built')"><app-icon name="package" [size]="16" />{{ 'Build Package' | tr }}</button>}
                    @if (v.status === 'Packaged' && auth.can('models.sign')) {<button type="button" class="btn primary" [disabled]="busy()" (click)="sign(v)"><app-icon name="shield" [size]="16" />{{ 'Sign Package' | tr }}</button>}
                    @if (v.latestSignature && v.status !== 'Revoked') {<button type="button" class="btn" [class.primary]="v.status === 'Signed'" [disabled]="busy()" (click)="verify(v)"><app-icon name="scan" [size]="16" />{{ 'Verify Signature' | tr }}</button>}
                    @if (v.status === 'Verified' && auth.can('models.manage')) {<button type="button" class="btn primary" [disabled]="busy()" (click)="release(v)"><app-icon name="check-circle" [size]="16" />{{ 'Release' | tr }}</button>}
                    @if (v.status === 'Released' && auth.can('deployments.manage')) {<a class="btn primary" routerLink="/deployments/new" [queryParams]="{ version: v.id }"><app-icon name="rocket" [size]="16" />{{ 'Deploy Model' | tr }}</a>}
                  </div>
                </div>
              </section>
              <div class="grid">
                <section class="card">
                  <h2>{{ 'About This Version' | tr }}</h2>
                  <dl class="facts">
                    <dt>{{ 'Format' | tr }}</dt><dd>{{ v.format | as: 'label' }}, {{ v.fileSizeBytes | as: 'bytes' }}</dd>
                    <dt>{{ 'Signature' | tr }}</dt><dd>@if (v.latestSignature; as s) {<app-badge [value]="s.verificationStatus" [text]="s.verificationStatus === 'Verified' ? 'Signed and verified' : s.verificationStatus === 'Failed' ? 'Signature invalid' : 'Signed, not verified'" />} @else {<app-badge value="Pending" text="Not signed" />}</dd>
                    <dt>{{ 'Drift detection' | tr }}</dt><dd>{{ (v.hasBaselineStats ? 'Available' : 'Not available, training statistics are missing') | tr }}</dd>
                    <dt>{{ 'Uploaded' | tr }}</dt><dd>{{ v.createdAt | as: 'date' }}</dd>
                    @if (v.releasedAt) {<dt>{{ 'Released' | tr }}</dt><dd>{{ v.releasedAt | as: 'date' }}</dd>}
                    @if (v.releaseNotes) {<dt>{{ 'What changed' | tr }}</dt><dd>{{ v.releaseNotes }}</dd>}
                  </dl>
                </section>
                <section class="card">
                  <h2>{{ 'Compatible Devices' | tr }}</h2>
                  @if (compatibility.data(); as c) {
                    <ul class="fits">
                      @for (d of c.deviceClasses; track d.id) {
                        <li [class.no]="!d.isCompatible"><app-icon [name]="d.isCompatible ? 'check-circle' : 'x-circle'" /><span><strong>{{ short(d.name) }}</strong><small>{{ (d.isCompatible ? d.deviceCount + (d.deviceCount === 1 ? ' device can run it' : ' devices can run it') : d.reason || 'Not supported') | tr }}</small></span></li>
                      }
                    </ul>
                    @for (g of c.groups; track g.id) {<p class="support group">{{ 'Group' | tr }} {{ g.name }}: {{ g.compatibleDeviceCount + ' of ' + g.deviceCount + ' devices can run it' | tr }}</p>}
                  } @else {<app-state [loader]="compatibility" [lines]="3" />}
                </section>
              </div>
              <app-model-inspection [modelId]="id()" [versionId]="v.id" />
              <section class="card">
                <details>
                  <summary>{{ 'Technical details' | tr }}</summary>
                  <dl class="facts technical">
                    <dt>{{ 'File name' | tr }}</dt><dd>{{ v.originalFileName }}</dd>
                    <dt>{{ 'Checksum' | tr }} <app-hint text="SHA-256 fingerprint of the model file. Any change to the file changes it." /></dt><dd class="mono">{{ v.checksumSha256 }}</dd>
                    <dt>{{ 'Inputs' | tr }}</dt><dd>@for (t of v.inputs; track t.name) {<div class="mono">{{ t.name }}: {{ t.dtype }} [{{ t.shape.join(', ') }}]</div>}</dd>
                    <dt>{{ 'Outputs' | tr }}</dt><dd>@for (t of v.outputs; track t.name) {<div class="mono">{{ t.name }}: {{ t.dtype }} [{{ t.shape.join(', ') }}]</div>}</dd>
                    @if (v.currentPackage; as p) {<dt>{{ 'Package' | tr }}</dt><dd>{{ p.sizeBytes | as: 'bytes' }}, <span class="mono">{{ p.packageSha256 }}</span></dd>}
                    @if (v.latestSignature; as s) {<dt>{{ 'Signing key' | tr }}</dt><dd>{{ s.algorithm }}, <span class="mono">{{ s.keyId }}</span>, {{ s.signedAt | as: 'date' }}</dd>}
                  </dl>
                  <div class="actions tools">
                    @if (v.currentPackage) {<button type="button" class="btn small" (click)="download(v)"><app-icon name="download" [size]="14" />{{ 'Download Package' | tr }}</button><button type="button" class="btn small" (click)="showManifest(v)"><app-icon name="file-text" [size]="14" />{{ 'Show Package Description' | tr }}</button>}
                    @if (v.status === 'Released' && auth.can('models.manage')) {<button type="button" class="btn small" [disabled]="busy()" (click)="deprecate(v)">{{ 'Retire Version' | tr }}</button>}
                    @if (revocable(v) && auth.can('models.sign')) {<button type="button" class="btn small danger-quiet" [disabled]="busy()" (click)="revoke(v)">{{ 'Withdraw Version' | tr }}</button>}
                  </div>
                </details>
              </section>
            </div>
          }
        </div>
      } @else {
        <div class="card"><app-empty icon="upload" heading="No versions yet" text="Upload the first version of this model.">
          @if (auth.can('models.manage')) {<a class="btn primary" routerLink="/models/upload" [queryParams]="{ model: id() }">{{ 'Upload Version' | tr }}</a>}
        </app-empty></div>
      }
    } @else {
      <div class="card"><app-state [loader]="versions" /></div>
    }
    @if (model.data(); as m) {
      <div class="stack gap">
        @if (features.on('model_evaluation')) {<app-evaluations [modelId]="m.id" [version]="selected()" [manage]="auth.can('models.manage')" />}
        @if (features.on('documents')) {<app-documents entityType="Model" [entityId]="m.id" [manage]="auth.can('models.manage')" />}
      </div>
    }
    @if (manifest()) {
      <app-dialog heading="Package Description" [wide]="true" (closed)="manifest.set(null)"><div class="body"><p class="muted">{{ 'This is what a device checks before it installs the model.' | tr }}</p><pre>{{ manifest() | json }}</pre></div></app-dialog>
    }
    @if (checks(); as r) {
      <app-dialog [heading]="r.isValid ? 'The Signature Is Valid' : 'The Signature Is Not Valid'" (closed)="checks.set(null)">
        <div class="body">
          <p class="muted">{{ (r.isValid ? 'The model comes from your organisation and was not changed.' : 'Do not deploy this version. Build and sign the package again.') | tr }}</p>
          @for (c of proofs(r.checks); track c.text) {
            <div class="check"><app-badge [value]="c.passed ? 'Pass' : 'Fail'" /><span>{{ c.text | tr }}@if (c.detail) {<small class="muted">{{ c.detail }}</small>}</span></div>
          }
          <details class="raw"><summary>{{ 'Technical Details' | tr }}</summary><ul>@for (c of r.checks; track c.name) {<li><span class="mono">{{ c.name }}</span> {{ c.detail }}</li>}</ul></details>
        </div>
      </app-dialog>
    }
  `,
  styles: `
    .layout { display: grid; grid-template-columns: 268px minmax(0, 1fr); gap: 18px; align-items: start; }
    .versions { position: sticky; top: 76px; padding: 16px 10px 10px; }
    .versions h2 { margin: 0 8px 10px; }
    .versions ul { list-style: none; margin: 0; padding: 0; display: grid; gap: 2px; max-height: 60vh; overflow: auto; }
    .versions button { display: flex; justify-content: space-between; align-items: center; gap: 8px; width: 100%; padding: 9px 8px; border: 0; border-radius: 9px; background: none; color: var(--text); font: inherit; text-align: left; cursor: pointer; transition: background .14s; }
    .versions button:hover { background: var(--sunken); }
    .versions button.on { background: var(--accent-soft); }
    .versions button.on .ver { background: var(--surface); }
    .versions small { display: block; color: var(--muted); margin-top: 4px; }
    .step { display: flex; justify-content: space-between; align-items: center; gap: 14px 24px; flex-wrap: wrap; margin-top: 20px; padding-top: 18px; border-top: 1px solid var(--line); }
    .step p { margin: 2px 0 0; }
    .fits { list-style: none; margin: 0 0 14px; padding: 0; display: grid; gap: 12px; }
    .fits li { display: flex; gap: 11px; align-items: flex-start; }
    .fits app-icon { color: var(--fill-good); margin-top: 2px; }
    .fits .no app-icon { color: var(--fill-neutral); }
    .fits small { display: block; color: var(--muted); }
    .group { margin: 0; }
    .technical { margin: 12px 0 18px; }
    .gap { margin-top: 18px; }
    @media (max-width: 1000px) { .layout { grid-template-columns: minmax(0, 1fr); } .versions { position: static; } }
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class ModelDetail {
  readonly auth = inject(AuthService);
  readonly features = inject(Features);
  private readonly api = inject(ApiClient);
  private readonly feedback = inject(Feedback);
  private readonly crumbs = inject(Crumbs);
  readonly id = input.required<string>();
  readonly version = input<string>();
  readonly task = taskOf;
  readonly short = shortClass;
  readonly model = new Loader(() => this.api.get<ModelDto>(`models/${this.id()}`));
  readonly versions = new Loader(() => this.api.get<ModelVersionDto[]>(`models/${this.id()}/versions`));
  readonly compatibility = new Loader(() => this.api.get<CompatibilityDto>(`models/${this.id()}/versions/${this.selected()!.id}/compatibility`));
  readonly choice = linkedSignal(() => this.version() ?? '');
  readonly selected = computed(() => this.versions.data()?.find((v) => v.id === this.choice()) ?? this.versions.data()?.[0]);
  readonly busy = signal(false);
  readonly manifest = signal<unknown>(null);
  readonly checks = signal<VerificationResultDto | null>(null);
  readonly proofs = proofs;

  constructor() {
    effect(() => this.crumbs.set(this.model.data()?.name));
    effect(() => {
      this.id();
      untracked(() => this.reload());
    });
    effect(() => {
      if (this.selected()) {
        untracked(() => this.compatibility.load());
      }
    });
  }

  next = (v: ModelVersionDto): [string, string] => NEXT[v.status];

  lifecycle(v: ModelVersionDto): Stage[] {
    const at = LIFECYCLE.indexOf(v.status);
    const retired = v.status === 'Deprecated' || v.status === 'Revoked';
    const stages = LIFECYCLE.map<Stage>((name, i) => ({ name, state: retired || i <= at ? 'done' : 'waiting' }));
    return retired ? [...stages, { name: v.status === 'Revoked' ? 'Withdrawn' : 'Retired', state: v.status === 'Revoked' ? 'failed' : 'paused' }] : stages;
  }

  revocable(v: ModelVersionDto): boolean {
    return ['Signed', 'Verified', 'Released', 'Deprecated'].includes(v.status);
  }

  act(v: ModelVersionDto, action: string, message: string, body: unknown = {}): void {
    this.run(this.api.post(`models/${this.id()}/versions/${v.id}/${action}`, body), message);
  }

  async sign(v: ModelVersionDto): Promise<void> {
    if ((await this.feedback.confirm({ title: `Sign Version ${v.version}`, text: 'Devices install only signed models. Your name is recorded with the signature.', confirm: 'Sign Package' })) !== null) {
      this.run(this.api.post(`models/${this.id()}/sign`, { versionId: v.id }), 'Package signed');
    }
  }

  async release(v: ModelVersionDto): Promise<void> {
    if ((await this.feedback.confirm({ title: `Release Version ${v.version}`, text: 'After the release this version can be deployed to devices.', confirm: 'Release' })) !== null) {
      this.act(v, 'release', 'Version released. It can be deployed now.');
    }
  }

  async deprecate(v: ModelVersionDto): Promise<void> {
    if ((await this.feedback.confirm({ title: `Retire Version ${v.version}`, text: 'No new deployment can use it. Devices that run it keep running it.', confirm: 'Retire Version' })) !== null) {
      this.act(v, 'deprecate', 'Version retired');
    }
  }

  async revoke(v: ModelVersionDto): Promise<void> {
    const reason = await this.feedback.confirm({ title: `Withdraw Version ${v.version}`, text: 'Devices refuse this version from now on. This cannot be undone.', confirm: 'Withdraw Version', danger: true, reason: 'Reason', type: v.version });
    if (reason !== null) {
      this.act(v, 'revoke', 'Version withdrawn', { reason });
    }
  }

  async archive(m: ModelDto): Promise<void> {
    const status = m.status === 'Active' ? 'Archived' : 'Active';
    if (status === 'Active' || (await this.feedback.confirm({ title: `Archive ${m.name}`, text: 'The model can no longer be chosen for uploads and deployments. Its versions and history stay.', confirm: 'Archive Model' })) !== null) {
      this.run(this.api.put(`models/${m.id}`, { description: m.description ?? null, status }), status === 'Active' ? 'Model restored' : 'Model archived');
    }
  }

  verify(v: ModelVersionDto): void {
    this.api.post<VerificationResultDto>(`models/${this.id()}/verify`, { versionId: v.id }).subscribe({
      next: (r) => {
        this.checks.set(r);
        this.reload();
      },
      error: (e) => this.feedback.failed(e),
    });
  }

  showManifest(v: ModelVersionDto): void {
    this.api.get<unknown>(`models/${this.id()}/versions/${v.id}/manifest`).subscribe({ next: (m) => this.manifest.set(m), error: (e) => this.feedback.failed(e) });
  }

  download(v: ModelVersionDto): void {
    this.api.download(`models/${this.id()}/versions/${v.id}/download/content`).subscribe({ next: (blob) => save(blob, `${v.modelName}-${v.version}.edgepkg`), error: (e) => this.feedback.failed(e) });
  }

  private reload(): void {
    this.model.load();
    this.versions.load();
  }

  private run(request: Observable<unknown>, message: string): void {
    this.busy.set(true);
    request.subscribe({
      next: () => {
        this.busy.set(false);
        this.feedback.done(message);
        this.reload();
      },
      error: (e) => {
        this.busy.set(false);
        this.feedback.failed(e);
      },
    });
  }
}
