import { HINDI, HINDI_PATTERNS } from './texts.hi';
import { translator } from './translate';

describe('translation', () => {
  const tr = translator(
    { Devices: 'डिवाइस', 'Automatic rollback': 'स्वचालित रोलबैक' },
    [['# of # devices', '$2 में से $1 डिवाइस'], ['Delete *', '$1 हटाएँ'], ['Switch On: *', 'चालू करें: $1'], ["Deployment '*' failed", "परिनियोजन '$1' विफल"], ["Deployment '*' failed again", "परिनियोजन '$1' फिर विफल"]],
  );

  it('finds a text in any spelling of capital letters', () => expect([tr('Devices'), tr('devices')]).toEqual(['डिवाइस', 'डिवाइस']));
  it('keeps a text it does not know', () => expect(tr('Pump monitoring')).toBe('Pump monitoring'));
  it('puts numbers and names where the language wants them', () => {
    expect(tr('3 of 10 devices')).toBe('10 में से 3 डिवाइस');
    expect(tr('Delete demo-plant')).toBe('demo-plant हटाएँ');
    expect(tr("Deployment 'Costs $1' failed")).toBe("परिनियोजन 'Costs $1' विफल");
  });
  it('translates a known text inside another one', () => expect(tr('Switch On: Automatic rollback')).toBe('चालू करें: स्वचालित रोलबैक'));
  it('prefers the pattern with more fixed text', () => expect(tr("Deployment 'A' failed again")).toBe("परिनियोजन 'A' फिर विफल"));

  it('uses every number and name of the English text in Hindi', () => {
    const uneven = HINDI_PATTERNS.filter(([english, hindi]) => (english.match(/[#*]/g) ?? []).some((_, i) => !hindi.includes(`$${i + 1}`)));
    expect(uneven).toEqual([]);
  });
  it('has no empty Hindi text', () => expect(Object.entries(HINDI).filter(([, hindi]) => !hindi.trim())).toEqual([]));
});
