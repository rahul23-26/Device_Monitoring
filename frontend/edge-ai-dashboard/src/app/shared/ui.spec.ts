import { TestBed } from '@angular/core/testing';
import { LineChart } from './charts';
import { Feedback, FeedbackHost } from './dialogs';

describe('confirmation of sensitive actions', () => {
  const open = async (question: Parameters<Feedback['confirm']>[0]) => {
    const fixture = TestBed.createComponent(FeedbackHost);
    const answer = TestBed.inject(Feedback).confirm(question);
    await fixture.whenStable();
    const root = fixture.nativeElement as HTMLElement;
    return { fixture, answer, root, submit: root.querySelector<HTMLButtonElement>('button[type=submit]')! };
  };
  const type = (field: HTMLInputElement | HTMLTextAreaElement, text: string) => {
    field.value = text;
    field.dispatchEvent(new Event('input'));
  };

  it('needs a reason before a rollback', async () => {
    const { fixture, answer, root, submit } = await open({ title: 'Roll back', text: '', confirm: 'Roll back', danger: true, reason: 'Reason' });
    expect(submit.disabled).toBe(true);
    type(root.querySelector('textarea')!, 'High latency ');
    await fixture.whenStable();
    expect(submit.disabled).toBe(false);
    submit.click();
    expect(await answer).toBe('High latency');
  });

  it('needs the exact code before a device is removed', async () => {
    const { fixture, root, submit } = await open({ title: 'Remove', text: '', confirm: 'Remove', type: 'gw-001' });
    type(root.querySelector('input')!, 'gw-00');
    await fixture.whenStable();
    expect(submit.disabled).toBe(true);
    type(root.querySelector('input')!, 'gw-001');
    await fixture.whenStable();
    expect(submit.disabled).toBe(false);
  });

  it('answers null when cancelled', async () => {
    const { answer, root } = await open({ title: 'Start', text: '', confirm: 'Start' });
    root.querySelector<HTMLButtonElement>('footer button[type=button]')!.click();
    expect(await answer).toBeNull();
  });
});

describe('line chart', () => {
  it('offers the same data as a table', async () => {
    const fixture = TestBed.createComponent(LineChart);
    fixture.componentRef.setInput('heading', 'Latency');
    fixture.componentRef.setInput('times', ['2026-12-17T10:00:00Z', '2026-12-17T10:01:00Z']);
    fixture.componentRef.setInput('series', [{ name: 'Average', values: [1, null] }, { name: 'Highest', values: [4, 5] }]);
    await fixture.whenStable();
    const root = fixture.nativeElement as HTMLElement;
    expect(root.querySelectorAll('.plot path').length).toBe(2);
    root.querySelector('button')!.click();
    await fixture.whenStable();
    expect(root.querySelectorAll('tbody tr').length).toBe(2);
    expect(root.querySelector('tbody tr:last-child')!.textContent).toContain('No data');
  });
});
