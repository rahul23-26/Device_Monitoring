import { NgTemplateOutlet } from '@angular/common';
import { ChangeDetectionStrategy, Component, computed, inject, input } from '@angular/core';
import { Router } from '@angular/router';
import { TranslatePipe } from '../../core/preferences.service';
import { NAVIGATION, locate } from '../../layout/navigation';
import { Icon } from '../../shared/icons';

/** A piece of one line of a reply: plain, bold or code text, or a link to a page of this console. */
export interface Span {
  text: string;
  bold?: boolean;
  code?: boolean;
  link?: string;
}

/** A paragraph (its lines), a bullet list or a numbered list. */
export interface Block {
  kind: 'p' | 'ul' | 'ol';
  lines: Span[][];
}

const INLINE = /\*\*(.+?)\*\*|`([^`\n]+)`|\[([^\]\n]+)\]\(([^)\s]+)\)/g;
const BULLET = /^\s*[-*•]\s+(.*)$/;
const NUMBERED = /^\s*\d{1,2}[.)]\s+(.*)$/;

/** Only an address inside this console is a link: never another site, a script or a protocol-relative address. */
export function consoleLink(target: string): string | null {
  return /^\/(?!\/)[A-Za-z0-9/_\-?=&.%]*$/.test(target) ? target : null;
}

/** First parts of the console's addresses: a path that starts with one of them is a page of this console. */
const SECTIONS = [...new Set([...NAVIGATION.flatMap((s) => s.items.map((i) => i.link.split('/')[1])), 'help', 'account', 'notifications'].filter(Boolean))];
const BARE_PATH = new RegExp(`(?<![\\w.:/])/(?:${SECTIONS.join('|')})(?:/[A-Za-z0-9_-]+)*`, 'g');

/** Plain text, with every console address in it written out (for example /models/upload) made a link. */
function plain(text: string): Span[] {
  const out: Span[] = [];
  let last = 0;
  for (const m of text.matchAll(BARE_PATH)) {
    if (m.index > last) out.push({ text: text.slice(last, m.index) });
    out.push({ text: m[0], link: m[0] });
    last = m.index + m[0].length;
  }
  if (last < text.length) out.push({ text: text.slice(last) });
  return out;
}

/** The bold, code and link parts of one line. Anything else, HTML included, stays text. */
export function spans(line: string): Span[] {
  const out: Span[] = [];
  let last = 0;
  for (const m of line.matchAll(INLINE)) {
    if (m.index > last) out.push(...plain(line.slice(last, m.index)));
    if (m[1] !== undefined) out.push({ text: m[1], bold: true });
    else if (m[2] !== undefined) {
      const path = new RegExp(`^${BARE_PATH.source}$`).test(m[2]) ? m[2] : null;
      out.push(path ? { text: m[2], link: path } : { text: m[2], code: true });
    } else {
      const link = consoleLink(m[4]);
      out.push(link ? { text: m[3], link } : { text: m[3] });
    }
    last = m.index + m[0].length;
  }
  if (last < line.length) out.push(...plain(line.slice(last)));
  return out;
}

const RECORD = /^\/(devices|registry|deployments|models)\/[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}(?:[/?]|$)/i;

/** The name of the page at a console address: its menu entry, or the kind of record it shows. */
export function pageName(link: string, text?: string): string {
  const path = link.split(/[?#]/)[0];
  const record = RECORD.exec(path)?.[1];
  if (record) {
    const kind = record === 'deployments' ? 'Deployment' : record === 'models' ? 'Model' : 'Device';
    return text && text !== link ? text : kind;
  }
  const item = NAVIGATION.flatMap((s) => s.items).find((i) => i.link === path);
  return item?.label ?? locate(path)?.item.label ?? (text && text !== link ? text : path);
}

/** The pages a reply points to, once each, to offer them as buttons under it. */
export function pagesOf(parsed: Block[], max = 3): { link: string; label: string }[] {
  const seen = new Map<string, string>();
  for (const s of parsed.flatMap((b) => b.lines.flat())) {
    if (s.link && !seen.has(s.link)) seen.set(s.link, pageName(s.link, s.text));
  }
  return [...seen].slice(0, max).map(([link, label]) => ({ link, label }));
}

/** The blocks of a reply: blank lines end a paragraph, "- " lines make a list, "1. " lines a numbered one. */
export function blocks(text: string): Block[] {
  const out: Block[] = [];
  let current: Block | null = null;
  for (const raw of text.replace(/\r/g, '').split('\n')) {
    const line = raw.trimEnd();
    if (!line.trim()) {
      current = null;
      continue;
    }
    const bullet = BULLET.exec(line);
    const numbered = bullet ? null : NUMBERED.exec(line);
    const kind: Block['kind'] = bullet ? 'ul' : numbered ? 'ol' : 'p';
    const content = (bullet ?? numbered)?.[1] ?? line.trim();
    if (!current || current.kind !== kind) {
      current = { kind, lines: [] };
      out.push(current);
    }
    current.lines.push(spans(content));
  }
  return out;
}

/** Shows a reply of the assistant. The text is never put into the page as HTML. */
@Component({
  selector: 'app-chat-text',
  template: `
    <ng-template #inline let-line>@for (s of line; track $index) {@if (s.link) {<a [href]="s.link" (click)="go($event, s.link)">{{ s.text }}</a>} @else if (s.bold) {<strong>{{ s.text }}</strong>} @else if (s.code) {<code>{{ s.text }}</code>} @else {<span>{{ s.text }}</span>}}</ng-template>
    @for (b of parsed(); track $index) {
      @switch (b.kind) {
        @case ('ul') {<ul>@for (line of b.lines; track $index) {<li><ng-container [ngTemplateOutlet]="inline" [ngTemplateOutletContext]="{ $implicit: line }" /></li>}</ul>}
        @case ('ol') {<ol>@for (line of b.lines; track $index) {<li><ng-container [ngTemplateOutlet]="inline" [ngTemplateOutletContext]="{ $implicit: line }" /></li>}</ol>}
        @default {<p>@for (line of b.lines; track $index; let first = $first) {@if (!first) {<br />}<ng-container [ngTemplateOutlet]="inline" [ngTemplateOutletContext]="{ $implicit: line }" />}</p>}
      }
    }
    @if (pages().length) {
      <div class="pages">@for (p of pages(); track p.link) {<a class="page" [href]="p.link" (click)="go($event, p.link)">{{ p.label | tr }}<app-icon name="arrow-right" [size]="14" /></a>}</div>
    }
  `,
  styles: `
    :host { display: block; }
    p, ul, ol { margin: 0 0 8px; }
    :host > :last-child { margin-bottom: 0; }
    ul, ol { padding-left: 20px; display: grid; gap: 3px; }
    code { font-family: var(--mono); font-size: 12.5px; background: var(--sunken); padding: 1px 5px; border-radius: 5px; }
    a { color: var(--accent); font-weight: 600; text-decoration: underline; text-underline-offset: 2px; }
    .pages { display: flex; flex-wrap: wrap; gap: 6px; margin-top: 10px; }
    .page { display: inline-flex; align-items: center; gap: 6px; padding: 6px 12px; border-radius: 999px; background: var(--accent); color: var(--on-accent); font-size: 12.5px; text-decoration: none; }
    .page:hover { background: var(--accent-hover); text-decoration: none; }
  `,
  imports: [NgTemplateOutlet, Icon, TranslatePipe],
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class ChatText {
  private readonly router = inject(Router);
  readonly text = input.required<string>();
  readonly parsed = computed(() => blocks(this.text()));
  /** Every page the reply points to, as a button: one click moves there. */
  readonly pages = computed(() => pagesOf(this.parsed()));

  /** Opens the page inside the console, without reloading it. */
  go(event: MouseEvent, link: string): void {
    if (event.ctrlKey || event.metaKey || event.shiftKey || event.button !== 0) return;
    event.preventDefault();
    void this.router.navigateByUrl(link);
  }
}
