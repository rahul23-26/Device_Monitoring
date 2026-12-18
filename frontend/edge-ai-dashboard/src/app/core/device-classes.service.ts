import { Injectable, inject, signal } from '@angular/core';
import { ApiClient } from './api-client';
import { DeviceClassDto } from './api.models';

/** The name without the processor architecture in brackets. */
export const shortClass = (name: string): string => name.replace(/\s*\([^)]*\)$/, '');

/** Readable names of the device classes: "GATEWAY_X64" -> "Industrial PC gateway". */
@Injectable({ providedIn: 'root' })
export class DeviceClasses {
  private readonly api = inject(ApiClient);
  readonly all = signal<DeviceClassDto[]>([]);
  private asked = false;

  load(): this {
    if (!this.asked) {
      this.asked = true;
      this.api.get<DeviceClassDto[]>('device-classes').subscribe({ next: (list) => this.all.set(list), error: () => (this.asked = false) });
    }
    return this;
  }

  name(code: string): string {
    return shortClass(this.all().find((c) => c.code === code)?.name ?? code);
  }
}
