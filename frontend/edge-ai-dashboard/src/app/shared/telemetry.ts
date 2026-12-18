import { InferencePointDto, ResourcePointDto } from '../core/api.models';
import { milliseconds } from '../core/format';
import { Option } from './ui';
import { Series } from './charts';

export const RANGES: Option[] = [
  { value: '1h', label: '1 hour' },
  { value: '24h', label: '24 hours' },
  { value: '7d', label: '7 days' },
];

const HOURS: Record<string, number> = { '1h': 1, '24h': 24, '7d': 168 };

export const since = (range: string): Record<string, string> => ({ from: new Date(Date.now() - HOURS[range] * 3_600_000).toISOString(), to: new Date().toISOString() });

export const asMs = (v: number): string => milliseconds(v);
export const asPercent = (v: number): string => `${v < 10 && v % 1 !== 0 ? v.toFixed(1) : Math.round(v)}%`;
export const asCount = (v: number): string => new Intl.NumberFormat('en', { notation: v >= 10_000 ? 'compact' : 'standard', maximumFractionDigits: 1 }).format(v);

/** Devices send their measurements in batches: the last values of an interval arrive a little after its end. */
const ARRIVAL = 60_000;

/** Without the interval that is still being filled, which would look like a sudden drop. */
export function finished<T extends { bucketStart: string }>(points: T[], now = Date.now()): T[] {
  if (points.length < 3) return points;
  const start = (i: number) => Date.parse(points.at(i)!.bucketStart);
  return start(-1) + (start(1) - start(0)) + ARRIVAL > now ? points.slice(0, -1) : points;
}

export const times = (points: { bucketStart: string }[]): string[] => points.map((p) => p.bucketStart);

/** A bucket without inferences has no latency; it must not look like zero. */
export const latency = (points: InferencePointDto[]): Series[] => [
  { name: 'Average', values: points.map((p) => (p.inferences > 0 ? p.latencyAvgMs : null)) },
  { name: '95th percentile', values: points.map((p) => (p.inferences > 0 ? p.latencyP95Ms : null)) },
];
export const volume = (points: InferencePointDto[]): Series[] => [{ name: 'Inferences', values: points.map((p) => p.inferences) }];
export const problems = (points: InferencePointDto[]): Series[] => [
  { name: 'Errors', values: points.map((p) => (p.inferences > 0 ? (p.failures / p.inferences) * 100 : null)) },
  { name: 'Anomalies', values: points.map((p) => (p.inferences > 0 ? (p.anomalies / p.inferences) * 100 : null)) },
];

export type LinkState = 'live' | 'later' | 'none';

export interface LinkPoint {
  at: string;
  state: LinkState;
}

/** A measurement that arrived later than this was stored on the device while it had no connection. */
const LATE_SECONDS = 90;

/**
 * When the device was connected. A device that loses its connection keeps working and sends its data afterwards, so an
 * interval is live, sent later, or without data. Intervals before the registration are left out.
 */
export function connectivity(points: ResourcePointDto[], from: string, to: string, bucketSeconds: number, registeredAt: string): LinkPoint[] {
  const size = bucketSeconds * 1000;
  const start = Date.parse(from);
  const known = new Map(points.map((p) => [Math.round((Date.parse(p.bucketStart) - start) / size), p]));
  const list: LinkPoint[] = [];
  // The last interval is still open and is not judged.
  for (let i = 0; start + (i + 1) * size <= Date.parse(to); i++) {
    if (start + (i + 1) * size <= Date.parse(registeredAt)) continue;
    const p = known.get(i);
    list.push({ at: new Date(start + i * size).toISOString(), state: !p || p.samples === 0 ? 'none' : p.maxUploadDelaySeconds > LATE_SECONDS ? 'later' : 'live' });
  }
  return list;
}
