import { DestroyRef, computed, inject, signal } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { Observable, Subscription, interval } from 'rxjs';
import { ApiClient, Page, QueryValue, errorMessage } from './api-client';

/** Data of one request with its loading and error state. Create it as a field of a component. */
export class Loader<T> {
  readonly data = signal<T | undefined>(undefined);
  readonly loading = signal(false);
  readonly error = signal<string | null>(null);
  private readonly destroyRef = inject(DestroyRef);
  private running?: Subscription;

  constructor(private readonly request: () => Observable<T>) {}

  /** Starts the request and drops an answer that is still on its way. Existing data stays visible meanwhile. */
  load(): this {
    this.running?.unsubscribe();
    this.loading.set(true);
    this.running = this.request().pipe(takeUntilDestroyed(this.destroyRef)).subscribe({
      next: (value) => {
        this.data.set(value);
        this.error.set(null);
        this.loading.set(false);
      },
      error: (error: unknown) => {
        this.error.set(errorMessage(error));
        this.loading.set(false);
      },
    });
    return this;
  }

  /** Repeats the request while the page is open and visible. */
  every(seconds: number): this {
    interval(seconds * 1000).pipe(takeUntilDestroyed(this.destroyRef)).subscribe(() => {
      if (!document.hidden && !this.loading()) {
        this.load();
      }
    });
    return this;
  }
}

/** A paged list with search, filters and sorting. Changing any of them returns to the first page. */
export class ListLoader<T> extends Loader<Page<T>> {
  readonly page = signal(1);
  readonly pageSize = signal(25);
  readonly search = signal('');
  readonly sort = signal('');
  readonly filters = signal<Record<string, QueryValue>>({});
  readonly items = computed(() => this.data()?.items ?? []);
  readonly total = computed(() => this.data()?.totalCount ?? 0);
  readonly filtered = computed(() => this.search() !== '' || Object.values(this.filters()).some((v) => v !== null && v !== undefined && v !== ''));
  private typing?: ReturnType<typeof setTimeout>;

  constructor(path: string | (() => string)) {
    const api = inject(ApiClient);
    super(() => api.get<Page<T>>(typeof path === 'string' ? path : path(), { ...this.filters(), search: this.search(), sort: this.sort(), page: this.page(), pageSize: this.pageSize() }));
  }

  filter(name: string, value: QueryValue): void {
    this.filters.update((f) => ({ ...f, [name]: value }));
    this.goTo(1);
  }

  find(text: string): void {
    this.search.set(text.trim());
    clearTimeout(this.typing);
    this.typing = setTimeout(() => this.goTo(1), 300);
  }

  goTo(page: number): void {
    this.page.set(page);
    this.load();
  }

  resize(pageSize: number): void {
    this.pageSize.set(pageSize);
    this.goTo(1);
  }

  /** Ascending, then descending, then the default order. */
  sortBy(field: string): void {
    this.sort.update((s) => (s === `${field}:asc` ? `${field}:desc` : s === `${field}:desc` ? '' : `${field}:asc`));
    this.goTo(1);
  }

  clear(): void {
    this.search.set('');
    this.filters.set({});
    this.goTo(1);
  }
}
