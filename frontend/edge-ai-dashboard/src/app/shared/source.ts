import { ChangeDetectionStrategy, Component, computed, input } from '@angular/core';
import { TranslatePipe } from '../core/preferences.service';
import { Icon } from './icons';
import { Tip } from './tip';

export type DataSource = 'Unknown' | 'System' | 'Mqtt' | 'Simulated';

export interface SourceView {
  label: string;
  tone: 'good' | 'warning' | 'neutral';
  icon: string;
  tip: string;
}

/** Where the data of a device comes from. A fault switch makes real input count as simulated. */
export function sourceView(source: DataSource | null | undefined, faults = false): SourceView {
  if (source === 'Simulated') return { label: 'Simulated', tone: 'warning', icon: 'flask', tip: 'This device generates its sensor data. Its figures are not measurements.' };
  if (faults) return { label: 'Test Faults On', tone: 'warning', icon: 'flask', tip: 'A fault switch is on. The results are not those of the real input.' };
  if (source === 'System') return { label: 'Real', tone: 'good', icon: 'check', tip: 'Measured on the device itself: processor, memory, disk, network.' };
  if (source === 'Mqtt') return { label: 'Real', tone: 'good', icon: 'check', tip: 'Measured by the sensors connected to the device.' };
  return { label: 'Unknown', tone: 'neutral', icon: 'minus', tip: 'The device has not reported where its data comes from.' };
}

/** Real, Simulated or Unknown, next to every device. */
@Component({
  selector: 'app-source',
  imports: [TranslatePipe, Icon, Tip],
  template: `<span class="badge" [class]="view().tone" [appTip]="view().tip"><app-icon [name]="view().icon" [size]="12" />{{ view().label | tr }}</span>`,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class Source {
  readonly source = input<DataSource | null>();
  readonly faults = input(false);
  readonly view = computed(() => sourceView(this.source(), this.faults()));
}
