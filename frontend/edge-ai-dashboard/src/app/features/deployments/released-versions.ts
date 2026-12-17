import { Observable, forkJoin, map, of, switchMap } from 'rxjs';
import { ApiClient, Page } from '../../core/api-client';
import { ModelDto, ModelVersionDto } from '../../core/api.models';

/** Versions of all active models that may be sent to devices. */
export function releasedVersions(api: ApiClient): Observable<ModelVersionDto[]> {
  return api.get<Page<ModelDto>>('models', { status: 'Active', pageSize: 200, sort: 'name:asc' }).pipe(
    switchMap((page) => (page.items.length ? forkJoin(page.items.map((m) => api.get<ModelVersionDto[]>(`models/${m.id}/versions`))) : of([]))),
    map((lists) => lists.flat().filter((v) => v.status === 'Released')),
  );
}
