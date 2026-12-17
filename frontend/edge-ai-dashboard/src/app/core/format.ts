import { Pipe, PipeTransform } from '@angular/core';

const DASH = '–';
const MINUTE = 60;
const HOUR = 3600;
const DAY = 86_400;

export function duration(seconds: number): string {
  if (seconds < 1) return `${Math.round(seconds * 1000)} ms`;
  if (seconds < MINUTE) return `${seconds < 10 ? seconds.toFixed(1) : Math.round(seconds)} s`;
  if (seconds < HOUR) return `${Math.floor(seconds / MINUTE)} min ${Math.round(seconds % MINUTE)} s`;
  if (seconds < DAY) return `${Math.floor(seconds / HOUR)} h ${Math.floor((seconds % HOUR) / MINUTE)} min`;
  return `${Math.floor(seconds / DAY)} d ${Math.floor((seconds % DAY) / HOUR)} h`;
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

/** Fixed decimals without "-0.000". */
export function fixed(value: number, digits: number): string {
  const text = value.toFixed(digits);
  return Number(text) === 0 ? (0).toFixed(digits) : text;
}

const FORMATS = {
  date: (v: string | number) => dateTime(String(v)),
  ago: (v: string | number) => relative(String(v)),
  bytes: (v: string | number) => bytes(Number(v)),
  count: (v: string | number) => compact(Number(v)),
  ms: (v: string | number) => milliseconds(Number(v)),
  duration: (v: string | number) => duration(Number(v)),
  percent: (v: string | number) => `${(Number(v) * 100).toFixed(Number(v) !== 0 && Math.abs(Number(v)) < 0.1 ? 2 : 1)}%`,
  two: (v: string | number) => fixed(Number(v), 2),
  three: (v: string | number) => fixed(Number(v), 3),
  words: (v: string | number) => words(String(v)),
};

/** {{ value | as: 'bytes' }}. Missing values show a dash. */
@Pipe({ name: 'as' })
export class AsPipe implements PipeTransform {
  transform(value: string | number | null | undefined, format: keyof typeof FORMATS): string {
    return value === null || value === undefined || value === '' ? DASH : FORMATS[format](value);
  }
}
