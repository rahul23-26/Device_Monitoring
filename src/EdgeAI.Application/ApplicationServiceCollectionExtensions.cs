using EdgeAI.Application.Approvals;
using EdgeAI.Application.Assistant;
using EdgeAI.Application.Audit;
using EdgeAI.Application.Auth;
using EdgeAI.Application.Connectors;
using EdgeAI.Application.Deployments;
using EdgeAI.Application.Devices;
using EdgeAI.Application.Documents;
using EdgeAI.Application.Evaluations;
using EdgeAI.Application.Models;
using EdgeAI.Application.Notifications;
using EdgeAI.Application.Organisations;
using EdgeAI.Application.Reports;
using EdgeAI.Application.Reviews;
using EdgeAI.Application.SystemConfig;
using EdgeAI.Application.Telemetry;
using EdgeAI.Application.Users;
using FluentValidation;
using Microsoft.Extensions.DependencyInjection;

namespace EdgeAI.Application;

public static class ApplicationServiceCollectionExtensions
{
    public static IServiceCollection AddApplication(this IServiceCollection services)
    {
        services.AddMemoryCache();
        // PasswordRules is a composable rule set (SetValidator), not a request validator: keep it out of DI so string route values are never validated as passwords.
        services.AddValidatorsFromAssemblyContaining<LoginRequestValidator>(filter: r => r.ValidatorType != typeof(PasswordRules), includeInternalTypes: true);

        services.AddScoped<IAuthService, AuthService>();
        services.AddScoped<IUserService, UserService>();
        services.AddScoped<IRoleService, RoleService>();
        services.AddScoped<IAuditQueryService, AuditQueryService>();
        services.AddScoped<ISystemConfigurationService, SystemConfigurationService>();
        services.AddScoped<ISystemConfigReader, CachedSystemConfigReader>();
        services.AddScoped<IModelService, ModelService>();
        services.AddScoped<IPackagingService, PackagingService>();
        services.AddScoped<ISigningService, SigningService>();
        services.AddScoped<IVerificationService, VerificationService>();
        services.AddScoped<ISigningKeyService, SigningKeyService>();
        services.AddScoped<IEnrollmentTokenService, EnrollmentTokenService>();
        services.AddScoped<IEnrollmentService, EnrollmentService>();
        services.AddScoped<IDeviceService, DeviceService>();
        services.AddScoped<IDeviceGroupService, DeviceGroupService>();
        services.AddScoped<IDeviceClassService, DeviceClassService>();
        services.AddScoped<IDeviceCertificateService, DeviceCertificateService>();
        services.AddScoped<IPresenceService, PresenceService>();
        services.AddScoped<IEnvironmentService, EnvironmentService>();
        services.AddScoped<IAgentService, AgentService>();
        services.AddScoped<Abstractions.ActorOverride>();
        services.AddScoped<Training.ITrainingIngestService, Training.TrainingIngestService>();
        services.AddScoped<Training.IAutomaticTrainingService, Training.AutomaticTrainingService>();
        services.AddScoped<Training.ITrainingService, Training.TrainingService>();
        services.AddScoped<IDeploymentProgressHandler, DeploymentProgressService>();
        services.AddScoped<ICampaignService, CampaignService>();
        services.AddScoped<IRollbackQueryService, RollbackQueryService>();
        services.AddScoped<IRolloutOrchestrator, RolloutOrchestrator>();
        services.AddSingleton<ICampaignEventBus, CampaignEventBus>();
        services.AddScoped<ITelemetryIngestService, TelemetryIngestService>();
        services.AddScoped<IMonitoringService, MonitoringService>();
        services.AddScoped<ApprovalService>();
        services.AddScoped<IApprovalService>(sp => sp.GetRequiredService<ApprovalService>());
        services.AddScoped<IApprovalGate>(sp => sp.GetRequiredService<ApprovalService>());
        services.AddScoped<IOrganisationService, OrganisationService>();
        services.AddScoped<IAnomalyReviewService, AnomalyReviewService>();
        services.AddScoped<IEvaluationService, EvaluationService>();
        services.AddScoped<IWebhookService, WebhookService>();
        services.AddScoped<IDocumentService, DocumentService>();
        services.AddScoped<IReportService, ReportService>();
        services.AddScoped<IFeatureService, FeatureService>();
        services.AddScoped<IAssistantService, AssistantService>();
        services.AddScoped<IAssistantChatService, AssistantChatService>();
        services.AddScoped<Registry.IRegistryService, Registry.RegistryService>();
        services.AddScoped<Registry.ICapabilityService, Registry.CapabilityService>();
        services.AddScoped<Registry.ICompatibilityService, Registry.CompatibilityService>();
        services.AddScoped<Registry.IIntegrationService, Registry.IntegrationService>();
        services.AddScoped<Registry.IDeviceDataService, Registry.DeviceDataService>();
        services.AddScoped<Registry.IAdapterIngest, Registry.AdapterIngest>();
        services.AddScoped<Models.IModelInspectionService, Models.ModelInspectionService>();
        // The adapters this platform has. Others are added here by registering an IDeviceAdapter (see the adapter SDK document).
        services.AddSingleton(_ => EdgeAI.Integration.AdapterCatalogue.WithIncludedAdapters());
        services.AddSingleton<JobMonitor>();
        services.AddScoped<NotificationService>();
        services.AddScoped<INotificationService>(sp => sp.GetRequiredService<NotificationService>());
        services.AddScoped<INotificationPublisher>(sp => sp.GetRequiredService<NotificationService>());
        return services;
    }
}
