import { NAVIGATION } from '../../layout/navigation';
import { ADAPTER_EXAMPLES, KNOWN_CAPABILITIES, MODES, RESULTS, dataLabel, executionLabel, modeLabel, parseFields, readingValue } from '../../core/registry.models';
import { HINDI } from '../../core/texts.hi';
import { REGISTRY_HINDI } from '../../core/texts.registry.hi';

describe('device registry', () => {
  it('names the three ways a device is reached', () => {
    expect(MODES.map((m) => modeLabel(m.value))).toEqual(['Edge agent', 'Protocol-connected device', 'External adapter']);
    expect(modeLabel('SOMETHING_NEW')).toBe('SOMETHING_NEW');
  });

  it('says where a model would run, and never invents a place', () => {
    expect(executionLabel({ integrationMode: 'NATIVE_EDGE_AGENT' })).toBe('Direct execution');
    expect(executionLabel({ integrationMode: 'PROTOCOL_CONNECTED_DEVICE', gatewayId: 'g1' })).toBe('Gateway execution');
    expect(executionLabel({ integrationMode: 'PROTOCOL_CONNECTED_DEVICE', gatewayId: null })).toBe('No execution path');
    expect(executionLabel({ integrationMode: 'EXTERNAL_ADAPTER_DEVICE' })).toBe('No execution path');
  });

  it('calls a device real only when data has arrived from it', () => {
    expect(dataLabel({ integrationMode: 'NATIVE_EDGE_AGENT', dataSource: 'Simulated' })).toBe('Simulation/test device');
    expect(dataLabel({ integrationMode: 'NATIVE_EDGE_AGENT', dataSource: 'System' })).toBe('Real device');
    expect(dataLabel({ integrationMode: 'NATIVE_EDGE_AGENT', dataSource: 'Unknown' })).toBe('No data yet');
    expect(dataLabel({ integrationMode: 'PROTOCOL_CONNECTED_DEVICE', dataSource: 'Unknown', lastCommunicationAt: null })).toBe('No data yet');
    expect(dataLabel({ integrationMode: 'PROTOCOL_CONNECTED_DEVICE', dataSource: 'Unknown', lastCommunicationAt: '2026-12-18T06:00:00Z' })).toBe('Real device');
  });

  it('shows a failed read as no value, never as zero', () => {
    const at = '2026-12-18T06:00:00Z';
    expect(readingValue({ metric: 't', dataType: 'number', number: 0, timestamp: at, quality: 'Bad' })).toBe('No value');
    expect(readingValue({ metric: 't', dataType: 'number', number: 0, unit: 'C', timestamp: at, quality: 'Good' })).toBe('0 C');
    expect(readingValue({ metric: 't', dataType: 'number', number: 21.5, unit: 'C', timestamp: at, quality: 'Good' })).toBe('21.5 C');
    expect(readingValue({ metric: 'door', dataType: 'boolean', flag: false, timestamp: at, quality: 'Good' })).toBe('Off');
    expect(readingValue({ metric: 'state', dataType: 'text', text: 'RUN', timestamp: at, quality: 'Uncertain' })).toBe('RUN');
    expect(readingValue({ metric: 'state', dataType: 'text', timestamp: at, quality: 'Good' })).toBe('No value');
  });

  it('reads the lines of a mapping in the order of the model input', () => {
    expect(parseFields('temperature, 0.1, 0, C\n\n pressure \nflow, 2')).toEqual([
      { metric: 'temperature', scale: 0.1, offset: 0, unit: 'C' },
      { metric: 'pressure', scale: 1, offset: 0, unit: null },
      { metric: 'flow', scale: 2, offset: 0, unit: null },
    ]);
  });

  it('names the line of a mapping that is wrong', () => {
    expect(parseFields('temperature, 0.1\npressure, fast')).toBe('Line 2 of the mapping is not "metric, scale, offset, unit".');
    expect(parseFields(', 1, 0')).toBe('Line 1 of the mapping is not "metric, scale, offset, unit".');
  });

  it('has an answer text for each of the five compatibility results', () => {
    expect(Object.keys(RESULTS).sort()).toEqual(['COMPATIBILITY_UNKNOWN', 'COMPATIBLE_WITH_WARNING', 'DIRECT_EXECUTION_SUPPORTED', 'GATEWAY_EXECUTION_REQUIRED', 'INCOMPATIBLE']);
    expect(RESULTS.COMPATIBILITY_UNKNOWN.tone).toBe('neutral');
  });

  it('keeps no password or key in the example settings of an adapter', () => {
    expect(JSON.stringify(ADAPTER_EXAMPLES)).not.toMatch(/password|token|apikey|api_key|"secret":\s*"[^"]+"/i);
  });

  it('has a Hindi text for every label of the registry', () => {
    const hindi = new Set([...Object.keys(REGISTRY_HINDI), ...Object.keys(HINDI)].map((k) => k.toLowerCase()));
    const english = [
      ...MODES.flatMap((m) => [m.label, m.text]),
      ...Object.values(RESULTS).flatMap((r) => [r.label, r.text]),
      ...KNOWN_CAPABILITIES.map((c) => c.label),
      ...NAVIGATION.flatMap((s) => s.items).filter((i) => ['/registry', '/projects', '/compatibility', '/errors'].some((link) => i.link.startsWith(link))).flatMap((i) => [i.label, ...(i.tab ? [i.tab] : [])]),
      'Direct execution', 'Gateway execution', 'No execution path', 'Real device', 'Simulation/test device', 'No data yet', 'Capability unknown',
    ];
    expect(english.filter((text) => !hindi.has(text.toLowerCase()))).toEqual([]);
  });

  it('has no empty Hindi text', () => expect(Object.entries(REGISTRY_HINDI).filter(([, hindi]) => !hindi.trim())).toEqual([]));
});
