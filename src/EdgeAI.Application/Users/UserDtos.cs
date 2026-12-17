using EdgeAI.Application.Auth;
using EdgeAI.Application.Common;
using FluentValidation;

namespace EdgeAI.Application.Users;

public sealed record UserDto(Guid Id, string Username, string Email, string FullName, bool IsActive, DateTimeOffset? LockedUntil, DateTimeOffset? LastLoginAt, DateTimeOffset CreatedAt, IReadOnlyList<string> Roles, Guid? OrganisationId = null, string? OrganisationName = null);
public sealed record CreatedUserDto(UserDto User, string TemporaryPassword);
public sealed record CreateUserRequest(string Username, string Email, string FullName, IReadOnlyList<string> Roles, string? Password, Guid? OrganisationId = null);
public sealed record UpdateUserRequest(string Email, string FullName, bool IsActive);
public sealed record SetRolesRequest(IReadOnlyList<string> Roles);
public sealed record ResetPasswordResponse(string TemporaryPassword);

public sealed record UserListQuery : PagingQuery
{
    public string? Role { get; init; }
    public bool? IsActive { get; init; }
}

public sealed record RoleDto(Guid Id, string Name, string? Description, bool IsSystem, IReadOnlyList<string> Permissions, int UserCount);
public sealed record CreateRoleRequest(string Name, string? Description, IReadOnlyList<string> Permissions);
public sealed record SetPermissionsRequest(IReadOnlyList<string> Permissions);
public sealed record PermissionDto(string Code, string? Description);

public sealed class CreateUserRequestValidator : AbstractValidator<CreateUserRequest>
{
    public CreateUserRequestValidator()
    {
        RuleFor(x => x.Username).NotEmpty().Length(3, 64).Matches("^[a-zA-Z0-9._-]+$").WithMessage("Username may contain letters, digits, dot, underscore and dash.");
        RuleFor(x => x.Email).NotEmpty().EmailAddress().MaximumLength(256);
        RuleFor(x => x.FullName).NotEmpty().MaximumLength(128);
        RuleFor(x => x.Roles).NotNull();
        When(x => x.Password is not null, () => RuleFor(x => x.Password!).SetValidator(new PasswordRules()));
    }
}

public sealed class UpdateUserRequestValidator : AbstractValidator<UpdateUserRequest>
{
    public UpdateUserRequestValidator()
    {
        RuleFor(x => x.Email).NotEmpty().EmailAddress().MaximumLength(256);
        RuleFor(x => x.FullName).NotEmpty().MaximumLength(128);
    }
}

public sealed class SetRolesRequestValidator : AbstractValidator<SetRolesRequest>
{
    public SetRolesRequestValidator() => RuleFor(x => x.Roles).NotNull();
}

public sealed class CreateRoleRequestValidator : AbstractValidator<CreateRoleRequest>
{
    public CreateRoleRequestValidator()
    {
        RuleFor(x => x.Name).NotEmpty().Length(2, 64).Matches("^[A-Za-z][A-Za-z0-9 _-]*$");
        RuleFor(x => x.Description).MaximumLength(256);
        RuleFor(x => x.Permissions).NotNull();
    }
}

public sealed class SetPermissionsRequestValidator : AbstractValidator<SetPermissionsRequest>
{
    public SetPermissionsRequestValidator() => RuleFor(x => x.Permissions).NotNull();
}
