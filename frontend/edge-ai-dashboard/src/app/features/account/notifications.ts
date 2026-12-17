import { ChangeDetectionStrategy, Component, inject } from '@angular/core';
import { Router } from '@angular/router';
import { ApiClient } from '../../core/api-client';
import { NotificationDto } from '../../core/api.models';
import { ListLoader } from '../../core/loader';
import { SEVERITY_ICONS, pageOf } from '../../layout/topbar';
import { Feedback } from '../../shared/dialogs';
import { LIST_UI } from '../../shared/ui';

@Component({
  selector: 'app-notifications',
  imports: [LIST_UI],
  template: `
    <app-page-header heading="Notifications" text="What happened in your fleet, and what needs your attention.">
      <button type="button" class="btn" (click)="readAll()"><app-icon name="check" [size]="16" />{{ 'Mark All as Read' | tr }}</button>
    </app-page-header>
    <section class="card">
      <app-toolbar [list]="list"><app-filter [list]="list" name="unreadOnly" label="Show" [options]="[{ value: 'true', label: 'Unread only' }]" /></app-toolbar>
      @if (list.data()) {
        @for (n of list.items(); track n.id) {
          <article [class.unread]="!n.isRead">
            <span class="sign" [class]="n.severity.toLowerCase()"><app-icon [name]="icons[n.severity]" [size]="18" /></span>
            <div><strong>{{ n.title | as: 'plain' }}</strong>@if (!n.isRead) {<i [attr.aria-label]="'Unread' | tr"></i>}<p>{{ n.message | as: 'plain' }}</p></div>
            <time>{{ n.createdAt | as: 'ago' }}</time>
            <div class="actions">
              @if (!n.isRead) {<button type="button" class="icon-btn" [attr.aria-label]="'Mark as read' | tr" appTip="Mark as read" (click)="read(n)"><app-icon name="check" [size]="16" /></button>}
              @if (page(n)) {<button type="button" class="btn small" (click)="open(n)">{{ 'Open' | tr }}</button>}
            </div>
          </article>
        } @empty {
          <app-empty icon="bell" heading="You are up to date" text="Alerts appear here when something needs attention." />
        }
        <app-pager [list]="list" />
      } @else {
        <app-state [loader]="list" />
      }
    </section>
  `,
  styles: `
    article { display: grid; grid-template-columns: auto 1fr auto 116px; gap: 14px; padding: 13px 10px; border-top: 1px solid var(--line); align-items: start; }
    app-toolbar + article { border-top: 0; }
    article p { margin: 2px 0 0; color: var(--muted); font-size: 13px; }
    article strong { font-size: 13.5px; font-weight: 600; }
    article i { display: inline-block; width: 7px; height: 7px; border-radius: 50%; background: var(--accent); margin-left: 8px; vertical-align: middle; }
    article:not(.unread) strong { font-weight: 500; }
    time { color: var(--muted); font-size: 12.5px; white-space: nowrap; padding-top: 2px; }
    .actions { justify-content: flex-end; }
    .sign { display: grid; place-items: center; width: 34px; height: 34px; border-radius: 10px; background: var(--accent-soft); color: var(--accent); }
    .sign.warning { background: var(--warning-soft); color: var(--warning); }
    .sign.critical { background: var(--critical-soft); color: var(--critical); }
    @media (max-width: 700px) { article { grid-template-columns: auto 1fr; } article time, article .actions { grid-column: 2; justify-content: flex-start; } }
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class Notifications {
  private readonly api = inject(ApiClient);
  private readonly router = inject(Router);
  private readonly feedback = inject(Feedback);
  readonly icons = SEVERITY_ICONS;
  readonly page = pageOf;
  readonly list = new ListLoader<NotificationDto>('notifications').load().every(30);

  open(n: NotificationDto): void {
    this.api.put(`notifications/${n.id}/read`).subscribe({ error: () => undefined });
    void this.router.navigateByUrl(this.page(n)!);
  }

  read(n: NotificationDto): void {
    this.api.put(`notifications/${n.id}/read`).subscribe({ next: () => this.list.load(), error: (e) => this.feedback.failed(e) });
  }

  readAll(): void {
    this.api.put('notifications/read-all').subscribe({ next: () => this.list.load(), error: (e) => this.feedback.failed(e) });
  }
}
