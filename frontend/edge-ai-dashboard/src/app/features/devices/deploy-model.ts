import { ChangeDetectionStrategy, Component, computed, inject, input, linkedSignal, output, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { Router } from '@angular/router';
import { ApiClient, errorMessage } from '../../core/api-client';
import { DeviceDetailDto } from '../../core/api.models';
import { Loader } from '../../core/loader';
import { Dialog } from '../../shared/dialogs';
import { State } from '../../shared/ui';
import { releasedVersions } from '../deployments/released-versions';
import { Onboarding, sensorSourceFor } from './onboarding';

/** Sends one model to one device. Prepares the rollout and opens it; approval and start happen there. */
@Component({
  selector: 'app-deploy-model',
  imports: [Dialog, State, FormsModule],
  template: `
    <app-dialog [heading]="'Deploy model to ' + device().name" (closed)="closed.emit()">
      @if (released.data()) {
        <form (ngSubmit)="send()">
          @if (error()) {<div class="form-error" role="alert">{{ error() }}</div>}
          @if (versions().length) {
            <label class="field"><span>Model</span><select name="version" [(ngModel)]="versionId">@for (v of versions(); track v.id) {<option [value]="v.id">{{ v.modelName }} {{ v.version }}{{ v.id === device().currentModelVersionId ? ' (running now)' : '' }}</option>}</select></label>
            @if (mismatch()) {<p class="hint">This model does not match the sensor data of the device ({{ device().configuration.sensorSource }}). Its scores will have no meaning. Change the sensor source under Configure and restart the agent first.</p>}
            <p class="muted">Only this device receives the model. The rollout is prepared now; approval and start follow on its page. The anomaly threshold of the device stays at {{ device().configuration.anomalyThreshold }}; change it under Configure if the new model needs another one.</p>
          } @else {<p>No released version fits the class {{ device().deviceClassName }}. Release one in the model registry first.</p>}
          <footer><button type="button" class="btn" (click)="closed.emit()">Cancel</button><button class="btn primary" [disabled]="busy() || !version()">{{ busy() ? 'Preparing…' : 'Prepare rollout' }}</button></footer>
        </form>
      } @else {<div class="body"><app-state [loader]="released" [lines]="3" /></div>}
    </app-dialog>
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class DeployModel {
  private readonly api = inject(ApiClient);
  private readonly router = inject(Router);
  private readonly onboarding = inject(Onboarding);
  readonly device = input.required<DeviceDetailDto>();
  readonly closed = output<void>();
  readonly released = new Loader(() => releasedVersions(this.api)).load();
  readonly versions = computed(() => (this.released.data() ?? []).filter((v) => v.targetDeviceClasses.some((c) => c.id === this.device().deviceClassId)));
  readonly versionId = linkedSignal(() => this.versions()[0]?.id ?? '');
  readonly version = computed(() => this.versions().find((v) => v.id === this.versionId()) ?? null);
  readonly mismatch = computed(() => {
    const source = this.device().configuration.sensorSource;
    return !!this.version() && source !== 'mqtt' && source !== sensorSourceFor(this.version());
  });
  readonly busy = signal(false);
  readonly error = signal('');

  send(): void {
    this.busy.set(true);
    this.error.set('');
    this.onboarding.prepareRollout(this.device(), this.version()!).subscribe({
      next: (campaign) => void this.router.navigate(['/deployments', campaign.id]),
      error: (e: unknown) => {
        this.error.set(errorMessage(e));
        this.busy.set(false);
      },
    });
  }
}
