import { Injectable, inject } from '@angular/core';
import { ApiClient } from '../../core/api-client';
import { ApprovalDto } from '../../core/api.models';
import { plain } from '../../core/format';
import { Feedback } from '../../shared/dialogs';

/** The platform describes a request as "name: model version to n device(s) in group; plan". The name stays as its author wrote it. */
export function requestOf(summary: string): { name: string; plan: string } {
  const [, name, plan] = /^(.*): (\S+ \S+ to \d+ .*)$/.exec(summary) ?? ['', plain(summary), ''];
  return { name, plan: plain(plan) };
}

const inWords = (a: ApprovalDto): string => Object.values(requestOf(a.summary)).filter(Boolean).join(': ');

/** Approval steps, used by the approvals list and by the page of one deployment. */
@Injectable({ providedIn: 'root' })
export class Decisions {
  private readonly api = inject(ApiClient);
  private readonly feedback = inject(Feedback);

  ask(campaignId: string, done: () => void): void {
    this.send(`approvals/deployments/${campaignId}`, 'Approval requested. You are notified when someone decides.', done);
  }

  async approve(a: ApprovalDto, done: () => void): Promise<void> {
    if ((await this.feedback.confirm({ title: 'Approve Deployment', text: inWords(a), confirm: 'Approve' })) !== null) {
      this.send(`approvals/${a.id}/approve`, 'Deployment approved', done);
    }
  }

  async reject(a: ApprovalDto, done: () => void): Promise<void> {
    const comment = await this.feedback.confirm({ title: 'Reject Deployment', text: inWords(a), confirm: 'Reject', danger: true, reason: 'Reason' });
    if (comment !== null) {
      this.send(`approvals/${a.id}/reject`, 'Deployment rejected', done, { comment });
    }
  }

  async withdraw(a: ApprovalDto, done: () => void): Promise<void> {
    if ((await this.feedback.confirm({ title: 'Withdraw Request', text: 'You can ask again later.', confirm: 'Withdraw' })) !== null) {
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
