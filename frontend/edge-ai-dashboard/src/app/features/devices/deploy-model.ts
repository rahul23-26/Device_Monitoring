import { ChangeDetectionStrategy, Component, computed, inject, input, linkedSignal, output, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { Router } from '@angular/router';
import { ApiClient, errorMessage } from '../../core/api-client';
import { DeviceDetailDto } from '../../core/api.models';
import { Loader } from '../../core/loader';
import { TranslatePipe } from '../../core/preferences.service';
import { Dialog } from '../../shared/dialogs';
import { Icon } from '../../shared/icons';
import { State } from '../../shared/ui';
import { releasedVersions } from '../deployments/released-versions';
import { Onboarding, sensorSourceFor } from './onboarding';

/** Sends one model to one device. Prepares the deployment and opens it; approval and start happen there. */
@Component({
  selector: 'app-deploy-model',
  imports: [Dialog, State, Icon, FormsModule, TranslatePipe],
  template: `
    <app-dialog [heading]="'Deploy Model to ' + device().name" (closed)="closed.emit()">
      @if (released.data()) {
        <form (ngSubmit)="send()">
          @if (error()) {<div class="form-error" role="alert"><app-icon name="alert-circle" />{{ error() }}</div>}
          @if (versions().length) {
            <p class="muted">{{ 'Only this device receives the model. Nothing is sent before you start the deployment on the next page.' | tr }}</p>
            <label class="field"><span>{{ 'Model' | tr }}</span><select name="version" [(ngModel)]="versionId">@for (v of versions(); track v.id) {<option [value]="v.id">{{ v.modelName }} {{ v.version }}{{ v.id === device().currentModelVersionId ? ' (' + ('running now' | tr) + ')' : '' }}</option>}</select></label>
            @if (mismatch()) {<p class="tipbox"><app-icon name="warning" [size]="17" /><span>{{ 'This model does not match the sensor data of the device, so its results will have no meaning. Change the sensor source under Configure first, then restart the agent.' | tr }}</span></p>}
            <p class="support">{{ 'The anomaly threshold of this device stays at' | tr }} {{ device().configuration.anomalyThreshold }}. {{ 'You can change it under Configure.' | tr }}</p>
          } @else {<p>{{ 'No released model fits this device type. Release one in the Model Registry first.' | tr }}</p>}
          <footer><button type="button" class="btn" (click)="closed.emit()">{{ 'Cancel' | tr }}</button><button class="btn primary" [disabled]="busy() || !version()">@if (busy()) {<app-icon name="loader" [spin]="true" [size]="15" />}{{ (busy() ? 'Preparing…' : 'Prepare Deployment') | tr }}</button></footer>
        </form>
      } @else {<div class="body"><app-state [loader]="released" [lines]="3" /></div>}
    </app-dialog>
  `,
  styles: `
    .tipbox { display: flex; gap: 10px; align-items: flex-start; margin: 0 0 14px; padding: 12px 14px; border-radius: 10px; background: var(--warning-soft); font-size: 13.5px; }
    .tipbox app-icon { margin-top: 2px; color: var(--warning); }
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
