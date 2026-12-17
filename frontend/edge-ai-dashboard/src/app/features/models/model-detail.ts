import { ChangeDetectionStrategy, Component, computed, effect, inject, input, linkedSignal, signal, untracked } from '@angular/core';
import { JsonPipe } from '@angular/common';
import { RouterLink } from '@angular/router';
import { Observable } from 'rxjs';
import { ApiClient } from '../../core/api-client';
import { CompatibilityDto, ModelDto, ModelVersionDto, ModelVersionStatus, VerificationResultDto } from '../../core/api.models';
import { AuthService } from '../../core/auth.service';
import { save } from '../../core/download';
import { Features } from '../../core/features.service';
import { AsPipe } from '../../core/format';
import { Loader } from '../../core/loader';
import { Dialog, Feedback } from '../../shared/dialogs';
import { Documents } from '../../shared/documents';
import { Badge, Empty, PageHeader, State } from '../../shared/ui';
import { Evaluations } from './evaluations';
import { Crumbs } from '../../layout/crumbs.service';

const LIFECYCLE: ModelVersionStatus[] = ['Uploaded', 'Packaged', 'Signed', 'Verified', 'Released'];

@Component({
  selector: 'app-model-detail',
  imports: [PageHeader, State, Empty, Badge, Dialog, RouterLink, JsonPipe, AsPipe, Evaluations, Documents],
  template: `
    @if (model.data(); as m) {
      <app-page-header [heading]="m.name" [text]="m.description ?? ''">
        @if (auth.can('models.manage')) {
          <button type="button" class="btn" (click)="archive(m)">{{ m.status === 'Active' ? 'Archive model' : 'Restore model' }}</button>
          <a class="btn primary" routerLink="/models/upload" [queryParams]="{ model: m.id }">Upload version</a>
        }
      </app-page-header>
    }
    @if (versions.data(); as list) {
      @if (list.length) {
        <div class="split">
          <section class="card">
            <h2>Versions</h2>
            <div class="table-wrap">
              <table>
                <thead><tr><th>Version</th><th>Status</th><th>Format</th><th class="num">Size</th><th>Signature</th><th>Uploaded</th></tr></thead>
                <tbody>
                  @for (v of list; track v.id) {
                    <tr [class.chosen]="v.id === selected()?.id">
                      <td><button type="button" class="btn link" (click)="choice.set(v.id)">{{ v.version }}</button></td>
                      <td><app-badge [value]="v.status" /></td><td>{{ v.format }}</td><td class="num">{{ v.fileSizeBytes | as: 'bytes' }}</td>
                      <td>@if (v.latestSignature) {<app-badge [value]="v.latestSignature.verificationStatus" />} @else {–}</td><td>{{ v.createdAt | as: 'ago' }}</td>
                    </tr>
                  }
                </tbody>
              </table>
            </div>
          </section>
          @if (selected(); as v) {
            <section class="card">
              <div class="card-head"><h2>Version {{ v.version }}</h2><app-badge [value]="v.status" /></div>
              <ol class="path">
                @for (s of lifecycle; track s) {
                  <li [class.done]="reached(v, $index)">{{ s }}</li>
                }
              </ol>
              <div class="actions">
                @if (v.status === 'Uploaded' && auth.can('models.manage')) {<button type="button" class="btn primary" [disabled]="busy()" (click)="act(v, 'package', 'Package built')">Build package</button>}
                @if (v.status === 'Packaged' && auth.can('models.sign')) {<button type="button" class="btn primary" [disabled]="busy()" (click)="sign(v)">Sign package</button>}
                @if (v.latestSignature && v.status !== 'Revoked') {<button type="button" class="btn" [class.primary]="v.status === 'Signed'" [disabled]="busy()" (click)="verify(v)">Verify signature</button>}
                @if (v.status === 'Verified' && auth.can('models.manage')) {<button type="button" class="btn primary" [disabled]="busy()" (click)="release(v)">Release</button>}
                @if (v.status === 'Released' && auth.can('deployments.manage')) {<a class="btn primary" routerLink="/deployments/new" [queryParams]="{ version: v.id }">Deploy</a>}
                @if (v.status === 'Released' && auth.can('models.manage')) {<button type="button" class="btn" [disabled]="busy()" (click)="deprecate(v)">Deprecate</button>}
                @if (v.currentPackage) {<button type="button" class="btn" (click)="download(v)">Download package</button><button type="button" class="btn" (click)="showManifest(v)">Manifest</button>}
                @if (revocable(v) && auth.can('models.sign')) {<button type="button" class="btn danger" [disabled]="busy()" (click)="revoke(v)">Revoke</button>}
              </div>
              <dl class="facts">
                <dt>File</dt><dd>{{ v.originalFileName }}</dd>
                <dt>Checksum</dt><dd class="mono">{{ v.checksumSha256 }}</dd>
                <dt>Inputs</dt><dd>@for (t of v.inputs; track t.name) {<div class="mono">{{ t.name }}: {{ t.dtype }} [{{ t.shape.join(', ') }}]</div>}</dd>
                <dt>Outputs</dt><dd>@for (t of v.outputs; track t.name) {<div class="mono">{{ t.name }}: {{ t.dtype }} [{{ t.shape.join(', ') }}]</div>}</dd>
                <dt>Drift baseline</dt><dd>{{ v.hasBaselineStats ? 'Available' : 'Missing, drift is not monitored' }}</dd>
                @if (v.currentPackage; as p) {<dt>Package</dt><dd>{{ p.sizeBytes | as: 'bytes' }}, <span class="mono">{{ p.packageSha256 }}</span></dd>}
                @if (v.latestSignature; as s) {<dt>Signed</dt><dd>{{ s.signedAt | as: 'date' }}, {{ s.algorithm }}, key {{ s.keyId }}</dd>}
                @if (v.releaseNotes) {<dt>Notes</dt><dd>{{ v.releaseNotes }}</dd>}
              </dl>
              @if (compatibility.data(); as c) {
                <h3 class="gap">Where it can run</h3>
                @for (d of c.deviceClasses; track d.id) {
                  <div class="check"><span>{{ d.isCompatible ? '✓' : '✕' }}</span> {{ d.name }}, {{ d.deviceCount }} device(s) <span class="muted">{{ d.reason }}</span></div>
                }
                @for (g of c.groups; track g.id) {
                  <div class="muted">Group {{ g.name }}: {{ g.compatibleDeviceCount }} of {{ g.deviceCount }} devices compatible</div>
                }
              }
            </section>
          }
        </div>
      } @else {
        <div class="card"><app-empty heading="No versions yet" text="Upload the first version of this model." /></div>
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
      <app-dialog heading="Package manifest" [wide]="true" (closed)="manifest.set(null)"><div class="body"><pre>{{ manifest() | json }}</pre></div></app-dialog>
    }
    @if (checks(); as r) {
      <app-dialog [heading]="r.isValid ? 'Signature is valid' : 'Verification failed'" (closed)="checks.set(null)">
        <div class="body">
          @for (c of r.checks; track c.name) {
            <div class="check"><app-badge [value]="c.passed ? 'Pass' : 'Fail'" /><span>{{ c.name | as: 'words' }} <small class="muted">{{ c.detail }}</small></span></div>
          }
        </div>
      </app-dialog>
    }
  `,
  styles: `
    .chosen { background: var(--accent-soft); }
    .path { display: flex; list-style: none; padding: 0; margin: 0 0 14px; gap: 4px; }
    .path li { flex: 1; border-top: 4px solid var(--line); padding-top: 4px; font-size: 12px; color: var(--muted); }
    .path li.done { border-color: var(--series-1); color: var(--text); }
    .facts { margin-top: 16px; }
    .gap { margin-top: 16px; }
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class ModelDetail {
  readonly auth = inject(AuthService);
  readonly features = inject(Features);
  private readonly api = inject(ApiClient);
  private readonly feedback = inject(Feedback);
  readonly id = input.required<string>();
  readonly version = input<string>();
  readonly lifecycle = LIFECYCLE;
  readonly model = new Loader(() => this.api.get<ModelDto>(`models/${this.id()}`));
  readonly versions = new Loader(() => this.api.get<ModelVersionDto[]>(`models/${this.id()}/versions`));
  readonly compatibility = new Loader(() => this.api.get<CompatibilityDto>(`models/${this.id()}/versions/${this.selected()!.id}/compatibility`));
  readonly choice = linkedSignal(() => this.version() ?? '');
  readonly selected = computed(() => this.versions.data()?.find((v) => v.id === this.choice()) ?? this.versions.data()?.[0]);
  readonly busy = signal(false);
  readonly manifest = signal<unknown>(null);
  readonly checks = signal<VerificationResultDto | null>(null);

  private readonly crumbs = inject(Crumbs);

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

  reached(v: ModelVersionDto, index: number): boolean {
    return v.status === 'Deprecated' || LIFECYCLE.indexOf(v.status) >= index;
  }

  revocable(v: ModelVersionDto): boolean {
    return ['Signed', 'Verified', 'Released', 'Deprecated'].includes(v.status);
  }

  act(v: ModelVersionDto, action: string, message: string, body: unknown = {}): void {
    this.run(this.api.post(`models/${this.id()}/versions/${v.id}/${action}`, body), message);
  }

  async sign(v: ModelVersionDto): Promise<void> {
    if ((await this.feedback.confirm({ title: `Sign version ${v.version}`, text: 'Devices install only signed packages. Your name is recorded with the signature.', confirm: 'Sign package' })) !== null) {
      this.run(this.api.post(`models/${this.id()}/sign`, { versionId: v.id }), 'Package signed');
    }
  }

  async release(v: ModelVersionDto): Promise<void> {
    if ((await this.feedback.confirm({ title: `Release version ${v.version}`, text: 'After the release this version can be deployed to devices.', confirm: 'Release' })) !== null) {
      this.act(v, 'release', 'Version released');
    }
  }

  async deprecate(v: ModelVersionDto): Promise<void> {
    if ((await this.feedback.confirm({ title: `Deprecate version ${v.version}`, text: 'No new campaign can use it. Devices that run it keep running it.', confirm: 'Deprecate' })) !== null) {
      this.act(v, 'deprecate', 'Version deprecated');
    }
  }

  async revoke(v: ModelVersionDto): Promise<void> {
    const reason = await this.feedback.confirm({ title: `Revoke version ${v.version}`, text: 'Devices will refuse this package from now on. This cannot be undone.', confirm: 'Revoke version', danger: true, reason: 'Reason', type: v.version });
    if (reason !== null) {
      this.act(v, 'revoke', 'Version revoked', { reason });
    }
  }

  async archive(m: ModelDto): Promise<void> {
    const status = m.status === 'Active' ? 'Archived' : 'Active';
    if (status === 'Active' || (await this.feedback.confirm({ title: `Archive ${m.name}`, text: 'The model leaves the default list. Its versions and history stay.', confirm: 'Archive model' })) !== null) {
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
