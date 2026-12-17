using EdgeAI.Application.Audit;
using EdgeAI.Application.Auth;
using EdgeAI.Application.Notifications;
using EdgeAI.Application.SystemConfig;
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
        services.AddScoped<NotificationService>();
        services.AddScoped<INotificationService>(sp => sp.GetRequiredService<NotificationService>());
        services.AddScoped<INotificationPublisher>(sp => sp.GetRequiredService<NotificationService>());
        return services;
    }
}
