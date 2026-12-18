import { ChangeDetectionStrategy, Component, inject } from '@angular/core';
import { RouterLink } from '@angular/router';
import { CampaignDto } from '../../core/api.models';
import { AuthService } from '../../core/auth.service';
import { ListLoader } from '../../core/loader';
import { LIST_UI } from '../../shared/ui';
import { Pipeline, SplitBar } from '../../shared/widgets';
import { groupNames, healthyTargets, outcome, stagesOf } from './stages';

@Component({
  selector: 'app-campaign-list',
  imports: [LIST_UI, RouterLink, Pipeline, SplitBar],
  template: `
    <app-page-header heading="Deployment Manager" text="Send AI models to your devices in safe steps: a few devices first, then the whole fleet.">
      @if (auth.can('deployments.manage')) {
        <a class="btn primary" routerLink="/deployments/new"><app-icon name="rocket" [size]="16" />{{ 'Create Deployment' | tr }}</a>
      }
    </app-page-header>
    <section class="card">
      <app-toolbar [list]="list" placeholder="Search deployments">
        <app-filter [list]="list" name="status" label="Status" [options]="['Draft', 'Scheduled', 'Canary', 'InProgress', 'Paused', 'Successful', 'RollingBack', 'RolledBack', 'Failed', 'Cancelled']" />
      </app-toolbar>
      @if (list.data()) {
        @if (list.total() > 0) {
          <div class="table-wrap">
            <table>
              <thead><tr><th appSort="name" [list]="list">{{ 'Deployment' | tr }}</th><th>{{ 'Progress' | tr }}</th><th appSort="status" [list]="list">{{ 'Status' | tr }}</th><th>{{ 'Devices Updated' | tr }}</th><th>{{ 'Device Groups' | tr }}</th><th appSort="startedAt" [list]="list">{{ 'Started' | tr }}</th></tr></thead>
              <tbody>
                @for (c of list.items(); track c.id) {
                  <tr>
                    <td><a [routerLink]="['/deployments', c.id]">{{ c.name }}</a><small>{{ c.modelName }} {{ c.version }}</small></td>
                    <td><app-pipeline [stages]="stages(c)" [compact]="true" /></td>
                    <td><app-badge [value]="c.status" /></td>
                    <td class="devices">@if (c.targetsTotal) {<app-split-bar [segments]="parts(c)" [legend]="false" /><small>{{ healthy(c) + ' of ' + c.targetsTotal | tr }}</small>} @else {<span class="muted">{{ 'Not started' | tr }}</span>}</td>
                    <td>{{ groups(c) }}</td>
                    <td class="nowrap">@if (c.startedAt) {<span [appTip]="c.startedAt | as: 'date'">{{ c.startedAt | as: 'ago' }}</span>} @else {<span class="muted">{{ 'Created' | tr }} {{ c.createdAt | as: 'ago' }}</span>}</td>
                  </tr>
                }
              </tbody>
            </table>
          </div>
          <app-pager [list]="list" />
        } @else if (list.filtered()) {
          <app-empty icon="search" heading="No deployment matches" text="Change the search or clear the filters." />
        } @else {
          <app-empty icon="rocket" heading="No deployments yet" text="Create a deployment to get your model running on your devices.">
            @if (auth.can('deployments.manage')) {<a class="btn primary" routerLink="/deployments/new">{{ 'Create Deployment' | tr }}</a>}
          </app-empty>
        }
      } @else {
        <app-state [loader]="list" />
      }
    </section>
  `,
  styles: `.devices { min-width: 130px; } .devices small { margin-top: 5px; font-variant-numeric: tabular-nums; }`,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class CampaignList {
  readonly auth = inject(AuthService);
  readonly list = new ListLoader<CampaignDto>('deployments').load().every(5);
  readonly healthy = healthyTargets;
  readonly stages = stagesOf;
  readonly parts = outcome;
  readonly groups = groupNames;
}
