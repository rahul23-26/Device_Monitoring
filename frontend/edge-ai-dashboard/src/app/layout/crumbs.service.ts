import { Injectable, signal } from '@angular/core';

/** The name of the item a detail page shows, for the breadcrumbs. Cleared on every navigation. */
@Injectable({ providedIn: 'root' })
export class Crumbs {
  readonly name = signal('');

  set(name: string | null | undefined): void {
    this.name.set(name ?? '');
  }

  clear(): void {
    this.name.set('');
  }
}
