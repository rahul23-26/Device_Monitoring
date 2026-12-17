import { InferencePointDto } from '../core/api.models';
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

/** Without the interval that is still being filled, which would look like a sudden drop. */
export function finished<T extends { bucketStart: string }>(points: T[], now = Date.now()): T[] {
  if (points.length < 3) return points;
  const start = (i: number) => Date.parse(points.at(i)!.bucketStart);
  return start(-1) + (start(1) - start(0)) > now ? points.slice(0, -1) : points;
}

export const times = (points: { bucketStart: string }[]): string[] => points.map((p) => p.bucketStart);

/** A bucket without inferences has no latency; it must not look like zero. */
export const latency = (points: InferencePointDto[]): Series[] => [
  { name: 'Average', values: points.map((p) => (p.inferences > 0 ? p.latencyAvgMs : null)) },
  { name: '95th percentile', values: points.map((p) => (p.inferences > 0 ? p.latencyP95Ms : null)) },
];
export const volume = (points: InferencePointDto[]): Series[] => [{ name: 'Requests', values: points.map((p) => p.inferences) }];
export const problems = (points: InferencePointDto[]): Series[] => [
  { name: 'Errors', values: points.map((p) => (p.inferences > 0 ? (p.failures / p.inferences) * 100 : null)) },
  { name: 'Anomalies', values: points.map((p) => (p.inferences > 0 ? (p.anomalies / p.inferences) * 100 : null)) },
];
