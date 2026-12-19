import { SystemConfigurationDto } from '../../core/api.models';
import { plain, words } from '../../core/format';

/** Name of each setting, and what it changes, in the words of the console. */
const TEXTS: Record<string, [name: string, text: string]> = {
  'approval.deployments_required': ['Second person approves deployments', 'A deployment starts only after another person has approved it.'],
  'auth.access_token_minutes': ['Session token', 'The session is renewed in the background after this time.'],
  'auth.lockout_minutes': ['Account locked for', 'How long an account stays locked after too many wrong passwords.'],
  'auth.lockout_threshold': ['Wrong passwords before lock', 'Failed sign-ins in a row that lock an account.'],
  'auth.refresh_token_hours': ['Sign in again after', 'Users who were away for this long enter their password again.'],
  'ca.issuer_ref': ['Certificate issuer', 'Where device certificates are issued.'],
  'campaign.default_canary_percent': ['First devices (canary)', 'Share of the devices that receive a new version first. Can be changed for each deployment.'],
  'campaign.default_health_window_seconds': ['Health check time', 'How long the first devices are watched before all others follow.'],
  'campaign.default_max_error_rate': ['Highest error rate', 'More failed predictions than this stop the deployment.'],
  'campaign.default_max_p95_latency_ms': ['Highest latency', 'A slower model stops the deployment. 95% of all predictions must be faster.'],
  'campaign.default_min_inference_samples': ['Predictions needed for the health check', 'The check cannot pass before the first devices have made this many.'],
  'campaign.health_evaluation_interval_seconds': ['Check health every', 'How often the first devices are checked during a deployment.'],
  'campaign.max_anomaly_rate': ['Highest anomaly rate', 'A new version that reports more anomalies than this is stopped.'],
  'campaign.max_concurrent_notifications': ['Devices updated at the same time', 'Keeps the network free during large deployments.'],
  'certificates.device_ttl_days': ['Device certificates valid for', 'Each device proves its identity with its own certificate.'],
  'certificates.renew_before_days': ['Renew certificates before', 'Devices ask for a new certificate this long before the old one expires.'],
  'cost.cloud_per_1000_inferences': ['Cloud price of 1,000 predictions', 'Used to compare edge and cloud cost in the reports.'],
  'cost.currency': ['Currency', 'Currency of all cost figures.'],
  'cost.edge_device_per_month': ['Monthly cost of a gateway', 'Running cost of one device, for example power and maintenance.'],
  'cost.transfer_per_gb': ['Price of 1 GB data transfer', 'What it costs to send data from a site to the platform.'],
  'drift.evaluation_interval_seconds': ['Check inputs every', 'How often current inputs are compared with the training data.'],
  'drift.min_samples': ['Values needed for a result', 'Fewer values than this are not judged.'],
  'drift.psi_critical': ['Critical drift score from', 'The model should be reviewed when an input reaches this score.'],
  'drift.psi_warning': ['Warning drift score from', 'Inputs with this score have started to change.'],
  'drift.window_minutes': ['Compare the last', 'Period of recent inputs that is compared with the training data.'],
  'evaluation.max_false_alarm_rate': ['Highest false alarm rate', 'Share of normal samples that a tested model may report as anomalies.'],
  'evaluation.max_p95_latency_ms': ['Highest latency in tests', 'A tested model must answer 95% of all samples faster than this.'],
  'evaluation.min_auc': ['Lowest accuracy (AUC)', '1.00 is perfect, 0.50 is guessing. Models below this limit fail the test.'],
  'evaluation.required_for_release': ['Test needed before release', 'A version can be released only after it has passed its quality test.'],
  'feature.anomaly_review': ['Anomaly review', 'People confirm or dismiss the anomalies that devices report.'],
  'feature.assistant': ['AI assistant', 'Explains deployments, reviews versions and briefs you on the fleet. Needs an API key on the server.'],
  'feature.documents': ['Documents', 'Files can be attached to models, devices and deployments.'],
  'feature.model_evaluation': ['Model quality tests', 'Versions can be tested on the platform before their release.'],
  'feature.reports': ['Reports', 'Cost comparison and downloads for spreadsheets.'],
  'feature.webhooks': ['Integrations', 'Events are sent to other systems as they happen.'],
  'package.download_url_ttl_seconds': ['Download link valid for', 'Devices get a private link to each model package. It expires after this time.'],
  'presence.heartbeat_interval_seconds': ['Devices report every', 'How often a device tells the platform that it is there.'],
  'presence.offline_after_seconds': ['Offline after', 'A device that was silent for this long is shown as offline.'],
  'review.min_anomalies': ['Anomalies needed for a review', 'Fewer anomalies in one measuring window are ignored.'],
  'review.min_anomaly_rate': ['Anomaly rate for a review', 'A measuring window with this share of anomalies is put up for review.'],
  'review.pause_minutes': ['Pause between reviews', 'One fault creates only one review for each device in this time.'],
  'rollback.sla_seconds': ['Rollback finishes within', 'Time limit from the detected fault until the previous version runs again.'],
  'signing.active_key_id': ['Active signing key', 'New model packages are signed with this key.'],
  'signing.private_key_ref': ['Location of the signing key', 'The key itself is stored in the vault and is never shown here.'],
  'telemetry.max_batch_size': ['Results in one upload', 'Limits how much a device sends at once after it was offline.'],
  'telemetry.retention_days': ['Keep measurements for', 'Older measurements of devices and models are deleted.'],
  'telemetry.window_seconds': ['Measuring window', 'Devices summarise their predictions over this time before they send them.'],
  'upload.allowed_extensions': ['Accepted model files', 'File types that can be uploaded as a model.'],
  'upload.max_document_size_mb': ['Largest document', 'Larger attachments are refused.'],
  'upload.max_model_size_mb': ['Largest model file', 'Larger model files are refused.'],
};

const UNITS: [RegExp, string][] = [[/_seconds$/, 'seconds'], [/_minutes$/, 'minutes'], [/_hours$/, 'hours'], [/_days$/, 'days'], [/_ms$/, 'ms'], [/_mb$/, 'MB'], [/_percent$/, '%']];

export const settingName = (key: string): string => TEXTS[key]?.[0] ?? words(key.slice(key.indexOf('.') + 1));

export const settingText = (s: SystemConfigurationDto): string => TEXTS[s.key]?.[1] ?? plain(s.description);

/** "60" with the unit its key names; a share from 0 to 1 becomes a percentage. */
export function settingValue(s: Pick<SystemConfigurationDto, 'key' | 'value' | 'valueType'>): string {
  if (s.valueType === 'Boolean') return s.value === 'true' ? 'On' : 'Off';
  if (/_rate$/.test(s.key)) return `${+(Number(s.value) * 100).toFixed(2)}%`;
  if (s.value.startsWith('[')) return s.value.replace(/["[\]]/g, '').split(',').join(', ');
  const unit = UNITS.find(([pattern]) => pattern.test(s.key))?.[1];
  if (unit === '%') return `${s.value}%`;
  return unit ? `${s.value} ${s.value === '1' ? unit.replace(/s$/, '') : unit}` : s.value;
}
