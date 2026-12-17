import { Injectable, Pipe, PipeTransform, effect, inject, signal } from '@angular/core';
import { HINDI } from './texts.hi';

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

  constructor() {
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

  /** The English text is the key; a text without a translation stays English. */
  text(english: string): string {
    return this.language() === 'hi' ? (HINDI[english] ?? english) : english;
  }
}

@Pipe({ name: 'tr', pure: false })
export class TranslatePipe implements PipeTransform {
  private readonly preferences = inject(Preferences);

  transform(english: string): string {
    return this.preferences.text(english);
  }
}
