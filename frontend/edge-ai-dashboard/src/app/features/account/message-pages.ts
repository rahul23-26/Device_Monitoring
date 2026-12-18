import { ChangeDetectionStrategy, Component, input } from '@angular/core';
import { RouterLink } from '@angular/router';
import { TranslatePipe } from '../../core/preferences.service';
import { Empty } from '../../shared/ui';

@Component({
  selector: 'app-no-access',
  imports: [Empty, RouterLink, TranslatePipe],
  template: `<div class="card"><app-empty icon="lock" heading="You do not have access to this page" text="Your role does not include it. Ask an administrator if you need it."><a class="btn" routerLink="/account">{{ 'Show What I Can Do' | tr }}</a></app-empty></div>`,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class NoAccess {}

@Component({
  selector: 'app-not-found',
  imports: [Empty, RouterLink, TranslatePipe],
  template: `<div class="card"><app-empty icon="search" heading="This page does not exist" text="The address may be wrong, or the item was removed."><a class="btn primary" routerLink="/">{{ 'Go to the Overview' | tr }}</a></app-empty></div>`,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class NotFound {}

@Component({
  selector: 'app-unavailable',
  imports: [Empty, RouterLink, TranslatePipe],
  template: `<div class="card"><app-empty icon="cloud" heading="The platform cannot be reached" text="You are still signed in and your devices keep working. Wait a moment, then try again."><a class="btn primary" [routerLink]="returnUrl() || '/'">{{ 'Try Again' | tr }}</a></app-empty></div>`,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class Unavailable {
  readonly returnUrl = input<string>();
}
