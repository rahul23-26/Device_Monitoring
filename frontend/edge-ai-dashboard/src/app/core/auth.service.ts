import { HttpClient, HttpErrorResponse, HttpInterceptorFn } from '@angular/common/http';
import { Injectable, computed, inject, signal } from '@angular/core';
import { CanActivateFn, Router } from '@angular/router';
import { Observable, catchError, finalize, map, shareReplay, switchMap, tap, throwError } from 'rxjs';
import { AuthResponse, CurrentUserDto } from './api.models';

const REFRESH_KEY = 'edgeai.refresh';
const RENEW_BEFORE_MS = 30_000;

/**
 * The signed-in user. The access token stays in memory; only the refresh token is kept in the tab's session storage,
 * where it survives a reload and is replaced on every use.
 */
@Injectable({ providedIn: 'root' })
export class AuthService {
  private readonly http = inject(HttpClient);
  private readonly router = inject(Router);
  private readonly session = signal<AuthResponse | null>(null);
  private renewal: Observable<string> | null = null;

  readonly user = computed<CurrentUserDto | null>(() => this.session()?.user ?? null);

  can(permission: string): boolean {
    return this.user()?.permissions.includes(permission) ?? false;
  }

  login(username: string, password: string): Observable<AuthResponse> {
    return this.http.post<AuthResponse>('/api/auth/login', { username, password }).pipe(tap((s) => this.store(s)));
  }

  /** A token that is valid for at least another 30 seconds. Parallel callers share one renewal. */
  token(): Observable<string> {
    const current = this.session();
    if (current && Date.parse(current.expiresAt) - Date.now() > RENEW_BEFORE_MS) {
      return new Observable((o) => {
        o.next(current.accessToken);
        o.complete();
      });
    }
    return this.renew();
  }

  renew(): Observable<string> {
    const refreshToken = sessionStorage.getItem(REFRESH_KEY);
    if (!refreshToken) {
      return throwError(() => new HttpErrorResponse({ status: 401 }));
    }
    this.renewal ??= this.http.post<AuthResponse>('/api/auth/refresh', { refreshToken }).pipe(
      tap((s) => this.store(s)),
      map((s) => s.accessToken),
      finalize(() => (this.renewal = null)),
      shareReplay(1),
    );
    return this.renewal;
  }

  logout(): void {
    const refreshToken = sessionStorage.getItem(REFRESH_KEY);
    const token = this.session()?.accessToken;
    if (refreshToken && token) {
      this.http.post('/api/auth/logout', { refreshToken }, { headers: { Authorization: `Bearer ${token}` } }).subscribe({ error: () => undefined });
    }
    this.end();
  }

  /** Forgets the session and shows the sign-in page; after sign-in the user returns to the current page. */
  end(returnUrl?: string): void {
    sessionStorage.removeItem(REFRESH_KEY);
    this.session.set(null);
    void this.router.navigate(['/login'], { queryParams: returnUrl ? { returnUrl } : {} });
  }

  private store(session: AuthResponse): void {
    sessionStorage.setItem(REFRESH_KEY, session.refreshToken);
    this.session.set(session);
  }
}

const ANONYMOUS = ['/api/auth/login', '/api/auth/refresh', '/api/auth/logout'];

/** Adds the access token. A rejected token is renewed once; if that fails the session has ended. */
export const authInterceptor: HttpInterceptorFn = (request, next) => {
  if (ANONYMOUS.includes(request.url)) {
    return next(request);
  }
  const auth = inject(AuthService);
  const router = inject(Router);
  const send = (token: string) => next(request.clone({ setHeaders: { Authorization: `Bearer ${token}` } }));
  const ended = (error: unknown) => {
    if (error instanceof HttpErrorResponse && error.status === 401) {
      auth.end(router.url);
    }
    return throwError(() => error);
  };
  return auth.token().pipe(
    catchError(ended),
    switchMap((token) =>
      send(token).pipe(
        catchError((error: unknown) =>
          error instanceof HttpErrorResponse && error.status === 401 ? auth.renew().pipe(catchError(ended), switchMap(send)) : throwError(() => error),
        ),
      ),
    ),
  );
};

export const signedIn: CanActivateFn = (_, state) => {
  const auth = inject(AuthService);
  const router = inject(Router);
  if (auth.user()) {
    return true;
  }
  const login = router.createUrlTree(['/login'], { queryParams: state.url === '/' ? {} : { returnUrl: state.url } });
  return auth.token().pipe(
    map(() => true as const),
    // Only a rejected session needs a new sign-in. A busy or unreachable platform does not end it.
    catchError((e: unknown) => [e instanceof HttpErrorResponse && e.status === 401 ? login : router.createUrlTree(['/unavailable'], { queryParams: { returnUrl: state.url } })]),
  );
};

/** Opens a page only with the permission; the API enforces the same rule on every call. */
export const requires = (permission: string): CanActivateFn => () => inject(AuthService).can(permission) || inject(Router).createUrlTree(['/no-access']);
