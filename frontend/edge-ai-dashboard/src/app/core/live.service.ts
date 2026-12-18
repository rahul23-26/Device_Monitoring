import { Injectable, inject } from '@angular/core';
import { Observable } from 'rxjs';
import { AuthService } from './auth.service';

export interface LiveEvent<T = unknown> {
  type: string;
  data: T;
}

const RECONNECT_MS = 3000;

/** Server-sent events. Reconnects with a fresh token, because the one in the address of the old connection expires. */
@Injectable({ providedIn: 'root' })
export class LiveService {
  private readonly auth = inject(AuthService);

  events<T>(path: string, types: string[], query: Record<string, string> = {}): Observable<LiveEvent<T>> {
    return new Observable((observer) => {
      let source: EventSource | null = null;
      let timer: ReturnType<typeof setTimeout> | undefined;
      const retry = () => {
        source?.close();
        timer = setTimeout(connect, RECONNECT_MS);
      };
      const connect = () => {
        this.auth.token().subscribe({
          next: (token) => {
            source = new EventSource(`/api/${path}?${new URLSearchParams({ ...query, access_token: token })}`);
            for (const type of types) {
              source.addEventListener(type, (e) => observer.next({ type, data: JSON.parse((e as MessageEvent<string>).data) as T }));
            }
            source.onerror = retry;
          },
          error: retry,
        });
      };
      connect();
      return () => {
        clearTimeout(timer);
        source?.close();
      };
    });
  }
}
