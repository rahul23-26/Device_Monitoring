import { CampaignDto, HealthSnapshotDto } from '../../core/api.models';
import { duration, milliseconds, plain } from '../../core/format';

export interface CanaryCheck {
  name: string;
  measured: string;
  limit: string;
  /** Skipped: the check had not finished when the deployment was stopped. */
  state: 'Pass' | 'Fail' | 'Undecided' | 'Skipped';
}

const rate = (value: number): string => `${(value * 100).toFixed(1)}%`;

/** Each figure of a health check beside its limit. The platform stops at the first failed check, so later ones may be unfinished. */
export function canaryChecks(c: Pick<CampaignDto, 'minInferenceSamples' | 'maxErrorRate' | 'maxP95LatencyMs' | 'healthWindowSeconds'>, h: HealthSnapshotDto): CanaryCheck[] {
  const over = h.elapsedSeconds >= c.healthWindowSeconds;
  const reached = (ok: boolean): CanaryCheck['state'] => (ok ? 'Pass' : h.verdict === 'Undecided' ? 'Undecided' : over ? 'Fail' : 'Skipped');
  const within = (ok: boolean): CanaryCheck['state'] => (h.inferenceCount === 0 ? reached(false) : ok ? 'Pass' : 'Fail');
  const checks: CanaryCheck[] = [
    { name: 'Devices healthy', measured: `${h.targetsHealthy} of ${h.targetsTotal}`, limit: 'All', state: h.targetsFailed > 0 ? 'Fail' : reached(h.targetsHealthy === h.targetsTotal) },
    { name: 'Inference error rate', measured: rate(h.errorRate), limit: `≤ ${rate(c.maxErrorRate)}`, state: within(h.errorRate <= c.maxErrorRate) },
    { name: 'Response time (95th percentile)', measured: milliseconds(h.p95LatencyMs), limit: `≤ ${c.maxP95LatencyMs} ms`, state: within(h.p95LatencyMs <= c.maxP95LatencyMs) },
    { name: 'Inferences observed', measured: String(h.inferenceCount), limit: `≥ ${c.minInferenceSamples}`, state: reached(h.inferenceCount >= c.minInferenceSamples) },
    { name: 'Time observed', measured: duration(h.elapsedSeconds), limit: duration(c.healthWindowSeconds), state: reached(over) },
  ];
  if (h.verdict === 'Fail' && checks.every((x) => x.state !== 'Fail')) {
    // The platform also checks the share of anomalies, and sends it only as text: "Anomaly rate 100 % exceeds limit 50 %."
    const [, name, measured, limit] = /^(.+?) ([\d.,]+ ?\S*) exceeds limit ([\d.,]+%?)/.exec(plain(h.reason)) ?? ['', 'Model output', plain(h.reason), ''];
    checks.unshift({ name, measured, limit: limit ? `≤ ${limit}` : '–', state: 'Fail' });
  }
  return checks;
}
