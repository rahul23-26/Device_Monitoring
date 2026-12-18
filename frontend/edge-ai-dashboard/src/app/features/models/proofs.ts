import { VerificationCheckDto } from '../../core/api.models';

/** What each group of checks proves, by the beginning of the name that the platform gives them. */
const PROOFS: [RegExp, string, string][] = [
  [/^(package-|archive)/, 'The package is complete', 'The package was changed or is damaged'],
  [/^signature/, 'The signature is genuine', 'The signature is not valid'],
  [/^manifest/, 'The package description is unchanged', 'The package description was changed'],
  [/^file:/, 'All files are unchanged', 'A file was changed or is missing'],
  [/^extra-files/, 'No unknown files', 'There are unknown files in the package'],
];

export interface Proof {
  text: string;
  passed: boolean;
  /** Why it failed, as the platform reports it. */
  detail: string;
}

/** The checks of a package in plain words: one line for each question, however many files it has. */
export function proofs(checks: VerificationCheckDto[]): Proof[] {
  const list = PROOFS.map(([name, good, bad]) => {
    const group = checks.filter((c) => name.test(c.name));
    const failed = group.filter((c) => !c.passed);
    return { some: group.length > 0, text: failed.length ? bad : good, passed: failed.length === 0, detail: failed.map((c) => c.detail ?? '').filter(Boolean).join(' ') };
  }).filter((p) => p.some).map(({ text, passed, detail }) => ({ text, passed, detail }));
  const other = checks.filter((c) => !PROOFS.some(([name]) => name.test(c.name))).map((c) => ({ text: c.name, passed: c.passed, detail: c.passed ? '' : (c.detail ?? '') }));
  return [...list, ...other];
}
