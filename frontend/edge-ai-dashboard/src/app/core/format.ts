import { Pipe, PipeTransform, inject } from '@angular/core';
import { Preferences } from './preferences.service';

const DASH = '–';
const MINUTE = 60;
const HOUR = 3600;
const DAY = 86_400;

const twoUnits = (big: number, bigUnit: string, small: number, smallUnit: string): string => `${big} ${bigUnit}${small > 0 ? ` ${small} ${smallUnit}` : ''}`;

export function duration(seconds: number): string {
  if (seconds < 1) return `${Math.round(seconds * 1000)} ms`;
  if (seconds < MINUTE) return `${seconds < 10 ? +seconds.toFixed(1) : Math.round(seconds)} s`;
  if (seconds < HOUR) return twoUnits(Math.floor(seconds / MINUTE), 'min', Math.floor(seconds % MINUTE), 's');
  if (seconds < DAY) return twoUnits(Math.floor(seconds / HOUR), 'h', Math.floor((seconds % HOUR) / MINUTE), 'min');
  return twoUnits(Math.floor(seconds / DAY), 'd', Math.floor((seconds % DAY) / HOUR), 'h');
}

export function bytes(value: number): string {
  const units = ['B', 'KB', 'MB', 'GB', 'TB'];
  let unit = 0;
  while (value >= 1024 && unit < units.length - 1) {
    value /= 1024;
    unit++;
  }
  return `${unit === 0 || value >= 100 ? Math.round(value) : value.toFixed(1)} ${units[unit]}`;
}

export function compact(value: number): string {
  return new Intl.NumberFormat('en', value >= 10_000 ? { notation: 'compact', maximumFractionDigits: 1 } : { maximumFractionDigits: 0 }).format(value);
}

export function milliseconds(value: number): string {
  return `${value < 10 ? value.toFixed(2) : value < 100 ? value.toFixed(1) : Math.round(value)} ms`;
}

/** "RolledBack" -> "Rolled back" */
export function words(value: string): string {
  const spaced = value.replace(/([a-z])([A-Z])/g, '$1 $2').replace(/[._]/g, ' ').toLowerCase();
  return spaced.charAt(0).toUpperCase() + spaced.slice(1);
}

const SENSOR_WORDS: Record<string, string> = { vib: 'vibration', temp: 'temperature', rms: 'RMS', cpu: 'CPU', mem: 'memory', net: 'network', rpm: 'RPM', hz: 'Hz', io: 'I/O', amp: 'amplitude', freq: 'frequency', std: 'deviation', avg: 'average', pct: '%', percent: '%', db: 'dB', mb: 'MB', kbps: 'kbit/s', rx: 'received', tx: 'sent' };

/** Name of a model input as a person would say it: "vib_kurtosis" -> "Vibration kurtosis" */
export function sensor(name: string): string {
  const text = name.split(/[_\s.]+/).map((w) => SENSOR_WORDS[w.toLowerCase()] ?? w).join(' ');
  return text.charAt(0).toUpperCase() + text.slice(1);
}

/** What a state code means to the reader, where the code alone does not say it. */
const LABELS: Record<string, string> = {
  DeploymentInProgress: 'Updating', InProgress: 'Rolling out', Canary: 'Canary running', Pass: 'Passed', Fail: 'Failed', Undecided: 'Checking', None: 'Normal',
  Uploaded: 'Needs packaging', Packaged: 'Needs signing', Signed: 'Needs verification', Verified: 'Ready to release', Released: 'Ready to deploy', Deprecated: 'Retired',
  Registered: 'Waiting for agent', Provisioning: 'Connecting', Decommissioned: 'Retired',
  Onnx: 'ONNX', Tflite: 'TensorFlow Lite',
};

export const label = (state: string): string => LABELS[state] ?? words(state);

/** Messages that need a whole new sentence. */
const SENTENCES: Record<string, string> = {
  'Campaign rolled back before the device was commanded.': 'This device never received the new version.',
  'Speed, p95': 'Speed of 95% of all samples',
};

/** Messages of the platform in the words of the console: "1 canary target(s) failed" -> "1 canary device failed". Names in quotation marks stay as they are. */
export function plain(text: string | null | undefined): string {
  return SENTENCES[text ?? ''] ?? (text ?? '').split(/((?<!\w)'[^']*'(?!\w))/).map((part, i) => (i % 2 ? part : reword(part))).join('').trim();
}

function reword(text: string): string {
  return text
    .replace(/\bdeployment campaign/gi, (match) => match.slice(0, 'deployment'.length))
    .replace(/\bcampaign/g, 'deployment')
    .replace(/\bCampaign/g, 'Deployment')
    .replace(/(?<!% )\brollout/g, 'deployment')
    .replace(/(?<!% )\bRollout/g, 'Deployment')
    .replace(/\btarget(?=s?\b)/g, 'device')
    .replace(/\bTarget(?=s?\b)/g, 'Device')
    .replace(/(?<![\d.])(\d+)((?: [A-Za-z][\w-]*)+)\(s\)/g, (_, count: string, noun: string) => count + noun + (count === '1' ? '' : 's'))
    .replace(/\(s\)/g, 's')
    .replace(/(?<![\d/])(\d+)\/(\d+)(?![\d/])/g, '$1 of $2')
    .replace(/(\d) %/g, '$1%')
    .replace(/\s*\{[^{}]*\}/g, '')
    .replace(/\bin 0\.0 s\b/g, 'in less than 0.1 s')
    .replace(/\bSLA\b/g, 'time limit')
    .replace(/\bp95\b/gi, '95th percentile');
}

export function relative(value: string, now = Date.now()): string {
  const seconds = Math.round((now - Date.parse(value)) / 1000);
  const size = Math.abs(seconds);
  if (size < 5) return 'just now';
  const text = size < MINUTE ? `${size} s` : size < HOUR ? `${Math.floor(size / MINUTE)} min` : size < DAY ? `${Math.floor(size / HOUR)} h` : `${Math.floor(size / DAY)} d`;
  return seconds >= 0 ? `${text} ago` : `in ${text}`;
}

export function dateTime(value: string): string {
  return new Intl.DateTimeFormat('en-GB', { day: '2-digit', month: 'short', year: 'numeric', hour: '2-digit', minute: '2-digit', second: '2-digit' }).format(new Date(value));
}

export const clock = (value: string): string => new Intl.DateTimeFormat('en-GB', { hour: '2-digit', minute: '2-digit', second: '2-digit' }).format(new Date(value));

/** Fixed decimals without "-0.000". */
export function fixed(value: number, digits: number): string {
  const text = value.toFixed(digits);
  return Number(text) === 0 ? (0).toFixed(digits) : text;
}

const FORMATS = {
  date: (v: string | number) => dateTime(String(v)),
  ago: (v: string | number) => relative(String(v)),
  time: (v: string | number) => clock(String(v)),
  bytes: (v: string | number) => bytes(Number(v)),
  count: (v: string | number) => compact(Number(v)),
  ms: (v: string | number) => milliseconds(Number(v)),
  duration: (v: string | number) => duration(Number(v)),
  percent: (v: string | number) => `${(Number(v) * 100).toFixed(Number(v) !== 0 && Math.abs(Number(v)) < 0.1 ? 2 : 1)}%`,
  two: (v: string | number) => fixed(Number(v), 2),
  three: (v: string | number) => fixed(Number(v), 3),
  words: (v: string | number) => words(String(v)),
  label: (v: string | number) => label(String(v)),
  plain: (v: string | number) => plain(String(v)),
};

/** Formats whose result is a text in a language, not a figure. */
const TEXTS = new Set<keyof typeof FORMATS>(['ago', 'words', 'label', 'plain']);

/** {{ value | as: 'bytes' }}. Missing values show a dash. Texts appear in the chosen language, and "3 min ago" moves on with the page. */
@Pipe({ name: 'as', pure: false })
export class AsPipe implements PipeTransform {
  private readonly preferences = inject(Preferences);
  private last?: { value: string | number; format: keyof typeof FORMATS; text: string };

  transform(value: string | number | null | undefined, format: keyof typeof FORMATS): string {
    if (value === null || value === undefined || value === '') return DASH;
    if (TEXTS.has(format)) return this.preferences.text(FORMATS[format](value));
    if (this.last?.value !== value || this.last.format !== format) this.last = { value, format, text: FORMATS[format](value) };
    return this.last.text;
  }
}
