import { CampaignDto, RollbackRecordDto, TargetDto, WaveSummaryDto } from '../../core/api.models';
import { duration } from '../../core/format';
import { Segment } from '../../shared/widgets';
import { Cell, Stage, StageState } from '../../shared/widgets';

const RUNNING = ['Canary', 'InProgress', 'RollingBack', 'Paused'];
const SETTLED = ['Installed', 'Healthy'];
const count = (w: WaveSummaryDto | undefined, states: string[]): number => states.reduce((sum, s) => sum + (w?.byStatus[s] ?? 0), 0);

export const isRunning = (c: CampaignDto): boolean => RUNNING.includes(c.status);
export const isEditable = (c: CampaignDto): boolean => c.status === 'Draft' || c.status === 'Scheduled';
export const healthyTargets = (c: CampaignDto): number => c.waves.reduce((sum, w) => sum + (w.byStatus['Healthy'] ?? 0), 0);
export const groupNames = (c: CampaignDto): string => c.groups.map((g) => g.name).join(', ');
export const took = (from?: string | null, to?: string | null): string => (from && to ? duration((Date.parse(to) - Date.parse(from)) / 1000) : '');

/** Devices by what they mean to the reader: done, under way, waiting, failed, restored. */
export function outcome(c: CampaignDto): Segment[] {
  const all = (states: string[]) => c.waves.reduce((sum, w) => sum + count(w, states), 0);
  const segments: Segment[] = [
    { name: 'Successful', value: all(['Healthy']), tone: 'good' },
    { name: 'Updating', value: all(['Notified', 'Downloading', 'Verifying', 'Installing', 'Installed']), tone: 'info' },
    { name: 'Pending', value: all(['Pending']), tone: 'neutral' },
    { name: 'Failed', value: all(['Failed']), tone: 'critical' },
  ];
  const restored = all(['RolledBack']);
  const skipped = all(['Skipped']);
  // Nothing is under way any more once a deployment is over.
  if (c.completedAt) segments.splice(1, 2, ...segments.slice(1, 3).filter((s) => s.value > 0));
  if (restored) segments.push({ name: 'Restored', value: restored, tone: 'warning' });
  if (skipped) segments.push({ name: 'Skipped', value: skipped, tone: 'neutral' });
  return segments;
}

/** Where a deployment stands on its way: prepared, first devices, health check, all devices, complete. */
export function stagesOf(c: CampaignDto): Stage[] {
  const canary = c.waves.find((w) => w.wave === 'Canary');
  const full = c.waves.find((w) => w.wave === 'Full');
  const started = !!c.startedAt;
  const passed = !!c.canaryPassedAt;
  const back = c.status === 'RollingBack' || c.status === 'RolledBack';
  const stopped = back || c.status === 'Failed' || c.status === 'Cancelled';
  const done = c.status === 'Successful';
  const installed = count(canary, SETTLED);
  const restored = count(canary, ['RolledBack']);
  const reached = passed || (!!canary && canary.total > 0 && installed === canary.total);
  const brokenCanary = stopped && !passed && (c.latestHealth?.targetsFailed ?? count(canary, ['Failed'])) > 0;
  /** A stage that did not finish: undone by a rollback, or left where it was. */
  const left: StageState = back ? 'undone' : 'stopped';
  const live = (active: boolean): StageState => (active ? (c.status === 'Paused' ? 'paused' : 'active') : 'waiting');
  const share = (w: WaveSummaryDto | undefined, states: string[]) => (w && w.total > 0 ? (count(w, states) / w.total) * 100 : 0);

  const waiting = c.approvalRequired && c.approval?.status !== 'Approved';
  const prepared: Stage = { name: 'Prepared', state: started ? 'done' : stopped ? 'stopped' : waiting ? 'paused' : 'done', note: started ? 'Compatibility checked' : stopped ? 'Never started' : waiting ? 'Waiting for approval' : c.status === 'Scheduled' ? 'Scheduled' : 'Ready to start' };
  const first: Stage = {
    name: `${c.canaryPercent}% Canary`,
    state: reached ? 'done' : brokenCanary ? 'failed' : stopped ? (started ? left : 'waiting') : live(started),
    note: canary && restored > 0 ? `${restored} of ${canary.total} restored` : canary ? `${reached ? canary.total : installed} of ${canary.total} device${canary.total === 1 ? '' : 's'}` : 'First devices',
    percent: share(canary, SETTLED),
  };
  const health: Stage = {
    name: 'Health Check',
    state: passed ? 'done' : stopped ? (brokenCanary || !started ? 'waiting' : c.latestHealth?.verdict === 'Fail' || c.failureReason ? 'failed' : left) : live(started && reached),
    note: passed ? 'Passed' : stopped ? (brokenCanary ? 'Not reached' : started ? 'Not passed' : 'Waiting') : reached && started ? 'Watching the first devices' : 'Waiting',
    percent: c.latestHealth && c.healthWindowSeconds > 0 ? Math.min(100, (c.latestHealth.elapsedSeconds / c.healthWindowSeconds) * 100) : undefined,
  };
  const rest: Stage = {
    name: '100% Rollout',
    state: done ? 'done' : stopped ? (passed ? (c.failureReason ? 'failed' : left) : 'waiting') : live(passed),
    note: full && (passed || done) ? `${count(full, ['Healthy'])} of ${full.total} devices` : stopped ? 'Not reached' : 'Remaining devices',
    percent: share(full, ['Healthy']),
  };
  const last: Stage = back
    ? { name: c.status === 'RolledBack' ? 'Rolled Back' : 'Rolling Back', state: c.status === 'RolledBack' ? 'undone' : 'active', note: c.status === 'RolledBack' ? 'Previous version restored' : 'Restoring the previous version' }
    : { name: c.status === 'Cancelled' ? 'Cancelled' : c.status === 'Failed' ? 'Stopped' : 'Complete', state: done ? 'done' : c.status === 'Failed' ? 'failed' : stopped ? 'stopped' : 'waiting', note: done ? `In ${took(c.startedAt, c.completedAt)}` : '' };
  return [prepared, first, health, rest, last];
}

const at = (value?: string | null): string => (value ? new Intl.DateTimeFormat('en-GB', { hour: '2-digit', minute: '2-digit', second: '2-digit' }).format(new Date(value)) : '');

/** From the fault to a healthy fleet. */
export function recoveryOf(r: RollbackRecordDto): Stage[] {
  const over = r.status !== 'InProgress';
  const whole = r.status === 'Completed';
  return [
    r.triggerType === 'Auto' ? { name: 'Fault Detected', state: 'failed', note: at(r.detectedAt) } : { name: 'Rollback Requested', state: 'done', note: at(r.detectedAt) },
    { name: 'Deployment Stopped', state: 'done', note: at(r.detectedAt) },
    { name: 'Rollback Started', state: 'done', note: at(r.startedAt) },
    { name: 'Previous Version Restored', state: over ? (whole ? 'done' : 'failed') : 'active', note: `${r.devicesRolledBack} of ${r.devicesTotal} device${r.devicesTotal === 1 ? '' : 's'}`, percent: r.devicesTotal > 0 ? (r.devicesRolledBack / r.devicesTotal) * 100 : 0 },
    { name: 'Devices Healthy', state: whole ? 'done' : over ? 'failed' : 'waiting', note: over ? (whole ? at(r.completedAt) : `${r.devicesFailed} need attention`) : 'Waiting' },
  ];
}

const CELLS: Record<string, Pick<Cell, 'tone' | 'icon' | 'busy'> & { text: string }> = {
  Pending: { tone: 'neutral', icon: 'clock', text: 'Waiting' },
  Notified: { tone: 'info', icon: 'arrow-down', busy: true, text: 'Told to update' },
  Downloading: { tone: 'info', icon: 'arrow-down', busy: true, text: 'Downloading' },
  Verifying: { tone: 'info', icon: 'shield', busy: true, text: 'Checking the signature' },
  Installing: { tone: 'info', icon: 'package', busy: true, text: 'Installing' },
  Installed: { tone: 'info', icon: 'heart-pulse', busy: true, text: 'Installed, checking health' },
  Healthy: { tone: 'good', icon: 'check', text: 'Updated and healthy' },
  Failed: { tone: 'critical', icon: 'x', text: 'Failed' },
  RolledBack: { tone: 'warning', icon: 'undo', text: 'Previous version restored' },
  Skipped: { tone: 'neutral', icon: 'minus', text: 'Skipped' },
};

/** One cell for each device of a deployment; the first devices are named as such. */
export function cellsOf(targets: TargetDto[]): Cell[] {
  return [...targets]
    .sort((a, b) => a.wave.localeCompare(b.wave) || a.deviceName.localeCompare(b.deviceName))
    .map((t) => {
      const cell = CELLS[t.status];
      const canary = t.wave === 'Canary';
      return { id: t.id, name: t.deviceName, tone: canary && cell.tone === 'info' ? 'canary' : cell.tone, icon: cell.icon, busy: cell.busy, note: canary ? `${cell.text} (canary)` : cell.text, link: `/devices/${t.deviceId}` };
    });
}

/** The recorded steps of a deployment in plain words. */
const EVENTS: Record<string, { text: string; tone?: string }> = {
  'campaign.created': { text: 'Deployment created' }, 'campaign.updated': { text: 'Plan changed' },
  'campaign.approval_requested': { text: 'Approval requested' }, 'campaign.approved': { text: 'Approved by a second person', tone: 'good' }, 'campaign.approval_rejected': { text: 'Approval refused', tone: 'critical' },
  'campaign.started': { text: 'Deployment started', tone: 'info' }, 'campaign.canary_started': { text: 'Sent to the canary devices', tone: 'info' }, 'campaign.promoted': { text: 'Health check passed, sent to all devices', tone: 'good' },
  'campaign.paused': { text: 'Paused', tone: 'warning' }, 'campaign.resumed': { text: 'Resumed', tone: 'info' }, 'campaign.succeeded': { text: 'All devices updated', tone: 'good' }, 'campaign.failed': { text: 'Deployment stopped', tone: 'critical' },
  'campaign.cancelled': { text: 'Cancelled' }, 'campaign.rollback_started': { text: 'Rollback started', tone: 'warning' }, 'campaign.rollback_completed': { text: 'Previous version restored', tone: 'good' },
  'target.notified': { text: 'Device told to update' }, 'target.progress': { text: 'Device progress' }, 'target.skipped': { text: 'Device skipped' }, 'target.retried': { text: 'Sent again' }, 'target.rollback_sent': { text: 'Device told to restore the previous version', tone: 'warning' },
  'health.evaluated': { text: 'Health check' },
};

export const eventText = (type: string): string => EVENTS[type]?.text ?? type.replace(/[._]/g, ' ');
export const eventTone = (type: string): string => EVENTS[type]?.tone ?? '';
