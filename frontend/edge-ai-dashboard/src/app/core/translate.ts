export type Translate = (english: string) => string;

const CACHE_SIZE = 5000;
const literal = (pattern: string): string => pattern.replace(/[.+?^${}()|[\]\\]/g, '\\$&').replace(/#/g, '([\\d.,]+)').replace(/\*/g, '(.+?)');

/**
 * Looks texts up in a dictionary whose keys are the English texts. Texts with numbers or names in them are found by a pattern:
 * "# of # devices" or "Delete *". The pattern with the most fixed letters wins, and names inside it are looked up as well.
 */
export function translator(texts: Record<string, string>, patterns: [string, string][]): Translate {
  const exact = new Map(Object.entries(texts).map(([english, translated]) => [english.toLowerCase(), translated]));
  const composed = patterns
    .map(([english, translated]) => ({ test: new RegExp(`^${literal(english)}$`, 'i'), translated, weight: english.replace(/[#*]/g, '').length }))
    .sort((a, b) => b.weight - a.weight);
  const cache = new Map<string, string>();

  const find = (text: string): string => {
    const known = exact.get(text.toLowerCase());
    if (known !== undefined) return known;
    for (const { test, translated } of composed) {
      const parts = test.exec(text);
      if (parts) return translated.replace(/\$(\d)/g, (_, n: string) => lookup(parts[Number(n)] ?? ''));
    }
    return text;
  };

  const lookup: Translate = (text) => {
    const cached = cache.get(text);
    if (cached !== undefined) return cached;
    if (cache.size >= CACHE_SIZE) cache.clear();
    const translated = find(text);
    cache.set(text, translated);
    return translated;
  };
  return lookup;
}
