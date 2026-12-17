import { ChangeDetectionStrategy, Component, computed, inject, input } from '@angular/core';
import { RouterLink } from '@angular/router';
import { ApiClient, Page } from '../../core/api-client';
import { CampaignDto, TargetDto } from '../../core/api.models';
import { AuthService } from '../../core/auth.service';
import { Loader } from '../../core/loader';
import { LIST_UI } from '../../shared/ui';
import { Cells, Pipeline, SplitBar } from '../../shared/widgets';
import { cellsOf, groupNames, healthyTargets, isRunning, outcome, stagesOf, took } from './stages';

const LIVE_SECONDS = 3;
const CELL_LIMIT = 200;

/** One running deployment: the stage it has reached and the state of every device. */
@Component({
  selector: 'app-live-rollout',
  imports: [LIST_UI, RouterLink, Pipeline, Cells, SplitBar],
  template: `
    @let c = deployment();
    <section class="card">
      <div class="card-head">
        <div><h2><a [routerLink]="['/deployments', c.id]">{{ c.name }}</a></h2><p class="support">{{ c.modelName }} <span class="mono">{{ c.version }}</span> → {{ groups(c) }}</p></div>
        <div class="actions"><app-badge [value]="c.status" /><a class="btn small" [routerLink]="['/deployments', c.id]">{{ 'View Details' | tr }}</a></div>
      </div>
      <app-pipeline [stages]="stages()" />
      <div class="fleet">
        <app-split-bar [segments]="parts()" />
        @if (cells().length) {<app-cells [cells]="cells()" [more]="c.targetsTotal - cells().length" />}
      </div>
      @if (c.latestHealth; as h) {<p class="support health"><app-icon name="heart-pulse" [size]="15" />{{ h.reason | as: 'plain' }}</p>}
    </section>
  `,
  styles: `
    h2 a { color: var(--text); }
    .card-head p { margin: 1px 0 0; }
    .fleet { display: grid; gap: 16px; margin-top: 20px; padding-top: 18px; border-top: 1px solid var(--line); }
    .health { display: flex; gap: 7px; align-items: center; margin: 14px 0 0; }
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class LiveRollout {
  private readonly api = inject(ApiClient);
  readonly deployment = input.required<CampaignDto>();
  readonly targets = new Loader(() => this.api.get<Page<TargetDto>>(`deployments/${this.deployment().id}/targets`, { pageSize: CELL_LIMIT })).every(LIVE_SECONDS);
  readonly stages = computed(() => stagesOf(this.deployment()));
  readonly parts = computed(() => outcome(this.deployment()));
  readonly cells = computed(() => cellsOf(this.targets.data()?.items ?? []));
  readonly groups = groupNames;

  constructor() {
    queueMicrotask(() => this.targets.load());
  }
}

@Component({
  selector: 'app-rollouts',
  imports: [LIST_UI, RouterLink, LiveRollout, Pipeline],
  template: `
    <app-page-header heading="Rollout Monitoring" text="Follow running deployments live, device by device.">
      @if (auth.can('deployments.manage')) {<a class="btn primary" routerLink="/deployments/new"><app-icon name="rocket" [size]="16" />{{ 'Create Deployment' | tr }}</a>}
    </app-page-header>
    @if (all.data()) {
      <div class="stack">
        @for (c of running(); track c.id) {
          <app-live-rollout [deployment]="c" />
        } @empty {
          <div class="card">
            <app-empty icon="radio" heading="No active deployments" text="Create a deployment to get your model running. Its progress appears here while devices update.">
              @if (auth.can('deployments.manage')) {<a class="btn primary" routerLink="/deployments/new">{{ 'Create Deployment' | tr }}</a>}
            </app-empty>
          </div>
        }
        @if (finished().length) {
          <section class="card">
            <div class="card-head"><h2>{{ 'Recently Finished' | tr }}</h2><a routerLink="/deployments">{{ 'All deployments' | tr }}</a></div>
            <div class="table-wrap"><table>
              <thead><tr><th>{{ 'Deployment' | tr }}</th><th>{{ 'Progress' | tr }}</th><th>{{ 'Result' | tr }}</th><th class="num">{{ 'Devices Updated' | tr }}</th><th class="num">{{ 'Duration' | tr }}</th><th>{{ 'Finished' | tr }}</th></tr></thead>
              <tbody>
                @for (c of finished(); track c.id) {
                  <tr><td><a [routerLink]="['/deployments', c.id]">{{ c.name }}</a><small>{{ c.modelName }} {{ c.version }}</small></td><td><app-pipeline [stages]="stages(c)" [compact]="true" /></td><td><app-badge [value]="c.status" /></td><td class="num">{{ healthy(c) + ' of ' + c.targetsTotal | tr }}</td><td class="num nowrap">{{ span(c.startedAt, c.completedAt) || '–' }}</td><td class="nowrap">{{ c.completedAt ?? c.updatedAt | as: 'ago' }}</td></tr>
                }
              </tbody>
            </table></div>
          </section>
        }
      </div>
    } @else {<div class="card"><app-state [loader]="all" [lines]="7" /></div>}
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class Rollouts {
  readonly auth = inject(AuthService);
  private readonly api = inject(ApiClient);
  readonly all = new Loader(() => this.api.get<Page<CampaignDto>>('deployments', { pageSize: 50, sort: 'startedAt:desc' })).load().every(LIVE_SECONDS);
  readonly running = computed(() => (this.all.data()?.items ?? []).filter(isRunning));
  readonly finished = computed(() => (this.all.data()?.items ?? []).filter((c) => c.startedAt && !isRunning(c)).slice(0, 8));
  readonly stages = stagesOf;
  readonly healthy = healthyTargets;
  readonly span = took;
}
