namespace EdgeAI.Shared.Constants;

/// <summary>Permission catalog. Must match database/seed-data/001_permissions_roles.sql.</summary>
public static class PermissionCodes
{
    public const string UsersRead = "users.read";
    public const string UsersManage = "users.manage";
    public const string RolesManage = "roles.manage";
    public const string ModelsRead = "models.read";
    public const string ModelsManage = "models.manage";
    public const string ModelsSign = "models.sign";
    public const string DevicesRead = "devices.read";
    public const string DevicesManage = "devices.manage";
    public const string DeploymentsRead = "deployments.read";
    public const string DeploymentsManage = "deployments.manage";
    public const string DeploymentsRollback = "deployments.rollback";
    public const string TelemetryRead = "telemetry.read";
    public const string AuditRead = "audit.read";
    public const string SystemManage = "system.manage";

    public static readonly IReadOnlyList<string> All =
    [
        UsersRead, UsersManage, RolesManage, ModelsRead, ModelsManage, ModelsSign, DevicesRead, DevicesManage,
        DeploymentsRead, DeploymentsManage, DeploymentsRollback, TelemetryRead, AuditRead, SystemManage,
    ];
}

public static class RoleNames
{
    public const string Administrator = "Administrator";
    public const string MLEngineer = "MLEngineer";
    public const string FleetOperator = "FleetOperator";
    public const string Viewer = "Viewer";
}

public static class DeviceClassCodes
{
    public const string GatewayX64 = "GATEWAY_X64";
    public const string GatewayArm64 = "GATEWAY_ARM64";
}

/// <summary>Claim types used in platform-issued JWTs.</summary>
public static class ClaimNames
{
    public const string Subject = "sub";
    public const string Username = "username";
    public const string Role = "role";
    public const string Permission = "perm";
    /// <summary>"user" for console tokens; device identity never uses JWTs (mTLS only).</summary>
    public const string TokenType = "typ";
    public const string UserTokenType = "user";
    /// <summary>Principal built from a device client certificate (mTLS).</summary>
    public const string DeviceTokenType = "device";
    /// <summary>Device id claim on device principals.</summary>
    public const string DeviceId = "device_id";
    public const string DeviceCode = "device_code";
}

public static class SystemConfigKeys
{
    public const string PresenceOfflineAfterSeconds = "presence.offline_after_seconds";
    public const string PresenceHeartbeatIntervalSeconds = "presence.heartbeat_interval_seconds";
    public const string TelemetryWindowSeconds = "telemetry.window_seconds";
    public const string TelemetryRetentionDays = "telemetry.retention_days";
    public const string TelemetryMaxBatchSize = "telemetry.max_batch_size";
    public const string CampaignDefaultCanaryPercent = "campaign.default_canary_percent";
    public const string CampaignDefaultHealthWindowSeconds = "campaign.default_health_window_seconds";
    public const string CampaignDefaultMaxErrorRate = "campaign.default_max_error_rate";
    public const string CampaignDefaultMaxP95LatencyMs = "campaign.default_max_p95_latency_ms";
    public const string CampaignDefaultMinInferenceSamples = "campaign.default_min_inference_samples";
    public const string CampaignMaxAnomalyRate = "campaign.max_anomaly_rate";
    public const string CampaignHealthEvaluationIntervalSeconds = "campaign.health_evaluation_interval_seconds";
    public const string CampaignMaxConcurrentNotifications = "campaign.max_concurrent_notifications";
    public const string RollbackSlaSeconds = "rollback.sla_seconds";
    public const string DriftPsiWarning = "drift.psi_warning";
    public const string DriftPsiCritical = "drift.psi_critical";
    public const string DriftEvaluationIntervalSeconds = "drift.evaluation_interval_seconds";
    public const string DriftWindowMinutes = "drift.window_minutes";
    public const string DriftMinSamples = "drift.min_samples";
    public const string UploadMaxModelSizeMb = "upload.max_model_size_mb";
    public const string UploadAllowedExtensions = "upload.allowed_extensions";
    public const string PackageDownloadUrlTtlSeconds = "package.download_url_ttl_seconds";
    public const string CertificatesDeviceTtlDays = "certificates.device_ttl_days";
    public const string CertificatesRenewBeforeDays = "certificates.renew_before_days";
    public const string AuthAccessTokenMinutes = "auth.access_token_minutes";
    public const string AuthRefreshTokenHours = "auth.refresh_token_hours";
    public const string AuthLockoutThreshold = "auth.lockout_threshold";
    public const string AuthLockoutMinutes = "auth.lockout_minutes";
    public const string SigningActiveKeyId = "signing.active_key_id";
}
