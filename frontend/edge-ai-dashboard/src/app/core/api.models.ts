// Generated from openapi.json by scripts/generate-api-types.mjs. Do not edit.

export interface ActiveDeploymentDto {
  campaignId: string;
  campaignName: string;
  campaignStatus: CampaignStatus;
  targetId: string;
  targetStatus: TargetStatus;
  modelVersionId: string;
  updatedAt: string;
}

export type ActorType = 'User' | 'Device' | 'System';

export interface AddGroupDevicesRequest {
  deviceIds: string[];
}

export interface AgentConfiguration {
  windowSeconds: number;
  uploadIntervalSeconds: number;
  heartbeatIntervalSeconds: number;
  resourceSampleIntervalSeconds: number;
  bufferMaxMb: number;
  anomalyThreshold: number;
  sensorSource: string;
  sensorRateHz: number;
  simulation?: SimulationSwitches | null;
  /** While in the future, the device uploads its readings for training (started from the Training Data tab). */
  collectTrainingUntil?: string | null;
}

export interface AgentEndpoints {
  apiBaseUrl: string;
  mqttHost: string;
  mqttPort: number;
  mqttTls: boolean;
}

export interface AgentMeResponse {
  deviceId: string;
  deviceCode: string;
  serverTime: string;
  configuration: AgentConfiguration;
  expectedModelVersionId?: string | null;
  signingKeys: TrustedKey[];
  certificateExpiresAt: string;
}

export interface AssistantStatusDto {
  enabled: boolean;
  configured: boolean;
  model: string | null;
  provider: string;
}

export interface AssistantFinding {
  title: string;
  detail: string;
  severity: 'info' | 'warning' | 'critical';
}

export interface AssistantAnswerDto {
  id: string;
  kind: string;
  entityType: string | null;
  entityId: string | null;
  verdict: string;
  summary: string;
  findings: AssistantFinding[];
  actions: string[];
  confidence: 'low' | 'medium' | 'high';
  model: string;
  inputTokens: number;
  outputTokens: number;
  costUsd: number;
  durationMs: number;
  cached: boolean;
  createdAt: string;
}

export interface AssistantChatMessage {
  role: 'user' | 'assistant';
  content: string;
}

export interface AssistantChatRequest {
  messages: AssistantChatMessage[];
  language?: string | null;
  page?: string | null;
}

export interface AssistantChatReplyDto {
  id: string;
  reply: string;
  suggestions: string[];
  model: string;
  inputTokens: number;
  outputTokens: number;
  costUsd: number;
  durationMs: number;
  createdAt: string;
}

export interface AssistantSpendDto {
  requests: number;
  inputTokens: number;
  outputTokens: number;
  costUsd: number;
}

export interface AiUsageDto {
  from: string;
  to: string;
  currency: string;
  cloudPer1000Inferences: number;
  transferPerGb: number;
  edgeDevicePerMonth: number;
  inferences: number;
  devices: number;
  edgeCost: number;
  cloudCost: number;
  saved: number;
  models: AiUsageRowDto[];
  assistant: AssistantSpendDto;
}

export interface AiUsageRowDto {
  modelId: string;
  modelName: string;
  modelVersionId: string;
  version: string;
  devices: number;
  inferences: number;
  failures: number;
  anomalies: number;
  latencyAvgMs: number;
  rawBytes: number;
  uploadedBytes: number;
  edgeTransferCost: number;
  cloudCost: number;
}

export interface AnomalyReviewDto {
  id: string;
  deviceId: string;
  deviceCode: string;
  deviceName: string;
  modelId: string;
  modelName: string;
  modelVersionId: string;
  version: string;
  windowStart: string;
  windowEnd: string;
  inferenceCount: number;
  anomalyCount: number;
  maxScore?: number | null;
  status: ReviewStatus;
  note?: string | null;
  reviewedByName?: string | null;
  reviewedAt?: string | null;
  createdAt: string;
}

export interface AnomalySample {
  ts: string;
  score: number;
}

export interface ApprovalDecisionRequest {
  comment?: string | null;
}

export interface ApprovalDto {
  id: string;
  action: string;
  entityType: string;
  entityId: string;
  summary: string;
  status: ApprovalStatus;
  requestedBy: string;
  requestedByName: string;
  requestedAt: string;
  requestComment?: string | null;
  decidedBy?: string | null;
  decidedByName?: string | null;
  decidedAt?: string | null;
  decisionComment?: string | null;
}

export type ApprovalStatus = 'Pending' | 'Approved' | 'Rejected' | 'Withdrawn';

export interface AssignGroupsRequest {
  deviceGroupIds: string[];
}

export interface AuditLogDto {
  id: number;
  occurredAt: string;
  actorType: ActorType;
  userId?: string | null;
  username?: string | null;
  deviceId?: string | null;
  action: string;
  entityType?: string | null;
  entityId?: string | null;
  outcome: AuditOutcome;
  ipAddress?: string | null;
  requestId?: string | null;
  details?: string | null;
}

export type AuditOutcome = 'Success' | 'Denied' | 'Failed';

export interface AuthResponse {
  accessToken: string;
  expiresAt: string;
  refreshToken: string;
  refreshExpiresAt: string;
  user: CurrentUserDto;
}

export interface CampaignDto {
  id: string;
  name: string;
  description?: string | null;
  modelVersionId: string;
  modelId: string;
  modelName: string;
  version: string;
  status: CampaignStatus;
  canaryPercent: number;
  healthWindowSeconds: number;
  maxErrorRate: number;
  maxP95LatencyMs: number;
  minInferenceSamples: number;
  autoRollback: boolean;
  offlineGraceMinutes: number;
  scheduledAt?: string | null;
  startedAt?: string | null;
  canaryStartedAt?: string | null;
  canaryPassedAt?: string | null;
  completedAt?: string | null;
  failureReason?: string | null;
  groups: CampaignGroupDto[];
  targetsTotal: number;
  waves: WaveSummaryDto[];
  latestHealth?: HealthSnapshotDto | null;
  latestRollbackId?: string | null;
  createdBy: string;
  createdAt: string;
  updatedAt: string;
  approvalRequired: boolean;
  approval?: ApprovalDto | null;
}

export interface CampaignGroupDto {
  id: string;
  name: string;
}

export type CampaignStatus = 'Draft' | 'Scheduled' | 'InProgress' | 'Canary' | 'Successful' | 'Failed' | 'RollingBack' | 'RolledBack' | 'Cancelled' | 'Paused';

export type CertificateStatus = 'Active' | 'Revoked' | 'Expired';

export interface ChangePasswordRequest {
  currentPassword: string;
  newPassword: string;
}

export interface CompatibilityDto {
  deviceClasses: DeviceClassCompatibilityDto[];
  groups: GroupCompatibilityDto[];
}

export type ConfigValueType = 'String' | 'Integer' | 'Decimal' | 'Boolean' | 'Json';

export interface CreateCampaignRequest {
  name: string;
  description?: string | null;
  modelVersionId: string;
  deviceGroupIds: string[];
  canaryPercent?: number | null;
  healthWindowSeconds?: number | null;
  maxErrorRate?: number | null;
  maxP95LatencyMs?: number | null;
  minInferenceSamples?: number | null;
  autoRollback?: boolean;
  offlineGraceMinutes?: number | null;
  scheduledAt?: string | null;
}

export interface CreateDeviceGroupRequest {
  name: string;
  description?: string | null;
}

export interface CreateEnrollmentTokenRequest {
  deviceClassId: string;
  deviceGroupId?: string | null;
  description?: string | null;
  ttlHours?: number;
}

export interface CreateModelRequest {
  name: string;
  description?: string | null;
  taskType: string;
}

export interface CreateOrganisationRequest {
  code: string;
  name: string;
}

export interface CreateRoleRequest {
  name: string;
  description?: string | null;
  permissions: string[];
}

export interface CreateUserRequest {
  username: string;
  email: string;
  fullName: string;
  roles: string[];
  password?: string | null;
  organisationId?: string | null;
}

export interface CreatedUserDto {
  user: UserDto;
  temporaryPassword: string;
}

export interface CurrentUserDto {
  id: string;
  username: string;
  email: string;
  fullName: string;
  roles: string[];
  permissions: string[];
  organisationId?: string | null;
}

export interface DashboardDto {
  from: string;
  to: string;
  generatedAt: string;
  kpis: DashboardKpisDto;
  transferSavings: TransferSavingsDto;
  devicesByHealth: Record<string, number>;
  activeDriftAlerts: number;
  trend: InferencePointDto[];
  /** True: only data of devices with a real source. */
  realOnly?: boolean;
  /** Inferences of the period by origin, whatever the filter. */
  sources?: InferenceSourcesDto;
}

export interface DashboardKpisDto {
  totalDevices: number;
  onlineDevices: number;
  offlineDevices: number;
  totalModels: number;
  activeModelVersions: number;
  activeDeployments: number;
  successfulDeployments: number;
  failedDeployments: number;
  averageInferenceLatencyMs: number;
  totalInferenceRequests: number;
  modelErrorRate: number;
  resourceUtilization: ResourceUtilizationDto;
}

export type DeliveryStatus = 'Pending' | 'Delivered' | 'Failed';

export interface DeployCommand {
  campaignId: string;
  targetId: string;
  packageId: string;
  versionId: string;
  downloadUrl: string;
  sha256: string;
  sizeBytes: number;
  healthCheckMaxLatencyMs: number;
}

export interface DeploymentProgress {
  campaignId: string;
  targetId: string;
  status: string;
  errorCode?: string | null;
  message?: string | null;
  healthCheckLatencyMs?: number | null;
  activeVersionId?: string | null;
  at: string;
}

export type DeploymentWave = 'Canary' | 'Full';

export interface DeviceCaDto {
  chainPem: string;
  subject: string;
  notAfter: string;
  activeCertificates: number;
  revokedCertificates: number;
}

export interface DeviceCertificateDto {
  id: string;
  serialNumber: string;
  thumbprintSha256: string;
  subject: string;
  notBefore: string;
  notAfter: string;
  status: CertificateStatus;
  issuedAt: string;
  revokedAt?: string | null;
  revocationReason?: string | null;
}

export interface DeviceClassCompatibilityDto {
  id: string;
  code: string;
  name: string;
  isTargeted: boolean;
  isCompatible: boolean;
  reason?: string | null;
  deviceCount: number;
}

export interface DeviceClassDto {
  id: string;
  code: string;
  name: string;
  architecture: string;
  supportedFormats: ModelFormat[];
  minMemoryMb: number;
  supportsLocalPythonRuntime: boolean;
  description?: string | null;
  deviceCount: number;
}

export interface DeviceClassRefDto {
  id: string;
  code: string;
  name: string;
}

export interface DeviceCommand {
  type: string;
  commandId: string;
  issuedAt: string;
  deploy?: DeployCommand | null;
  rollback?: RollbackCommand | null;
  config?: AgentConfiguration | null;
}

export interface DeviceCommandBatch {
  commands: DeviceCommand[];
}

export interface DeviceConfigurationResultDto {
  deviceId: string;
  configuration: AgentConfiguration;
  commandId: string;
  issuedAt: string;
}

export interface DeviceDeploymentDto {
  campaignId: string;
  campaignName: string;
  campaignStatus: CampaignStatus;
  modelVersionId: string;
  modelName: string;
  version: string;
  wave: DeploymentWave;
  status: TargetStatus;
  lastError?: string | null;
  healthCheckLatencyMs?: number | null;
  notifiedAt?: string | null;
  installedAt?: string | null;
  healthyAt?: string | null;
  failedAt?: string | null;
  rolledBackAt?: string | null;
  updatedAt: string;
}

export interface DeviceDetailDto {
  id: string;
  deviceCode: string;
  name: string;
  deviceClassId: string;
  deviceClassCode: string;
  deviceClassName: string;
  location?: string | null;
  status: DeviceStatus;
  health: DeviceHealth;
  lastSeenAt?: string | null;
  agentVersion?: string | null;
  osVersion?: string | null;
  ipAddress?: string | null;
  currentModelVersionId?: string | null;
  currentModelName?: string | null;
  currentModelVersion?: string | null;
  groups: DeviceGroupRefDto[];
  hardwareInfo: JsonElement;
  configuration: AgentConfiguration;
  certificate?: DeviceCertificateDto | null;
  lastTelemetry?: DeviceResourceSnapshotDto | null;
  activeDeployment?: ActiveDeploymentDto | null;
  registeredAt: string;
  updatedAt: string;
  lastHeartbeatAt?: string | null;
  dataSource?: DeviceDataSource;
  testFaults?: boolean;
  hostname?: string | null;
  project?: string | null;
  decommissionedAt?: string | null;
}

export interface DeviceGroupDto {
  id: string;
  name: string;
  description?: string | null;
  deviceCount: number;
  statusBreakdown: Record<string, number>;
  healthBreakdown: Record<string, number>;
  createdAt: string;
  updatedAt: string;
}

export interface DeviceGroupRefDto {
  id: string;
  name: string;
}

export type DeviceHealth = 'Unknown' | 'Healthy' | 'Degraded' | 'Unhealthy';

export interface DeviceHealthDto {
  deviceId: string;
  status: DeviceStatus;
  health: DeviceHealth;
  online: boolean;
  lastSeenAt?: string | null;
  offlineAfterSeconds: number;
  resources?: DeviceResourceSnapshotDto | null;
  activeDeployment?: ActiveDeploymentDto | null;
  certificate?: DeviceCertificateDto | null;
  serverTime: string;
}

export interface DeviceMetricsDto {
  deviceId: string;
  deviceCode: string;
  deviceName: string;
  summary: InferenceSummaryDto;
}

export interface DeviceResourceSnapshotDto {
  collectedAt: string;
  cpuPercent: number;
  memoryUsedMb: number;
  memoryTotalMb: number;
  diskUsedMb: number;
  diskTotalMb: number;
  temperatureC?: number | null;
  uptimeSeconds: number;
  bufferedItems: number;
}

export interface DeviceSample {
  sampleId: string;
  collectedAt: string;
  cpuPercent: number;
  memoryUsedMb: number;
  memoryTotalMb: number;
  diskUsedMb: number;
  diskTotalMb: number;
  temperatureC?: number | null;
  uptimeSeconds: number;
  networkRxBytes: number;
  networkTxBytes: number;
  bufferedItems: number;
  agentVersion: string;
  modelVersionId?: string | null;
}

/** Registered: added in the console, agent never connected. Provisioning: agent enrolled, first heartbeat pending. Decommissioned: retired (soft delete). */
export type DeviceStatus = 'Online' | 'Offline' | 'Maintenance' | 'DeploymentInProgress' | 'Error' | 'Registered' | 'Provisioning' | 'Decommissioned';

export interface DeviceSummaryDto {
  id: string;
  deviceCode: string;
  name: string;
  deviceClassId: string;
  deviceClassCode: string;
  location?: string | null;
  status: DeviceStatus;
  health: DeviceHealth;
  lastSeenAt?: string | null;
  agentVersion?: string | null;
  currentModelVersionId?: string | null;
  currentModelVersion?: string | null;
  groups: DeviceGroupRefDto[];
  registeredAt: string;
  currentModelName?: string | null;
  ipAddress?: string | null;
  lastHeartbeatAt?: string | null;
  dataSource?: DeviceDataSource;
  testFaults?: boolean;
  usage?: DeviceUsageDto | null;
  hostname?: string | null;
  project?: string | null;
  decommissionedAt?: string | null;
}

export type DeviceDataSource = 'Unknown' | 'System' | 'Mqtt' | 'Simulated';

/** Newest resource sample of a device, in percent. */
export interface DeviceUsageDto {
  collectedAt: string;
  cpuPercent: number;
  memoryPercent: number;
  diskPercent: number;
}

export type EnvironmentMode = 'Unknown' | 'NoDevices' | 'Real' | 'Simulation' | 'Mixed';

export interface DatabaseStateDto {
  connected: boolean;
  server?: string | null;
  name?: string | null;
  latencyMs?: number | null;
}

export interface BrokerStateDto {
  enabled: boolean;
  connected: boolean;
  since?: string | null;
}

export interface DeviceConnectionsDto {
  total: number;
  online: number;
  realOnline: number;
  simulatedOnline: number;
  unknownOnline: number;
  lastHeartbeatAt?: string | null;
}

/** GET system/environment: what is connected, and whether the online devices send real or generated data. */
export interface EnvironmentDto {
  mode: EnvironmentMode;
  /** Absent while the database is not reachable: the setting cannot be read then. */
  simulationAllowed?: boolean | null;
  database: DatabaseStateDto;
  broker: BrokerStateDto;
  devices?: DeviceConnectionsDto | null;
  serverTime: string;
}

export interface InferenceSourcesDto {
  real: number;
  simulated: number;
  unlabelled: number;
}

export interface DeviceTelemetryBatch {
  samples: DeviceSample[];
}

export interface DeviceTelemetryDto {
  deviceId: string;
  deviceCode: string;
  from: string;
  to: string;
  bucketSeconds: number;
  summary: InferenceSummaryDto;
  inference: InferencePointDto[];
  resources: ResourcePointDto[];
}

export interface DeviceTransferDto {
  deviceId: string;
  deviceCode: string;
  deviceName: string;
  savings: TransferSavingsDto;
}

export interface DeviceValidationDto {
  deviceId: string;
  deviceCode: string;
  deviceName: string;
  deviceClassCode: string;
  status: DeviceStatus;
  currentModelVersionId?: string | null;
  isCompatible: boolean;
  reason?: string | null;
}

export interface DocumentDto {
  id: string;
  entityType: string;
  entityId: string;
  fileName: string;
  contentType: string;
  sizeBytes: number;
  checksumSha256: string;
  description?: string | null;
  uploadedByName: string;
  uploadedAt: string;
}

export interface DownloadLinkDto {
  url: string;
  expiresAt: string;
  sha256: string;
  sizeBytes: number;
  packageId: string;
}

export type DriftLevel = 'None' | 'Warning' | 'Critical';

export interface DriftMetricDto {
  modelId: string;
  modelName: string;
  modelVersionId: string;
  version: string;
  deviceId?: string | null;
  deviceCode?: string | null;
  featureName: string;
  psi: number;
  meanShiftZ: number;
  baselineMean: number;
  observedMean: number;
  baselineStd: number;
  observedStd: number;
  sampleCount: number;
  level: DriftLevel;
  windowStart: string;
  windowEnd: string;
  computedAt: string;
}

export interface EnrollmentTokenCreatedDto {
  id: string;
  token: string;
  expiresAt: string;
  details: EnrollmentTokenDto;
}

export interface EnrollmentTokenDto {
  id: string;
  deviceClassId: string;
  deviceClassCode: string;
  deviceGroupId?: string | null;
  deviceGroupName?: string | null;
  description?: string | null;
  state: EnrollmentTokenState;
  expiresAt: string;
  usedAt?: string | null;
  usedByDeviceId?: string | null;
  revokedAt?: string | null;
  createdBy: string;
  createdAt: string;
}

export type EnrollmentTokenState = 'Active' | 'Used' | 'Expired' | 'Revoked';

export interface ErrorAnalysisDto {
  from: string;
  to: string;
  totalFailures: number;
  errorRate: number;
  byCode: ErrorGroupDto[];
  byDevice: ErrorSourceDto[];
  byVersion: ErrorSourceDto[];
}

export interface ErrorGroupDto {
  code: string;
  count: number;
  sampleMessage?: string | null;
  devices: number;
  lastSeenAt: string;
}

export interface ErrorSample {
  code: string;
  message: string;
  count: number;
}

export interface ErrorSourceDto {
  id: string;
  name: string;
  failures: number;
  inferences: number;
  errorRate: number;
}

export interface EvaluationCheck {
  name: string;
  limit: string;
  measured: string;
  passed: boolean;
}

export interface EvaluationDto {
  id: string;
  modelVersionId: string;
  version: string;
  dataset: string;
  sampleCount: number;
  passed: boolean;
  metrics: EvaluationMetrics;
  checks: EvaluationCheck[];
  createdAt: string;
}

export interface EvaluationMetrics {
  auc?: number | null;
  precision?: number | null;
  recall?: number | null;
  f1?: number | null;
  falseAlarmRate?: number | null;
  latencyP50Ms: number;
  latencyP95Ms: number;
  loadMs: number;
  failedSamples: number;
  meanScoreNormal?: number | null;
  meanScoreAnomalous?: number | null;
  threshold: number;
}

export interface FeatureStats {
  count: number;
  mean: number;
  std: number;
  min: number;
  max: number;
  histogramCounts: number[];
}

export interface GroupCompatibilityDto {
  id: string;
  name: string;
  deviceCount: number;
  compatibleDeviceCount: number;
}

export interface HardwareInfo {
  architecture: string;
  cpuCount: number;
  memoryTotalMb: number;
  diskTotalMb: number;
  model?: string | null;
}

export interface HealthSnapshotDto {
  verdict: HealthVerdict;
  reason: string;
  targetsTotal: number;
  targetsHealthy: number;
  targetsFailed: number;
  targetsPending: number;
  inferenceCount: number;
  failureCount: number;
  errorRate: number;
  p95LatencyMs: number;
  elapsedSeconds: number;
  evaluatedAt: string;
}

export type HealthVerdict = 'Undecided' | 'Pass' | 'Fail';

export interface Heartbeat {
  agentVersion: string;
  uptimeSeconds: number;
  currentVersionId?: string | null;
  bufferedItems: number;
  at: string;
}

export interface HistoryEntryDto {
  id: number;
  campaignId: string;
  targetId?: string | null;
  eventType: string;
  fromStatus?: string | null;
  toStatus?: string | null;
  actorType: ActorType;
  actorId?: string | null;
  details?: JsonElement | null;
  occurredAt: string;
}

export type IFormFile = string;

export interface InferencePointDto {
  bucketStart: string;
  inferences: number;
  failures: number;
  anomalies: number;
  errorRate: number;
  latencyAvgMs: number;
  latencyP95Ms: number;
  latencyMaxMs: number;
  rawBytes: number;
  uploadedBytes: number;
}

export interface InferenceSummaryDto {
  inferences: number;
  failures: number;
  anomalies: number;
  errorRate: number;
  latencyAvgMs: number;
  latencyP95Ms: number;
  latencyMaxMs: number;
  transferSavings: TransferSavingsDto;
}

export interface InferenceTelemetryBatch {
  windows: InferenceWindow[];
}

export interface InferenceWindow {
  batchId: string;
  modelVersionId: string;
  windowStart: string;
  windowEnd: string;
  inferenceCount: number;
  successCount: number;
  failureCount: number;
  anomalyCount: number;
  latencyAvgMs: number;
  latencyP50Ms: number;
  latencyP95Ms: number;
  latencyMaxMs: number;
  bytesRawInput: number;
  bytesUploaded: number;
  inputStats?: Record<string, FeatureStats> | null;
  errorSamples?: ErrorSample[] | null;
  anomalySamples?: AnomalySample[] | null;
}

export interface JobStatusDto {
  name: string;
  description: string;
  intervalSeconds: number;
  lastRunAt?: string | null;
  lastDurationMs?: number | null;
  runs: number;
  failures: number;
  lastError?: string | null;
  lastFailureAt?: string | null;
  lastResult?: string | null;
}

export type JsonElement = unknown;

export interface LoginRequest {
  username: string;
  password: string;
}

export interface ModelDto {
  id: string;
  name: string;
  description?: string | null;
  taskType: string;
  status: ModelStatus;
  versionCount: number;
  latestVersion?: string | null;
  createdAt: string;
  updatedAt: string;
}

export type ModelFormat = 'Onnx' | 'Tflite';

export type ModelStatus = 'Active' | 'Archived';

export interface ModelTelemetryDto {
  modelId: string;
  modelName: string;
  from: string;
  to: string;
  bucketSeconds: number;
  summary: InferenceSummaryDto;
  versions: VersionMetricsDto[];
  series: InferencePointDto[];
}

export interface ModelVersionDto {
  id: string;
  modelId: string;
  modelName: string;
  version: string;
  format: ModelFormat;
  status: ModelVersionStatus;
  inputs: TensorSpecDto[];
  outputs: TensorSpecDto[];
  hasBaselineStats: boolean;
  originalFileName: string;
  fileSizeBytes: number;
  checksumSha256: string;
  releaseNotes?: string | null;
  targetDeviceClasses: DeviceClassRefDto[];
  currentPackage?: PackageSummaryDto | null;
  latestSignature?: SignatureDto | null;
  createdAt: string;
  updatedAt: string;
  releasedAt?: string | null;
}

export type ModelVersionStatus = 'Uploaded' | 'Packaged' | 'Signed' | 'Verified' | 'Released' | 'Deprecated' | 'Revoked';

export interface NotificationDto {
  id: string;
  type: string;
  severity: NotificationSeverity;
  title: string;
  message: string;
  entityType?: string | null;
  entityId?: string | null;
  isRead: boolean;
  createdAt: string;
}

export type NotificationSeverity = 'Info' | 'Warning' | 'Critical';

export interface OrganisationDto {
  id: string;
  code: string;
  name: string;
  isActive: boolean;
  userCount: number;
  deviceCount: number;
  groupCount: number;
  createdAt: string;
}

export interface PackageSummaryDto {
  id: string;
  manifestSha256: string;
  packageSha256: string;
  sizeBytes: number;
  isCurrent: boolean;
  createdAt: string;
}

export interface PagedResultOfAnomalyReviewDto {
  items: AnomalyReviewDto[];
  page: number;
  pageSize: number;
  totalCount: number;
  totalPages?: number;
}

export interface PagedResultOfApprovalDto {
  items: ApprovalDto[];
  page: number;
  pageSize: number;
  totalCount: number;
  totalPages?: number;
}

export interface PagedResultOfAuditLogDto {
  items: AuditLogDto[];
  page: number;
  pageSize: number;
  totalCount: number;
  totalPages?: number;
}

export interface PagedResultOfCampaignDto {
  items: CampaignDto[];
  page: number;
  pageSize: number;
  totalCount: number;
  totalPages?: number;
}

export interface PagedResultOfDeviceSummaryDto {
  items: DeviceSummaryDto[];
  page: number;
  pageSize: number;
  totalCount: number;
  totalPages?: number;
}

export interface PagedResultOfEnrollmentTokenDto {
  items: EnrollmentTokenDto[];
  page: number;
  pageSize: number;
  totalCount: number;
  totalPages?: number;
}

export interface PagedResultOfModelDto {
  items: ModelDto[];
  page: number;
  pageSize: number;
  totalCount: number;
  totalPages?: number;
}

export interface PagedResultOfNotificationDto {
  items: NotificationDto[];
  page: number;
  pageSize: number;
  totalCount: number;
  totalPages?: number;
}

export interface PagedResultOfRollbackRecordDto {
  items: RollbackRecordDto[];
  page: number;
  pageSize: number;
  totalCount: number;
  totalPages?: number;
}

export interface PagedResultOfTargetDto {
  items: TargetDto[];
  page: number;
  pageSize: number;
  totalCount: number;
  totalPages?: number;
}

export interface PagedResultOfUserDto {
  items: UserDto[];
  page: number;
  pageSize: number;
  totalCount: number;
  totalPages?: number;
}

export interface PagedResultOfWebhookDeliveryDto {
  items: WebhookDeliveryDto[];
  page: number;
  pageSize: number;
  totalCount: number;
  totalPages?: number;
}

export interface PermissionDto {
  code: string;
  description?: string | null;
}

export interface ProblemDetails {
  type?: string | null;
  title?: string | null;
  status?: number | null;
  detail?: string | null;
  instance?: string | null;
}

export interface RefreshRequest {
  refreshToken: string;
}

export interface RegisterDeviceRequest {
  enrollmentToken: string;
  deviceCode: string;
  name: string;
  deviceClassCode: string;
  csrPem: string;
  agentVersion: string;
  osVersion: string;
  hardware: HardwareInfo;
}

export interface RegisterDeviceResponse {
  deviceId: string;
  deviceCode: string;
  certificatePem: string;
  caChainPem: string;
  certificateExpiresAt: string;
  endpoints: AgentEndpoints;
  signingKeys: TrustedKey[];
  configuration: AgentConfiguration;
  serverTime: string;
}

export interface RenewCertificateRequest {
  csrPem: string;
}

export interface RenewedCertificateDto {
  deviceId: string;
  certificatePem: string;
  caChainPem: string;
  certificateExpiresAt: string;
  certificate: DeviceCertificateDto;
}

export interface ReportInfoDto {
  name: string;
  title: string;
  description: string;
}

export interface ResetPasswordResponse {
  temporaryPassword: string;
}

export interface ResourcePointDto {
  bucketStart: string;
  cpuPercent: number;
  memoryPercent: number;
  diskPercent: number;
  temperatureC?: number | null;
  bufferedItems: number;
  samples: number;
  maxUploadDelaySeconds: number;
}

export interface ResourceUtilizationDto {
  cpuPercent: number;
  memoryPercent: number;
  diskPercent: number;
  devicesReporting: number;
}

export interface ReviewDecisionRequest {
  decision: ReviewStatus;
  note?: string | null;
}

export interface ReviewQualityDto {
  modelVersionId: string;
  modelName: string;
  version: string;
  open: number;
  confirmed: number;
  falseAlarms: number;
  precision?: number | null;
}

export type ReviewStatus = 'Open' | 'Confirmed' | 'FalseAlarm';

export interface RevokeCertificateRequest {
  reason: string;
}

export interface RevokeVersionRequest {
  reason: string;
}

export interface RoleDto {
  id: string;
  name: string;
  description?: string | null;
  isSystem: boolean;
  permissions: string[];
  userCount: number;
}

export interface RollbackCommand {
  campaignId: string;
  targetId: string;
  toVersionId: string;
  reason: string;
}

export interface RollbackDetailDto {
  record: RollbackRecordDto;
  targets: TargetDto[];
}

export interface RollbackRecordDto {
  id: string;
  campaignId: string;
  campaignName: string;
  triggerType: RollbackTrigger;
  triggerReason: string;
  fromVersionId: string;
  fromVersion: string;
  toVersionId?: string | null;
  toVersion?: string | null;
  detectedAt: string;
  startedAt: string;
  completedAt?: string | null;
  durationMs?: number | null;
  devicesTotal: number;
  devicesRolledBack: number;
  devicesFailed: number;
  status: RollbackStatus;
  initiatedBy?: string | null;
  slaSeconds: number;
  withinSla?: boolean | null;
}

export interface RollbackRequest {
  reason: string;
}

export type RollbackStatus = 'InProgress' | 'Completed' | 'PartiallyCompleted' | 'Failed';

export type RollbackTrigger = 'Auto' | 'Manual';

export interface SaveWebhookConnectorRequest {
  name: string;
  url: string;
  events: string[];
  isEnabled?: boolean;
}

export interface SetDeviceStatusRequest {
  maintenance: boolean;
  reason?: string | null;
}

export interface SetPermissionsRequest {
  permissions: string[];
}

export interface SetRolesRequest {
  roles: string[];
}

export interface SignatureDto {
  id: string;
  algorithm: string;
  keyId: string;
  signedAt: string;
  verificationStatus: SignatureVerificationStatus;
  verifiedAt?: string | null;
  verificationDetail?: string | null;
}

export type SignatureVerificationStatus = 'Pending' | 'Verified' | 'Failed';

export interface SigningKeyDto {
  keyId: string;
  publicKeyPem: string;
  isActive: boolean;
  createdAt?: string | null;
}

export interface SimulationSwitches {
  disconnected: boolean;
  cpuSpike: boolean;
  inferenceErrorRate: number;
  featureDrift: number;
  anomalyRate: number;
  disconnectSeconds?: number;
}

export interface SubmitApprovalRequest {
  comment?: string | null;
}

export interface SystemConfigurationDto {
  key: string;
  value: string;
  valueType: ConfigValueType;
  description?: string | null;
  isSecretReference: boolean;
  updatedAt: string;
}

export interface TargetDto {
  id: string;
  campaignId: string;
  deviceId: string;
  deviceCode: string;
  deviceName: string;
  deviceClassCode: string;
  wave: DeploymentWave;
  status: TargetStatus;
  previousVersionId?: string | null;
  lastError?: string | null;
  attemptCount: number;
  notifiedAt?: string | null;
  installedAt?: string | null;
  healthyAt?: string | null;
  failedAt?: string | null;
  rolledBackAt?: string | null;
  healthCheckLatencyMs?: number | null;
  updatedAt: string;
}

export type TargetStatus = 'Pending' | 'Notified' | 'Downloading' | 'Verifying' | 'Installing' | 'Installed' | 'Healthy' | 'Failed' | 'RolledBack' | 'Skipped';

export interface TelemetryAck {
  acceptedIds: string[];
  stored: number;
  duplicates: number;
  rejectedIds?: string[] | null;
}

export interface TensorSpecDto {
  name: string;
  dtype: string;
  shape: number[];
}

export interface TransferSavingsDto {
  rawBytes: number;
  uploadedBytes: number;
  reductionPercent: number;
  targetPercent: number;
  meetsTarget: boolean;
}

export interface TransferSavingsReportDto {
  from: string;
  to: string;
  total: TransferSavingsDto;
  devices: DeviceTransferDto[];
}

export interface TrustedKey {
  keyId: string;
  publicKeyPem: string;
}

export interface UpdateCampaignRequest {
  name: string;
  description?: string | null;
  modelVersionId: string;
  deviceGroupIds: string[];
  canaryPercent: number;
  healthWindowSeconds: number;
  maxErrorRate: number;
  maxP95LatencyMs: number;
  minInferenceSamples: number;
  autoRollback: boolean;
  offlineGraceMinutes: number;
  scheduledAt?: string | null;
}

export interface UpdateConfigurationRequest {
  value: string;
}

export interface UpdateDeviceGroupRequest {
  name: string;
  description?: string | null;
}

export interface UpdateDeviceRequest {
  name: string;
  location?: string | null;
}

export interface UpdateModelRequest {
  description?: string | null;
  status: ModelStatus;
}

export interface UpdateModelVersionRequest {
  inputSpec: string;
  outputSpec: string;
  targetDeviceClassIds: string[];
  baselineStats?: string | null;
  releaseNotes?: string | null;
}

export interface UpdateOrganisationRequest {
  name: string;
  isActive: boolean;
}

export interface UpdateUserRequest {
  email: string;
  fullName: string;
  isActive: boolean;
}

export interface UserDto {
  id: string;
  username: string;
  email: string;
  fullName: string;
  isActive: boolean;
  lockedUntil?: string | null;
  lastLoginAt?: string | null;
  createdAt: string;
  roles: string[];
  organisationId?: string | null;
  organisationName?: string | null;
}

export interface ValidationProblemDetails {
  type?: string | null;
  title?: string | null;
  status?: number | null;
  detail?: string | null;
  instance?: string | null;
  errors?: Record<string, string[]>;
}

export interface ValidationReportDto {
  campaignId?: string | null;
  modelVersionId: string;
  isValid: boolean;
  deviceCount: number;
  incompatibleCount: number;
  maintenanceCount: number;
  offlineCount: number;
  canaryCount: number;
  devices: DeviceValidationDto[];
}

export interface VerificationCheckDto {
  name: string;
  passed: boolean;
  detail: string;
}

export interface VerificationResultDto {
  isValid: boolean;
  packageId: string;
  keyId: string;
  checks: VerificationCheckDto[];
  versionStatus: ModelVersionStatus;
}

export interface VersionIdRequest {
  versionId: string;
}

export interface VersionMetricsDto {
  versionId: string;
  version: string;
  status: ModelVersionStatus;
  devices: number;
  summary: InferenceSummaryDto;
}

export interface VersionTelemetryDto {
  modelId: string;
  versionId: string;
  version: string;
  from: string;
  to: string;
  bucketSeconds: number;
  summary: InferenceSummaryDto;
  devices: DeviceMetricsDto[];
  series: InferencePointDto[];
}

export interface WaveSummaryDto {
  wave: DeploymentWave;
  total: number;
  byStatus: Record<string, number>;
}

export interface WebhookConnectorDto {
  id: string;
  name: string;
  url: string;
  events: string[];
  isEnabled: boolean;
  pending: number;
  failed: number;
  lastDeliveredAt?: string | null;
  createdAt: string;
}

export interface WebhookDeliveryDto {
  id: string;
  eventType: string;
  status: DeliveryStatus;
  attempts: number;
  responseCode?: number | null;
  lastError?: string | null;
  nextAttemptAt: string;
  createdAt: string;
  deliveredAt?: string | null;
}

export interface WebhookSecretDto {
  secret: string;
  header: string;
}
