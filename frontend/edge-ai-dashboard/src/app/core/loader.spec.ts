import { HttpErrorResponse, provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { errorMessage } from './api-client';
import { ListLoader, Loader } from './loader';
import { ApiClient } from './api-client';

describe('loading data', () => {
  let http: HttpTestingController;

  beforeEach(() => {
    TestBed.configureTestingModule({ providers: [provideHttpClient(), provideHttpClientTesting()] });
    http = TestBed.inject(HttpTestingController);
  });

  it('keeps earlier data visible when a reload fails', () => {
    const loader = TestBed.runInInjectionContext(() => new Loader(() => TestBed.inject(ApiClient).get<string>('models')));
    loader.load();
    http.expectOne('/api/models').flush('first');
    loader.load();
    expect(loader.loading()).toBe(true);
    http.expectOne('/api/models').error(new ProgressEvent('error'));
    expect(loader.data()).toBe('first');
    expect(loader.error()).toContain('cannot be reached');
    expect(loader.loading()).toBe(false);
  });

  it('drops the answer of an outdated request', () => {
    const loader = TestBed.runInInjectionContext(() => new Loader(() => TestBed.inject(ApiClient).get<string>('models')));
    loader.load();
    const old = http.expectOne('/api/models');
    loader.load();
    expect(old.cancelled).toBe(true);
    http.expectOne('/api/models').flush('new');
    expect(loader.data()).toBe('new');
  });

  it('returns to the first page when a filter or the order changes', () => {
    const list = TestBed.runInInjectionContext(() => new ListLoader('devices'));
    list.goTo(3);
    http.expectOne('/api/devices?page=3&pageSize=25').flush({ items: [], page: 3, pageSize: 25, totalCount: 60 });
    list.filter('status', 'Online');
    http.expectOne('/api/devices?status=Online&page=1&pageSize=25');
    list.sortBy('name');
    http.expectOne('/api/devices?status=Online&sort=name:asc&page=1&pageSize=25');
    list.sortBy('name');
    http.expectOne('/api/devices?status=Online&sort=name:desc&page=1&pageSize=25');
    list.sortBy('name');
    http.expectOne('/api/devices?status=Online&page=1&pageSize=25');
    expect(list.filtered()).toBe(true);
  });
});

describe('errorMessage', () => {
  const failed = (status: number, error: unknown = null) => errorMessage(new HttpErrorResponse({ status, error }));

  it('prefers the messages of the fields, then the detail of the platform', () => {
    expect(failed(400, { title: 'Validation', errors: { name: ['Name is required.'], version: ['Version is invalid.'] } })).toBe('Name is required. Version is invalid.');
    expect(failed(409, { detail: 'Already registered.' })).toBe('Already registered.');
    expect(failed(403)).toBe('You do not have permission to do this.');
    expect(failed(500)).toContain('500');
  });
});
