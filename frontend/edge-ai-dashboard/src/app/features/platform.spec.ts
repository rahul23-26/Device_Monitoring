import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { ApprovalDto, AuthResponse, JobStatusDto } from '../core/api.models';
import { AuthService } from '../core/auth.service';
import { Features } from '../core/features.service';
import { Shell } from '../layout/shell';
import { Feedback } from '../shared/dialogs';
import { Help } from './account/help';
import { jobState } from './admin/jobs';
import { Approvals } from './deployments/approvals';
import { Decisions } from './deployments/decisions';

const request = (requestedBy: string) => ({ id: 'a1', entityId: 'c1', summary: 'Pump model to 10 devices', status: 'Pending', requestedBy, requestedByName: 'Someone', requestedAt: new Date().toISOString() }) as ApprovalDto;

describe('common modules', () => {
  let http: HttpTestingController;

  beforeEach(() => {
    TestBed.configureTestingModule({ providers: [provideRouter([]), provideHttpClient(), provideHttpClientTesting()] });
    http = TestBed.inject(HttpTestingController);
  });

  const signIn = (permissions: string[]) => {
    TestBed.inject(AuthService).login('u', 'p').subscribe();
    http.expectOne('/api/auth/login').flush({ accessToken: 'a', refreshToken: 'r', expiresAt: new Date(Date.now() + 9e5).toISOString(), user: { id: 'me', fullName: 'Me', permissions } } as unknown as AuthResponse);
  };
  const approvals = (requestedBy: string) => {
    const page = TestBed.createComponent(Approvals);
    page.detectChanges();
    http.expectOne((r) => r.url === '/api/approvals').flush({ items: [request(requestedBy)], page: 1, pageSize: 25, totalCount: 1 });
    page.detectChanges();
    return [...(page.nativeElement as HTMLElement).querySelectorAll('tbody button')].map((b) => b.textContent);
  };

  it('offers no approval of the own request', () => {
    signIn(['deployments.read', 'deployments.approve']);
    expect(approvals('me')).toEqual(['Withdraw']);
  });

  it('offers approval of the request of another person', () => {
    signIn(['deployments.read', 'deployments.approve']);
    expect(approvals('other')).toEqual(['Approve', 'Reject']);
  });

  it('offers no decision without the permission', () => {
    signIn(['deployments.read']);
    expect(approvals('other')).toEqual([]);
  });

  it('sends the reason of a rejection', async () => {
    const done = vi.fn();
    const sent = TestBed.inject(Decisions).reject(request('other'), done);
    TestBed.inject(Feedback).close('Wrong group');
    await sent;
    const call = http.expectOne('/api/approvals/a1/reject');
    expect(call.request.body).toEqual({ comment: 'Wrong group' });
    call.flush({});
    expect(done).toHaveBeenCalled();
  });

  it('hides switched-off functions and pages without permission', () => {
    signIn(['telemetry.read']);
    const page = TestBed.createComponent(Shell);
    page.detectChanges();
    http.expectOne('/api/system/features').flush({ anomaly_review: false, reports: true });
    page.detectChanges();
    const entries = [...(page.nativeElement as HTMLElement).querySelectorAll('nav a')].map((a) => a.textContent);
    expect(entries).toContain('Reports');
    expect(entries).not.toContain('Anomaly review');
    expect(entries).not.toContain('Background jobs');
  });

  it('treats an unknown function as on', () => expect(TestBed.inject(Features).on('documents')).toBe(true));

  it('explains only the tasks of the own roles', () => {
    signIn(['deployments.approve']);
    expect(TestBed.createComponent(Help).componentInstance.tasks().map((t) => t.title)).toEqual(['Approve a rollout']);
  });

  it('grades background jobs', () => {
    const now = Date.parse('2026-01-01T12:00:00Z');
    const job = (j: Partial<JobStatusDto>) => jobState({ name: 'x', description: '', intervalSeconds: 60, runs: 1, failures: 0, ...j }, now);
    expect(job({})).toBe('Waiting');
    expect(job({ lastRunAt: '2026-01-01T11:58:00Z' })).toBe('Healthy');
    expect(job({ lastRunAt: '2026-01-01T11:56:00Z' })).toBe('Late');
    expect(job({ lastRunAt: '2026-01-01T11:59:00Z', lastFailureAt: '2026-01-01T11:59:00Z' })).toBe('Failed');
    expect(job({ lastRunAt: '2026-01-01T11:59:00Z', lastFailureAt: '2026-01-01T11:00:00Z' })).toBe('Healthy');
  });
});
