import { HttpClient, HttpErrorResponse, HttpParams } from '@angular/common/http';
import { Injectable, inject } from '@angular/core';
import { Observable } from 'rxjs';
import { ProblemDetails, ValidationProblemDetails } from './api.models';

export type QueryValue = string | number | boolean | null | undefined;

export interface Page<T> {
  items: T[];
  page: number;
  pageSize: number;
  totalCount: number;
}

/** Thin access to the platform API. Paths are relative to /api; empty query values are left out. */
@Injectable({ providedIn: 'root' })
export class ApiClient {
  private readonly http = inject(HttpClient);

  get<T>(path: string, query: Record<string, QueryValue> = {}): Observable<T> {
    let params = new HttpParams();
    for (const [key, value] of Object.entries(query)) {
      if (value !== null && value !== undefined && value !== '') {
        params = params.set(key, String(value));
      }
    }
    return this.http.get<T>(`/api/${path}`, { params });
  }

  post<T>(path: string, body: unknown = {}): Observable<T> {
    return this.http.post<T>(`/api/${path}`, body);
  }

  put<T>(path: string, body: unknown = {}): Observable<T> {
    return this.http.put<T>(`/api/${path}`, body);
  }

  delete<T = void>(path: string): Observable<T> {
    return this.http.delete<T>(`/api/${path}`);
  }

  upload<T>(path: string, form: FormData) {
    return this.http.post<T>(`/api/${path}`, form, { observe: 'events', reportProgress: true });
  }

  download(path: string): Observable<Blob> {
    return this.http.get(`/api/${path}`, { responseType: 'blob' });
  }
}

/** One readable sentence for any failed call, including the field messages of a validation error. */
export function errorMessage(error: unknown): string {
  if (!(error instanceof HttpErrorResponse)) {
    return error instanceof Error ? error.message : 'Something went wrong.';
  }
  if (error.status === 0) {
    return 'The platform cannot be reached. Check the network connection.';
  }
  const problem = error.error as (ProblemDetails & ValidationProblemDetails) | null;
  const fields = problem?.errors ? Object.values(problem.errors).flat() : [];
  if (fields.length > 0) {
    return fields.join(' ');
  }
  if (problem?.detail) {
    return problem.detail;
  }
  if (error.status === 503 && (problem as { code?: string } | null)?.code === 'database_unavailable') {
    return 'The database is not reachable. Nothing was read or changed. Try again in a moment.';
  }
  switch (error.status) {
    case 403:
      return 'You do not have permission to do this.';
    case 404:
      return 'This item no longer exists.';
    case 429:
      return 'Too many requests. Wait a minute and try again.';
    default:
      return problem?.title ?? `The platform returned an error (${error.status}).`;
  }
}
