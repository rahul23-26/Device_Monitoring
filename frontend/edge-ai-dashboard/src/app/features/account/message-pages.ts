import { ChangeDetectionStrategy, Component, input } from '@angular/core';
import { RouterLink } from '@angular/router';
import { Empty } from '../../shared/ui';

@Component({
  selector: 'app-no-access',
  imports: [Empty, RouterLink],
  template: `<app-empty heading="You do not have access to this page" text="Ask an administrator for the role that includes it."><a class="btn" routerLink="/account">Show my permissions</a></app-empty>`,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class NoAccess {}

@Component({
  selector: 'app-not-found',
  imports: [Empty, RouterLink],
  template: `<app-empty heading="This page does not exist" text="The address may be wrong or the item was removed."><a class="btn" routerLink="/">Go to the dashboard</a></app-empty>`,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class NotFound {}

@Component({
  selector: 'app-unavailable',
  imports: [Empty, RouterLink],
  template: `<app-empty heading="The platform is not available right now" text="You are still signed in. Wait a moment, then try again."><a class="btn primary" [routerLink]="returnUrl() || '/'">Try again</a></app-empty>`,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class Unavailable {
  readonly returnUrl = input<string>();
}
