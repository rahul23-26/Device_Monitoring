import { Injectable, inject } from '@angular/core';
import { ApiClient } from '../../core/api-client';
import { ApprovalDto } from '../../core/api.models';
import { Feedback } from '../../shared/dialogs';

/** Approval steps, used by the approvals list and by the page of one rollout. */
@Injectable({ providedIn: 'root' })
export class Decisions {
  private readonly api = inject(ApiClient);
  private readonly feedback = inject(Feedback);

  ask(campaignId: string, done: () => void): void {
    this.send(`approvals/deployments/${campaignId}`, 'Approval requested', done);
  }

  async approve(a: ApprovalDto, done: () => void): Promise<void> {
    if ((await this.feedback.confirm({ title: 'Approve rollout', text: a.summary, confirm: 'Approve' })) !== null) {
      this.send(`approvals/${a.id}/approve`, 'Rollout approved', done);
    }
  }

  async reject(a: ApprovalDto, done: () => void): Promise<void> {
    const comment = await this.feedback.confirm({ title: 'Reject rollout', text: a.summary, confirm: 'Reject', danger: true, reason: 'Reason' });
    if (comment !== null) {
      this.send(`approvals/${a.id}/reject`, 'Rollout rejected', done, { comment });
    }
  }

  async withdraw(a: ApprovalDto, done: () => void): Promise<void> {
    if ((await this.feedback.confirm({ title: 'Withdraw request', text: 'You can ask again later.', confirm: 'Withdraw' })) !== null) {
      this.send(`approvals/${a.id}/withdraw`, 'Request withdrawn', done);
    }
  }

  private send(path: string, message: string, done: () => void, body: unknown = {}): void {
    this.api.post(path, body).subscribe({
      next: () => {
        this.feedback.done(message);
        done();
      },
      error: (e) => this.feedback.failed(e),
    });
  }
}
