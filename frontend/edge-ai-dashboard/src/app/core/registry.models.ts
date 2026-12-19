// Types of the universal device registry API (api/registry, api/projects, api/integration, api/compatibility, api/errors).
// Written by hand next to the generated api.models.ts; a null field means "nobody has supplied it", never an empty value.

export type IntegrationMode = 'NATIVE_EDGE_AGENT' | 'PROTOCOL_CONNECTED_DEVICE' | 'EXTERNAL_ADAPTER_DEVICE';
export type CapabilitySource = 'Discovered' | 'Manufacturer' | 'Administrator' | 'Unverified';
export type CompatibilityResult = 'DIRECT_EXECUTION_SUPPORTED' | 'GATEWAY_EXECUTION_REQUIRED' | 'COMPATIBLE_WITH_WARNING' | 'INCOMPATIBLE' | 'COMPATIBILITY_UNKNOWN';

export interface DeviceTypeDto { id: string; categoryId: string; code: string; name: string; defaultIntegrationMode: IntegrationMode; description?: string | null; isActive: boolean; deviceCount: number }
export interface DeviceCategoryDto { id: string; code: string; name: string; description?: string | null; sortOrder: number; isActive: boolean; types: DeviceTypeDto[] }
export interface ManufacturerDto { id: string; name: string; website?: string | null; notes?: string | null; deviceCount: number }
export interface ProjectDto { id: string; code: string; name: string; customer?: string | null; description?: string | null; organisationId?: string | null; isActive: boolean; deviceCount: number; createdAt: string }
export interface ProjectMembershipDto { projectId: string; projectCode: string; projectName: string; site?: string | null; location?: string | null }
export interface RelatedDeviceDto { relationshipId: string; deviceId: string; deviceCode: string; name: string; type: 'Gateway' | 'PartOf'; integrationMode: IntegrationMode; status: string }
export interface CapabilityDto { name: string; value: string; source: CapabilitySource; recordedAt: string }

export interface ConnectionDto {
  adapterKey: string; gatewayDeviceId?: string | null; state: string; connectedSince?: string | null; lastReadingAt?: string | null; lastErrorAt?: string | null; lastErrorCode?: string | null;
  reconnects: number; readErrors: number; timeouts: number; samplingGaps: number; readingsPublished: number; badReadings: number; updatedAt: string;
}

export interface RegistryDeviceDto {
  id: string; deviceCode: string; name: string; integrationMode: IntegrationMode; status: string; health: string;
  categoryId?: string | null; category?: string | null; deviceTypeId?: string | null; deviceType?: string | null; manufacturerId?: string | null; manufacturer?: string | null;
  modelNumber?: string | null; serialNumber?: string | null; firmwareVersion?: string | null; connectionType?: string | null; location?: string | null; operatingSystem?: string | null;
  dataSource: string; lastCommunicationAt?: string | null; registeredAt: string; gatewayId?: string | null; gatewayName?: string | null; childCount: number;
}

export interface RegistryDeviceDetailDto {
  device: RegistryDeviceDto; projects: ProjectMembershipDto[]; parents: RelatedDeviceDto[]; children: RelatedDeviceDto[]; capabilities: CapabilityDto[]; protocols: string[]; connection?: ConnectionDto | null;
}

export interface AdapterDto { key: string; name: string; protocol: string; family: string; mode: IntegrationMode; supportsDiscovery: boolean; supportsIdentification: boolean; version: string; description: string }
export interface IntegrationEntryDto { key: string; name: string; family: string; availability: 'Included' | 'NotIncluded'; note: string; adapter?: AdapterDto | null }
export interface AdapterCatalogueDto { entries: IntegrationEntryDto[]; secretNames: string[] }
export interface ConfigurationProblemDto { field: string; message: string }
export interface AdapterConfigurationDto { deviceId: string; adapterKey: string; adapterName: string; settings: unknown; pollIntervalSeconds: number; enabled: boolean; keepOriginalPayload: boolean; updatedAt: string; problems: ConfigurationProblemDto[] }
export interface ReadingDto { metric: string; dataType: string; number?: number | null; flag?: boolean | null; text?: string | null; unit?: string | null; timestamp: string; quality: 'Good' | 'Uncertain' | 'Bad'; detail?: string | null; protocol?: string | null; gatewayId?: string | null }
export interface ErrorDetailDto { category: string; severity: string; code: string; message: string; originalError: string }
export interface ConnectionTestDto { connected: boolean; elapsedMs: number; identity?: { manufacturer?: string | null; model?: string | null; serialNumber?: string | null; firmwareVersion?: string | null } | null; readings: ReadingDto[]; diagnostics?: Record<string, string> | null; error?: ErrorDetailDto | null }
export interface DiscoveryResultDto { capabilities: CapabilityDto[]; notes: string[] }
export interface InputFieldDto { metric: string; scale: number; offset: number; unit?: string | null; minimum?: number | null; maximum?: number | null }
export interface InputMappingDto { id: string; deviceId: string; modelId: string; modelName: string; modelInput: string; fields: InputFieldDto[]; maxAgeSeconds: number; updatedAt: string; problems: string[] }

export interface HealthMetricDto { name: string; value?: number | null; text?: string | null; unit?: string | null; at?: string | null; source: string }
export interface GatewayHealthDto { connectedDevices: number; readByGateway?: number | null; mqttStatus?: string | null; modelRuntimeStatus?: string | null; bufferedItems?: number | null; lastSyncAt?: string | null; devices: { deviceId: string; deviceCode: string; name: string; connectionState?: string | null; lastReadingAt?: string | null }[] }
export interface DeviceHealthViewDto {
  deviceId: string; name: string; integrationMode: IntegrationMode; status: string; health: string; lastCommunicationAt?: string | null; dataSource: string;
  metrics: HealthMetricDto[]; connection?: ConnectionDto | null; gateway?: GatewayHealthDto | null; latestReadings: ReadingDto[]; notAvailable: string[];
  history: { recordedAt: string; health: string; metrics: Record<string, unknown>; detail?: string | null }[];
}

export interface PlatformErrorDto {
  id: string; kind: 'device' | 'adapter'; projectId?: string | null; deviceId?: string | null; deviceName?: string | null; deviceCategory?: string | null; deviceType?: string | null; gatewayId?: string | null; modelId?: string | null;
  deploymentId?: string | null; component: string; category: string; severity: string; errorCode: string; originalError: string; message: string; occurredAt: string; lastOccurredAt: string; occurrences: number;
  correlationId: string; resolution: 'Open' | 'Acknowledged' | 'Resolved'; resolvedAt?: string | null; adapterKey?: string | null;
  /** Resolved by the device itself (its agent repaired it or it went away), not by a person. */
  fixedAutomatically?: boolean;
}
export interface ErrorSummaryDto { open: number; critical: number; error: number; warning: number; info: number; acknowledged: number }

export interface CompatibilityCheckDto { check: string; outcome: 'Pass' | 'Warning' | 'Fail' | 'Unknown'; reason: string }
export interface DeviceCompatibilityDto {
  modelVersionId: string; modelName: string; modelVersion: string; deviceId: string; deviceCode: string; deviceName: string; integrationMode: IntegrationMode; result: CompatibilityResult;
  executionPath: 'None' | 'Direct' | 'Gateway'; executionDeviceId?: string | null; executionDeviceName?: string | null; checks: CompatibilityCheckDto[]; evaluatedAt: string;
}

export interface ModelTensorDto { ordinal: number; name: string; elementType: string; shape?: (number | string | null)[] | null; kind: string }
export interface ModelInspectionDto {
  modelVersionId: string; format: string; inspected: boolean; irVersion?: number | null; producerName?: string | null; producerVersion?: string | null; domain?: string | null; graphName?: string | null; description?: string | null;
  opsets?: { domain: string; version: number }[] | null; operators?: { domain: string; type: string; count: number }[] | null; nodeCount?: number | null; initializerCount?: number | null; initializerElements?: number | null;
  externalFiles?: string[] | null; properties?: Record<string, string> | null; extractedAt?: string | null; inputs: ModelTensorDto[]; outputs: ModelTensorDto[];
  validation: { check: string; outcome: string; detail: string; validatedAt: string }[];
}

// ------------------------------------------------------------------ the words the screens use

export const MODES: { value: IntegrationMode; label: string; text: string }[] = [
  { value: 'NATIVE_EDGE_AGENT', label: 'Edge agent', text: 'Runs the Edge AI agent and can execute models itself.' },
  { value: 'PROTOCOL_CONNECTED_DEVICE', label: 'Protocol-connected device', text: 'Cannot run the agent. It is read over an industrial protocol such as Modbus.' },
  { value: 'EXTERNAL_ADAPTER_DEVICE', label: 'External adapter', text: 'Cannot run the agent. It is read through its own interface, such as HTTP or MQTT.' },
];

export const modeLabel = (mode: string): string => MODES.find((m) => m.value === mode)?.label ?? mode;

/** Where a model for this device would run. A device without the agent and without a gateway has no place to run one. */
export function executionLabel(d: { integrationMode: string; gatewayId?: string | null }): string {
  return d.integrationMode === 'NATIVE_EDGE_AGENT' ? 'Direct execution' : d.gatewayId ? 'Gateway execution' : 'No execution path';
}

/** Real device, simulation, or not known yet. A device read through an adapter is real once a reading has arrived. */
export function dataLabel(d: { integrationMode: string; dataSource: string; lastCommunicationAt?: string | null }): string {
  if (d.dataSource === 'Simulated') return 'Simulation/test device';
  if (d.dataSource === 'System' || d.dataSource === 'Mqtt') return 'Real device';
  return d.integrationMode !== 'NATIVE_EDGE_AGENT' && d.lastCommunicationAt ? 'Real device' : 'No data yet';
}

export const RESULTS: Record<CompatibilityResult, { label: string; tone: string; text: string }> = {
  DIRECT_EXECUTION_SUPPORTED: { label: 'Direct execution', tone: 'good', text: 'The device can run this model itself.' },
  GATEWAY_EXECUTION_REQUIRED: { label: 'Gateway execution', tone: 'info', text: 'The device cannot run a model. Its gateway can run it for this device.' },
  COMPATIBLE_WITH_WARNING: { label: 'Compatible with warning', tone: 'warning', text: 'It can run, but read the warnings first.' },
  INCOMPATIBLE: { label: 'Incompatible', tone: 'critical', text: 'It cannot run. The failed checks say why.' },
  COMPATIBILITY_UNKNOWN: { label: 'Compatibility unknown', tone: 'neutral', text: 'A fact needed to decide is not known. Nothing is assumed.' },
};

/** Capabilities the compatibility check reads. A missing one is shown as "Capability unknown". */
export const KNOWN_CAPABILITIES: { name: string; label: string }[] = [
  { name: 'local_ai_execution', label: 'Can run models itself' },
  { name: 'architecture', label: 'Processor architecture' },
  { name: 'operating_system', label: 'Operating system' },
  { name: 'memory_mb', label: 'Memory (MB)' },
  { name: 'storage_free_mb', label: 'Free storage (MB)' },
  { name: 'runtimes', label: 'Model runtimes' },
  { name: 'onnxruntime_version', label: 'ONNX Runtime version' },
  { name: 'execution_providers', label: 'Execution providers' },
];

export function readingValue(r: ReadingDto): string {
  if (r.quality === 'Bad') return 'No value';
  if (r.number !== null && r.number !== undefined) return `${Number.isInteger(r.number) ? r.number : r.number.toFixed(3).replace(/0+$/, '').replace(/\.$/, '')}${r.unit ? ' ' + r.unit : ''}`;
  if (r.flag !== null && r.flag !== undefined) return r.flag ? 'On' : 'Off';
  return r.text ?? 'No value';
}

/** Settings an adapter starts with. They show the shape; addresses are examples to replace. */
export const ADAPTER_EXAMPLES: Record<string, object> = {
  'modbus-tcp': { host: '192.168.1.50', port: 502, unitId: 1, points: [{ metric: 'temperature', table: 'holding', address: 0, dataType: 'int16', scale: 0.1, unit: 'C' }] },
  'http-json': { url: 'http://192.168.1.60/api/status', auth: 'none', points: [{ metric: 'voltage', path: 'data.voltage', unit: 'V' }] },
  'mqtt-json': { host: '192.168.1.10', port: 1883, topics: [{ topic: 'plant/line1/sensor7', points: [{ metric: 'temperature', path: 't', unit: 'C' }] }] },
};

/** "temperature, 0.1, 0, C" per line. Returns the fields, or the sentence that says which line is wrong. */
export function parseFields(text: string): InputFieldDto[] | string {
  const fields: InputFieldDto[] = [];
  const lines = text.split('\n').map((l) => l.trim()).filter(Boolean);
  for (const [index, line] of lines.entries()) {
    const [metric, scale = '1', offset = '0', unit = ''] = line.split(',').map((p) => p.trim());
    const s = Number(scale || '1');
    const o = Number(offset || '0');
    if (!metric || !Number.isFinite(s) || !Number.isFinite(o)) {
      return `Line ${index + 1} of the mapping is not "metric, scale, offset, unit".`;
    }
    fields.push({ metric, scale: s, offset: o, unit: unit || null });
  }
  return fields;
}
