import { Injectable, computed, inject, signal } from '@angular/core';
import { ApiClient } from './api-client';

export type Feature = 'approval' | 'anomaly_review' | 'model_evaluation' | 'webhooks' | 'reports' | 'documents' | 'assistant';

/** Optional modules of the platform. A module counts as on until the platform says otherwise; the API refuses its calls anyway. */
@Injectable({ providedIn: 'root' })
export class Features {
  private readonly api = inject(ApiClient);
  private readonly flags = signal<Partial<Record<string, boolean>>>({});
  readonly all = computed(() => this.flags());

  load(): void {
    this.api.get<Record<string, boolean>>('system/features').subscribe({ next: (f) => this.flags.set(f), error: () => undefined });
  }

  on(feature: Feature): boolean {
    return this.flags()[feature] !== false;
  }
}
