import { ChangeDetectionStrategy, Component, computed, inject, input } from '@angular/core';
import { RouterLink, RouterLinkActive } from '@angular/router';
import { AuthService } from '../core/auth.service';
import { Features } from '../core/features.service';
import { TranslatePipe } from '../core/preferences.service';
import { NAVIGATION } from './navigation';

/** Tabs between a page of the menu and the pages that belong to it. */
@Component({
  selector: 'app-section-tabs',
  imports: [RouterLink, RouterLinkActive, TranslatePipe],
  template: `
    @if (items().length > 1) {
      <nav class="tabs line" [attr.aria-label]="'Pages' | tr">
        @for (i of items(); track i.link) {<a [routerLink]="i.link" routerLinkActive="active" ariaCurrentWhenActive="page" [routerLinkActiveOptions]="{ exact: true }">{{ i.tab ?? i.label | tr }}</a>}
      </nav>
    }
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class SectionTabs {
  private readonly auth = inject(AuthService);
  private readonly features = inject(Features);
  readonly of = input.required<string>();
  readonly items = computed(() =>
    NAVIGATION.flatMap((s) => s.items).filter((i) => (i.link === this.of() || i.parent === this.of()) && (!i.permission || this.auth.can(i.permission)) && (!i.feature || this.features.on(i.feature))),
  );
}
