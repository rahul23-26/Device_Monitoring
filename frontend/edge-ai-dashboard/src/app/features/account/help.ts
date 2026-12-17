import { ChangeDetectionStrategy, Component, computed, inject } from '@angular/core';
import { RouterLink } from '@angular/router';
import { AuthService } from '../../core/auth.service';
import { PageHeader } from '../../shared/ui';

interface Task { title: string; link: string; permission: string; steps: string[] }

const TASKS: Task[] = [
  { title: 'Publish a model', link: '/models/upload', permission: 'models.manage', steps: ['Open Upload and package. Choose the ONNX or TFLite file and the file with the training statistics.', 'The platform checks the file, builds the package, signs it and verifies the signature.', 'Open the version and choose Test version to measure its quality.', 'Choose Release. Only released versions can be sent to devices.'] },
  { title: 'Add a device', link: '/devices/add', permission: 'devices.manage', steps: ['Open Add device, enter its address and choose the model it should run.', 'Copy the agent package and the start file to the device and run the start file there. A device cannot be added from here alone: the agent registers it.', 'The page shows when the device has registered and prepares the rollout of the model.'] },
  { title: 'Roll out a version', link: '/deployments/new', permission: 'deployments.manage', steps: ['Open Campaigns and choose New campaign. Select the version, the device groups and the health limits.', 'Choose Check devices. The platform lists devices that cannot run the version.', 'Choose Ask for approval. A second person receives a notification.', 'After the approval choose Start. 10% of the devices get the version first; all others follow when those stay healthy.'] },
  { title: 'Approve a rollout', link: '/approvals', permission: 'deployments.approve', steps: ['Open Approvals. Each request shows the version, the number of devices and the safety settings.', 'Open the rollout for details, then choose Approve or Reject. A rejection needs a reason.', 'You cannot approve a rollout you prepared yourself.'] },
  { title: 'When a version is faulty', link: '/deployments/rollbacks', permission: 'deployments.read', steps: ['If the first devices miss the health limits, the platform restores their previous version by itself, within two minutes.', 'To stop a version yourself, open the rollout and choose Roll back.', 'Rollback history shows the cause and the duration of each rollback.'] },
  { title: 'Judge anomalies', link: '/reviews', permission: 'reviews.manage', steps: ['Open Anomaly review. Each row is a period in which a device reported anomalies.', 'Choose Real fault or False alarm. The table at the top shows how often each version was right.', 'Download the verdicts under Reports to train the next version.'] },
  { title: 'Watch for drift', link: '/drift', permission: 'telemetry.read', steps: ['Drift means that the sensor data no longer looks like the training data.', 'Open Drift monitoring and look for inputs marked Warning or Critical.', 'Check the sensor first. If it works, train a new version with recent data.'] },
];

const WORDS: [string, string][] = [
  ['Agent', 'The program on a device that receives packages, runs the model and sends results.'], ['Campaign', 'One rollout of one version to one or more device groups.'], ['Canary', 'The first devices that get a new version. Their health decides about all others.'],
  ['Device class', 'Hardware type of a device. It decides which model formats the device can run.'], ['Drift', 'Distance between current sensor data and training data.'], ['Package', 'Model, settings and checksums in one signed file.'],
];

@Component({
  selector: 'app-help',
  imports: [PageHeader, RouterLink],
  template: `
    <app-page-header heading="Help" text="The main tasks for your roles, step by step." />
    <div class="grid">
      @for (t of tasks(); track t.title) {
        <section class="card"><h2>{{ t.title }}</h2><ol>@for (s of t.steps; track s) {<li>{{ s }}</li>}</ol><a class="btn small" [routerLink]="t.link">Open page</a></section>
      }
      <section class="card"><h2>Words used here</h2><dl class="facts">@for (w of words; track w[0]) {<dt>{{ w[0] }}</dt><dd>{{ w[1] }}</dd>}</dl></section>
      <section class="card"><h2>If something does not work</h2><dl class="facts">
        <dt>A page is missing</dt><dd>Your roles do not include it, or the function is switched off. Ask an administrator.</dd>
        <dt>A device is offline</dt><dd>It keeps working and stores its results. They arrive when the connection is back.</dd>
        <dt>Start is refused</dt><dd>The rollout still needs approval, or a device cannot run the version. The rollout page shows which.</dd>
      </dl></section>
    </div>
  `,
  styles: `ol { margin: 0 0 12px; padding-left: 20px; display: grid; gap: 6px; }`,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class Help {
  private readonly auth = inject(AuthService);
  readonly words = WORDS;
  readonly tasks = computed(() => TASKS.filter((t) => this.auth.can(t.permission)));
}
