/** Automatic training (GET /api/training/overview, /api/training/runs). */
export type TrainingScope = 'Device' | 'Shared';
export type TrainingLocation = 'Device' | 'Platform';
export type TrainingRunStatus = 'Kept' | 'Rejected' | 'Failed' | 'Received' | 'AwaitingApproval' | 'Deploying' | 'Deployed' | 'RolledBack';

export interface TrainingDatasetDto {
  id: string;
  deviceId: string;
  deviceCode: string;
  deviceName: string;
  deviceClass: string;
  deviceCategory: string | null;
  schemaKey: string;
  features: string[];
  sampleCount: number;
  deviceSampleCount: number | null;
  firstReadingAt: string | null;
  lastReadingAt: string | null;
  currentModel: string | null;
  ownModel: boolean;
}

export interface SharedDeviceResultDto {
  deviceCode: string;
  samples: number;
  falseAlarmRate: number;
  fits: boolean;
}

export interface TrainingRunDto {
  id: string;
  scope: TrainingScope;
  trainedOn: TrainingLocation;
  deviceId: string | null;
  deviceCode: string | null;
  deviceClass: string | null;
  deviceCategory: string | null;
  deviceCodes: string[];
  schemaKey: string;
  features: string[];
  leftOut: string[];
  samples: number;
  trainingSamples: number;
  holdoutSamples: number;
  components: number | null;
  explainedVariance: number | null;
  threshold: number | null;
  falseAlarmRate: number | null;
  currentFalseAlarmRate: number | null;
  currentModelVersion: string | null;
  status: TrainingRunStatus;
  reason: string;
  modelId: string | null;
  modelName: string | null;
  modelVersionId: string | null;
  modelVersion: string | null;
  campaignId: string | null;
  deviceResults: SharedDeviceResultDto[];
  startedAt: string;
  finishedAt: string | null;
}

export interface SharedGroupDto {
  groupKey: string;
  deviceClassId: string;
  deviceClass: string;
  deviceCategory: string | null;
  schemaKey: string;
  features: string[];
  deviceCodes: string[];
  readyDeviceCodes: string[];
  sampleCount: number;
  ready: boolean;
  state: string;
  latestRun: TrainingRunDto | null;
}

export interface TrainingSettingsDto {
  enabled: boolean;
  autoDeployDeviceModels: boolean;
  minSamples: number;
  sharedMinDevices: number;
  maxFalseAlarmRate: number;
  sharedRetrainGrowth: number;
  readingsRetentionDays: number;
}

export interface TrainingOverviewDto {
  settings: TrainingSettingsDto;
  datasets: TrainingDatasetDto[];
  sharedGroups: SharedGroupDto[];
  recentRuns: TrainingRunDto[];
  devicesWithOwnModel: number;
  runsLast24Hours: number;
  awaitingApproval: number;
}

export interface SharedTrainingResultDto {
  groups: number;
  trained: number;
  runs: TrainingRunDto[];
}

/** How each status is shown: a known state of the badge (its colour and symbol) and the words of this page. */
export const RUN_STATUS: Record<TrainingRunStatus, { state: string; text: string }> = {
  Received: { state: 'Uploaded', text: 'Received' },
  Kept: { state: 'Stable', text: 'Model in use kept' },
  Rejected: { state: 'Rejected', text: 'Rejected' },
  Failed: { state: 'Failed', text: 'Failed' },
  AwaitingApproval: { state: 'Pending', text: 'Waiting for distribution' },
  Deploying: { state: 'InProgress', text: 'Rolling out' },
  Deployed: { state: 'Successful', text: 'Deployed' },
  RolledBack: { state: 'RolledBack', text: 'Rolled back' },
};

/** "auto-ws-01 1.0.3", or a dash without a model. */
export function modelOf(run: Pick<TrainingRunDto, 'modelName' | 'modelVersion'>): string {
  return run.modelName ? `${run.modelName} ${run.modelVersion ?? ''}`.trim() : '';
}
