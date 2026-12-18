import { ChangeDetectionStrategy, Component, computed, inject } from '@angular/core';
import { RouterLink } from '@angular/router';
import { AuthService } from '../../core/auth.service';
import { TranslatePipe } from '../../core/preferences.service';
import { Icon } from '../../shared/icons';
import { PageHeader } from '../../shared/ui';

interface Task { title: string; icon: string; link: string; permission: string; steps: string[] }

const TASKS: Task[] = [
  { title: 'Add an AI Model', icon: 'package', link: '/models/upload', permission: 'models.manage', steps: ['Open Model Packaging and drop the model file (ONNX or TensorFlow Lite).', 'Enter the version and choose the device types. Add the training statistics to get drift detection.', 'The platform checks the file, builds the package, signs it and verifies the signature.', 'Choose Release for Deployment. Only released versions can be sent to devices.'] },
  { title: 'Add a Device', icon: 'cpu', link: '/devices/add', permission: 'devices.manage', steps: ['Open Add Device, enter its address and choose the model it should run.', 'Copy the agent package and the start file to the device, and run the start file there.', 'The device appears in the Device Fleet, and its first deployment is prepared.'] },
  { title: 'Deploy a Model', icon: 'rocket', link: '/deployments/new', permission: 'deployments.manage', steps: ['Choose Create Deployment, then the model version and the device groups.', 'The platform checks whether every device can run the model.', 'Review the safety settings and ask for approval. A second person is notified.', 'After the approval, start it. 10% of the devices update first. The others follow only when those stay healthy.'] },
  { title: 'Approve a Deployment', icon: 'check-square', link: '/approvals', permission: 'deployments.approve', steps: ['Open Approvals. Each request shows the model, the number of devices and the safety settings.', 'Choose Approve or Reject. A rejection needs a reason.', 'You cannot approve a deployment that you prepared yourself.'] },
  { title: 'When a Version Is Faulty', icon: 'undo', link: '/deployments/rollbacks', permission: 'deployments.read', steps: ['If the first devices fail the health check, the platform restores their previous version by itself, within two minutes.', 'To stop a version yourself, open the deployment and choose Roll Back.', 'Rollback History shows what went wrong and how long the recovery took.'] },
  { title: 'Review Anomalies', icon: 'eye', link: '/reviews', permission: 'reviews.manage', steps: ['Open Anomaly Review. Each row is a time in which a device reported unusual values.', 'Choose Real Fault or False Alarm.', 'Download your decisions under Reports to train the next version.'] },
  { title: 'Watch for Drift', icon: 'waves', link: '/drift', permission: 'telemetry.read', steps: ['Drift means that the sensor values no longer look like the training data.', 'Open Drift Detection. Inputs outside the expected range are at the top.', 'Check the sensor first. If it works, train a new version with recent data.'] },
  { title: 'Give a Demonstration', icon: 'sliders', link: '/demo', permission: 'devices.manage', steps: ['Open the Demo Control Center and choose one or more devices.', 'Start a situation, for example a network loss or changing inputs.', 'Watch the reaction on the page that the card names, then return everything to normal.'] },
];

const WORDS: [string, string][] = [
  ['Agent', 'The program on a device that receives models, runs them and sends results.'], ['Canary', 'The first few devices that get a new version. Their health decides about all others.'], ['Deployment', 'Sending one model version to one or more device groups.'],
  ['Drift', 'The sensor values no longer look like the training data.'], ['Inference', 'One prediction of an AI model.'], ['Latency', 'The time a device needs for one prediction.'], ['Package', 'The model, its description and its signature in one file.'], ['Rollback', 'Restoring the version that ran before.'],
];

const PROBLEMS: [string, string][] = [
  ['A page is missing', 'Your roles do not include it, or the feature is switched off. Ask an administrator.'],
  ['A device is offline', 'It keeps working and stores its results. They arrive when the connection is back.'],
  ['A deployment cannot start', 'It still needs approval, or a device cannot run the model. The deployment page shows which.'],
];

@Component({
  selector: 'app-help',
  imports: [PageHeader, RouterLink, Icon, TranslatePipe],
  template: `
    <app-page-header heading="Help" text="The main tasks for your roles, step by step." />
    <div class="grid">
      @for (t of tasks(); track t.title) {
        <section class="card"><div class="top"><span class="tile"><app-icon [name]="t.icon" [size]="18" /></span><h2>{{ t.title | tr }}</h2><a class="btn small" [routerLink]="t.link" [attr.aria-label]="('Open' | tr) + ': ' + (t.title | tr)">{{ 'Open' | tr }}<app-icon name="arrow-right" [size]="13" /></a></div><ol>@for (s of t.steps; track s) {<li>{{ s | tr }}</li>}</ol></section>
      }
      <section class="card"><h2>{{ 'Words Used Here' | tr }}</h2><dl class="facts">@for (w of words; track w[0]) {<dt>{{ w[0] | tr }}</dt><dd>{{ w[1] | tr }}</dd>}</dl></section>
      <section class="card"><h2>{{ 'If Something Does Not Work' | tr }}</h2><dl class="facts">@for (w of problems; track w[0]) {<dt>{{ w[0] | tr }}</dt><dd>{{ w[1] | tr }}</dd>}</dl></section>
    </div>
  `,
  styles: `
    .top { display: flex; align-items: center; gap: 12px; margin-bottom: 14px; }
    .top h2 { flex: 1; font-size: 15px; }
    .tile { display: grid; place-items: center; width: 38px; height: 38px; border-radius: 10px; background: var(--accent-soft); color: var(--accent); flex: none; }
    ol { margin: 0; padding-left: 20px; display: grid; gap: 8px; font-size: 13.5px; }
    ol li::marker { color: var(--accent); font-weight: 600; }
    .facts dt { max-width: 160px; font-weight: 500; color: var(--text); }
    .facts dd { color: var(--muted); }
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class Help {
  private readonly auth = inject(AuthService);
  readonly words = WORDS;
  readonly problems = PROBLEMS;
  readonly tasks = computed(() => TASKS.filter((t) => this.auth.can(t.permission)));
}
