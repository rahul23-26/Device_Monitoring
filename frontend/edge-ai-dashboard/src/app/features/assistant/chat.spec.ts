import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { AuthResponse } from '../../core/api.models';
import { AuthService } from '../../core/auth.service';
import { HINDI } from '../../core/texts.hi';
import { ChatStore, starters } from './chat';
import { blocks, consoleLink, pageName, pagesOf, spans } from './chat-text';

describe('reply of the assistant', () => {
  it('shows bold, code and links to console pages, and everything else as text', () => {
    expect(spans('**Offline:** `ws-01` since [10 min](/devices/42) <b>x</b>')).toEqual([
      { text: 'Offline:', bold: true },
      { text: ' ' },
      { text: 'ws-01', code: true },
      { text: ' since ' },
      { text: '10 min', link: '/devices/42' },
      { text: ' <b>x</b>' },
    ]);
  });

  it('never links to another site or to a script', () => {
    expect(consoleLink('/deployments/abc?tab=targets')).toBe('/deployments/abc?tab=targets');
    expect(consoleLink('https://example.com')).toBeNull();
    expect(consoleLink('//example.com/x')).toBeNull();
    expect(consoleLink('javascript:alert(1)')).toBeNull();
    expect(spans('[open](javascript:alert(1))')[0]).toEqual({ text: 'open' });
  });

  it('makes every console address in the text a link, and offers each page once as a button', () => {
    expect(spans("Fill in the details on this page ('/devices/add').")).toEqual([
      { text: "Fill in the details on this page ('" },
      { text: '/devices/add', link: '/devices/add' },
      { text: "')." },
    ]);
    expect(spans('Upload it at `/models/upload`, see https://example.com/models and 1/2 of /unknown/page')).toEqual([
      { text: 'Upload it at ' },
      { text: '/models/upload', link: '/models/upload' },
      { text: ', see https://example.com/models and 1/2 of /unknown/page' },
    ]);
    const device = '/devices/0193f0a2-0000-7000-8000-000000000001';
    const parsed = blocks(`Go to /models/upload, then [Model Packaging](/models/upload).\n- [WS-01](${device}) is offline\n- see /drift`);
    expect(pagesOf(parsed)).toEqual([
      { link: '/models/upload', label: 'Model Packaging' },
      { link: device, label: 'WS-01' },
      { link: '/drift', label: 'Drift Detection' },
    ]);
    expect(pageName('/devices/add')).toBe('Add Device');
    expect(pageName(device)).toBe('Device');
  });

  it('turns lines into paragraphs, bullet lists and steps', () => {
    const parsed = blocks('Two devices need attention.\nBoth since noon.\n\n- ws-01 offline\n- ws-02 degraded\n1. Open the device\n2) Check the agent');
    expect(parsed.map((b) => [b.kind, b.lines.length])).toEqual([
      ['p', 2],
      ['ul', 2],
      ['ol', 2],
    ]);
    expect(parsed[1].lines[0]).toEqual([{ text: 'ws-01 offline' }]);
  });
});

describe('starter questions', () => {
  it('ask first about the record on the page', () => {
    expect(starters('/devices/0193f0a2-0000-7000-8000-000000000001')[0]).toBe('Is this device healthy?');
    expect(starters('/deployments/0193f0a2-0000-7000-8000-000000000001')[0]).toBe('Why is this deployment in its current state?');
    expect(starters('/models/0193f0a2-0000-7000-8000-000000000001')[0]).toBe('Is the newest version of this model ready for release?');
    expect(starters('/drift')).toHaveLength(4);
  });

  it('are all translated', () => {
    const texts = new Set(Object.keys(HINDI).map((k) => k.toLowerCase()));
    const all = ['/', '/devices/0193f0a2-0000-7000-8000-000000000001', '/deployments/0193f0a2-0000-7000-8000-000000000001', '/models/0193f0a2-0000-7000-8000-000000000001'].flatMap(starters);
    expect(all.filter((q) => !texts.has(q.toLowerCase()))).toEqual([]);
  });
});

describe('conversation with the assistant', () => {
  let http: HttpTestingController;
  let auth: AuthService;
  let chat: ChatStore;

  const signIn = (id: string) => {
    auth.login('u', 'p').subscribe();
    http.expectOne('/api/auth/login').flush({ accessToken: 'a', refreshToken: 'r', expiresAt: new Date(Date.now() + 900_000).toISOString(), user: { id, permissions: [] } } as unknown as AuthResponse);
    TestBed.tick();
  };
  const reply = (text: string, suggestions: string[] = []) => ({ id: 'x', reply: text, suggestions, model: 'gpt-4.1-mini', inputTokens: 900, outputTokens: 100, costUsd: 0.0005, durationMs: 1200, createdAt: '' });

  beforeEach(() => {
    sessionStorage.clear();
    localStorage.clear();
    TestBed.configureTestingModule({ providers: [provideRouter([{ path: '**', children: [] }]), provideHttpClient(), provideHttpClientTesting()] });
    http = TestBed.inject(HttpTestingController);
    auth = TestBed.inject(AuthService);
    chat = TestBed.inject(ChatStore);
  });

  afterEach(() => http.verify());

  it('sends the conversation with the page and keeps the answer', () => {
    signIn('u1');
    chat.ask('  Which devices are offline?  ', '/devices/42?tab=health');
    const request = http.expectOne('/api/assistant/chat');
    expect(request.request.body).toEqual({ messages: [{ role: 'user', content: 'Which devices are offline?' }], language: 'en', page: '/devices/42?tab=health' });
    expect(chat.busy()).toBe(true);
    request.flush(reply('None.', ['Any drift?']));

    expect(chat.busy()).toBe(false);
    expect(chat.lines()[1]).toEqual({ role: 'assistant', content: 'None.', suggestions: ['Any drift?'], meta: { model: 'gpt-4.1-mini', tokens: 1000, costUsd: 0.0005 } });

    chat.ask('And yesterday?', '/');
    expect(http.expectOne('/api/assistant/chat').request.body.messages).toEqual([
      { role: 'user', content: 'Which devices are offline?' },
      { role: 'assistant', content: 'None.' },
      { role: 'user', content: 'And yesterday?' },
    ]);
  });

  it('shows a failure, never sends it back, and asks again on retry', () => {
    signIn('u1');
    chat.ask('Why did it fail?', '/');
    http.expectOne('/api/assistant/chat').flush({ detail: 'The OpenAI API is not available right now. Try again in a minute.' }, { status: 422, statusText: 'Unprocessable' });
    expect(chat.lines()[1]).toEqual({ role: 'assistant', content: 'The OpenAI API is not available right now. Try again in a minute.', failed: true });

    chat.retry('/');
    const again = http.expectOne('/api/assistant/chat');
    expect(again.request.body.messages).toEqual([{ role: 'user', content: 'Why did it fail?' }]);
    again.flush(reply('The canary crossed the latency limit.'));
    expect(chat.lines().map((l) => l.content)).toEqual(['Why did it fail?', 'The canary crossed the latency limit.']);
  });

  it('belongs to the person who is signed in and is dropped at sign-out', () => {
    signIn('u1');
    chat.ask('Hello', '/');
    http.expectOne('/api/assistant/chat').flush(reply('Hi.'));
    expect(sessionStorage.getItem('edgeai.chat.u1')).toContain('Hello');

    auth.end();
    TestBed.tick();
    expect(chat.lines()).toEqual([]);
    expect(sessionStorage.getItem('edgeai.chat.u1')).toBeNull();

    signIn('u2');
    expect(chat.lines()).toEqual([]);
  });

  it('starts a new conversation and discards an answer still on its way', () => {
    signIn('u1');
    chat.ask('Slow question', '/');
    const pending = http.expectOne('/api/assistant/chat');
    chat.clear();
    expect(pending.cancelled).toBe(true);
    expect(chat.lines()).toEqual([]);
    expect(chat.busy()).toBe(false);
  });
});
