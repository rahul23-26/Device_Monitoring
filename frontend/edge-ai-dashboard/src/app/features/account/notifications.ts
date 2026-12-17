import { ChangeDetectionStrategy, Component, inject } from '@angular/core';
import { Router } from '@angular/router';
import { ApiClient } from '../../core/api-client';
import { NotificationDto } from '../../core/api.models';
import { ListLoader } from '../../core/loader';
import { Feedback } from '../../shared/dialogs';
import { LIST_UI } from '../../shared/ui';

const PAGES: Record<string, string> = { Device: '/devices', DeploymentCampaign: '/deployments', Model: '/models' };

@Component({
  selector: 'app-notifications',
  imports: [LIST_UI],
  template: `
    <app-page-header heading="Notifications" text="Rollbacks, unhealthy or offline devices and changed input data.">
      <button type="button" class="btn" (click)="readAll()">Mark all as read</button>
    </app-page-header>
    <section class="card">
      <app-toolbar [list]="list"><app-filter [list]="list" name="unreadOnly" label="Show" [options]="[{ value: 'true', label: 'Unread only' }]" /></app-toolbar>
      @if (list.data()) {
        @for (n of list.items(); track n.id) {
          <article [class.unread]="!n.isRead">
            <app-badge [value]="n.severity" />
            <div><strong>{{ n.title }}</strong><p>{{ n.message }}</p><small class="muted">{{ n.createdAt | as: 'date' }}</small></div>
            <div class="actions">
              @if (page(n)) {
                <button type="button" class="btn small" (click)="open(n)">Open</button>
              }
              @if (!n.isRead) {
                <button type="button" class="btn small" (click)="read(n)">Mark as read</button>
              }
            </div>
          </article>
        } @empty {
          <app-empty heading="No notifications" text="Alerts appear here when something needs attention." />
        }
        <app-pager [list]="list" />
      } @else {
        <app-state [loader]="list" />
      }
    </section>
  `,
  styles: `
    article { display: grid; grid-template-columns: 92px 1fr auto; gap: 14px; padding: 12px 8px; border-bottom: 1px solid var(--line); }
    article p { margin: 2px 0; }
    .unread { background: color-mix(in srgb, var(--accent-soft) 45%, transparent); }
    @media (max-width: 700px) { article { grid-template-columns: 1fr; } }
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class Notifications {
  private readonly api = inject(ApiClient);
  private readonly router = inject(Router);
  private readonly feedback = inject(Feedback);
  readonly list = new ListLoader<NotificationDto>('notifications').load().every(30);

  page(n: NotificationDto): string | null {
    return n.entityType && n.entityId && PAGES[n.entityType] ? `${PAGES[n.entityType]}/${n.entityId}` : null;
  }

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
