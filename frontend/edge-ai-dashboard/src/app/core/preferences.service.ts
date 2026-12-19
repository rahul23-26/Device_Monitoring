import { Injectable, Pipe, PipeTransform, effect, inject, signal } from '@angular/core';
import { Translate, translator } from './translate';

export type Language = 'en' | 'hi';
export type Theme = 'light' | 'dark';

const stored = (key: string) => localStorage.getItem(`edgeai.${key}`);

/** Language and theme of this browser. */
@Injectable({ providedIn: 'root' })
export class Preferences {
  readonly language = signal<Language>(stored('language') === 'hi' ? 'hi' : 'en');
  readonly theme = signal<Theme>((stored('theme') as Theme | null) ?? (globalThis.matchMedia?.('(prefers-color-scheme: dark)').matches ? 'dark' : 'light'));
  /** The menu at the left: full width with labels, or icons only. */
  readonly sidebar = signal<'open' | 'collapsed'>(stored('sidebar') === 'collapsed' ? 'collapsed' : 'open');

  private readonly hindi = signal<Translate | null>(null);
  private loading?: Promise<void>;

  constructor() {
    effect(() => {
      if (this.language() === 'hi') void this.ready();
    });
    effect(() => localStorage.setItem('edgeai.sidebar', this.sidebar()));
    effect(() => {
      document.documentElement.lang = this.language();
      localStorage.setItem('edgeai.language', this.language());
    });
    effect(() => {
      document.documentElement.dataset['theme'] = this.theme();
      localStorage.setItem('edgeai.theme', this.theme());
    });
  }

  /** Loads the texts of the chosen language; the English ones are part of the pages. */
  ready(): Promise<void> {
    if (this.language() === 'en' || this.hindi()) return Promise.resolve();
    // The texts of the device registry and of automatic training are in files of their own; a text in both keeps the wording of the main file.
    return (this.loading ??= Promise.all([import('./texts.hi'), import('./texts.registry.hi'), import('./texts.training.hi')]).then(
      ([{ HINDI, HINDI_PATTERNS }, { REGISTRY_HINDI }, { TRAINING_HINDI, TRAINING_PATTERNS }]) =>
        this.hindi.set(translator({ ...TRAINING_HINDI, ...REGISTRY_HINDI, ...HINDI }, [...HINDI_PATTERNS, ...TRAINING_PATTERNS])),
      () => void (this.loading = undefined),
    ));
  }

  /** The English text is the key; a text without a translation stays English. */
  text(english: string): string {
    return this.language() === 'hi' ? (this.hindi()?.(english) ?? english) : english;
  }
}

@Pipe({ name: 'tr', pure: false })
export class TranslatePipe implements PipeTransform {
  private readonly preferences = inject(Preferences);

  transform(english: string): string {
    return this.preferences.text(english);
  }
}
