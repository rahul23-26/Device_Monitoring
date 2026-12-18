import { HttpClient, provideHttpClient, withInterceptors } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { ActivatedRouteSnapshot, Router, RouterStateSnapshot, UrlTree, provideRouter } from '@angular/router';
import { Observable, firstValueFrom } from 'rxjs';
import { AuthResponse } from './api.models';
import { AuthService, authInterceptor, requires, signedIn } from './auth.service';

const session = (accessToken: string, seconds = 900, permissions = ['models.read']) =>
  ({ accessToken, refreshToken: `refresh-of-${accessToken}`, expiresAt: new Date(Date.now() + seconds * 1000).toISOString(), user: { permissions } }) as unknown as AuthResponse;

describe('sign-in session', () => {
  let http: HttpTestingController;
  let auth: AuthService;
  let client: HttpClient;

  beforeEach(() => {
    sessionStorage.clear();
    TestBed.configureTestingModule({ providers: [provideRouter([{ path: '**', children: [] }]), provideHttpClient(withInterceptors([authInterceptor])), provideHttpClientTesting()] });
    http = TestBed.inject(HttpTestingController);
    auth = TestBed.inject(AuthService);
    client = TestBed.inject(HttpClient);
  });

  afterEach(() => http.verify());

  const signIn = (s: AuthResponse) => {
    auth.login('u', 'p').subscribe();
    http.expectOne('/api/auth/login').flush(s);
  };
  const guard = () => firstValueFrom(TestBed.runInInjectionContext(() => signedIn({} as ActivatedRouteSnapshot, { url: '/models' } as RouterStateSnapshot)) as Observable<boolean | UrlTree>);

  it('keeps the access token out of browser storage', () => {
    signIn(session('a1'));
    expect(JSON.stringify({ ...sessionStorage, ...localStorage })).not.toContain('"a1"');
    expect(auth.can('models.read')).toBe(true);
    expect(auth.can('models.sign')).toBe(false);
  });

  it('adds the token to calls', () => {
    signIn(session('a1'));
    client.get('/api/models').subscribe();
    expect(http.expectOne('/api/models').request.headers.get('Authorization')).toBe('Bearer a1');
  });

  it('renews once for parallel calls when the token is about to expire', () => {
    signIn(session('a1', 10));
    client.get('/api/models').subscribe();
    client.get('/api/devices').subscribe();
    http.expectOne('/api/auth/refresh').flush(session('a2'));
    expect(http.expectOne('/api/models').request.headers.get('Authorization')).toBe('Bearer a2');
    expect(http.expectOne('/api/devices').request.headers.get('Authorization')).toBe('Bearer a2');
  });

  it('repeats a rejected call with a new token', () => {
    signIn(session('a1'));
    let answer: unknown;
    client.get('/api/models').subscribe((r) => (answer = r));
    http.expectOne('/api/models').flush(null, { status: 401, statusText: 'Unauthorized' });
    http.expectOne('/api/auth/refresh').flush(session('a2'));
    http.expectOne('/api/models').flush('ok');
    expect(answer).toBe('ok');
  });

  it('ends the session when the renewal is rejected', () => {
    signIn(session('a1'));
    client.get('/api/models').subscribe({ error: () => undefined });
    http.expectOne('/api/models').flush(null, { status: 401, statusText: 'Unauthorized' });
    http.expectOne('/api/auth/refresh').flush(null, { status: 401, statusText: 'Unauthorized' });
    expect(auth.user()).toBeNull();
    expect(sessionStorage.length).toBe(0);
  });

  it('asks for sign-in without a session and remembers the page', async () => {
    expect(String(await guard())).toBe('/login?returnUrl=%2Fmodels');
  });

  it('does not sign out when the platform is busy', async () => {
    sessionStorage.setItem('edgeai.refresh', 'r');
    const result = guard();
    http.expectOne('/api/auth/refresh').flush(null, { status: 429, statusText: 'Too Many Requests' });
    expect(String(await result)).toContain('/unavailable');
    expect(sessionStorage.getItem('edgeai.refresh')).toBe('r');
  });

  it('closes a page without the permission', () => {
    signIn(session('a1'));
    const open = (p: string) => TestBed.runInInjectionContext(() => requires(p)({} as ActivatedRouteSnapshot, {} as RouterStateSnapshot));
    expect(open('models.read')).toBe(true);
    expect(TestBed.inject(Router).serializeUrl(open('users.read') as UrlTree)).toBe('/no-access');
  });
});
