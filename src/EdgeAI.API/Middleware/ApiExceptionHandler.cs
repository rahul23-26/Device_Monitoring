using EdgeAI.Application.Common;
using EdgeAI.Domain.Exceptions;
using FluentValidation;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace EdgeAI.API.Middleware;

/// <summary>Central exception → ProblemDetails mapping. Internal errors never leak details; the correlation id is returned for support.</summary>
public sealed class ApiExceptionHandler(IProblemDetailsService problemDetails, ILogger<ApiExceptionHandler> logger) : IExceptionHandler
{
    public async ValueTask<bool> TryHandleAsync(HttpContext httpContext, Exception exception, CancellationToken cancellationToken)
    {
        (int status, string title, string? detail, Dictionary<string, string[]>? errors) = exception switch
        {
            ValidationException v => (StatusCodes.Status400BadRequest, "Validation failed.", (string?)null,
                (Dictionary<string, string[]>?)v.Errors.GroupBy(e => e.PropertyName).ToDictionary(g => System.Text.Json.JsonNamingPolicy.CamelCase.ConvertName(g.Key), g => g.Select(e => e.ErrorMessage).ToArray())),
            UnauthorizedException u => (StatusCodes.Status401Unauthorized, "Unauthorized.", u.Message, null),
            ForbiddenException f => (StatusCodes.Status403Forbidden, "Forbidden.", f.Message, null),
            NotFoundException n => (StatusCodes.Status404NotFound, "Not found.", n.Message, null),
            ConflictException c => (StatusCodes.Status409Conflict, "Conflict.", c.Message, null),
            InvalidStateTransitionException s => (StatusCodes.Status409Conflict, "Invalid state transition.", s.Message, null),
            DbUpdateConcurrencyException => (StatusCodes.Status409Conflict, "Concurrent modification.", "The record was modified by someone else; reload and retry.", null),
            DbUpdateException { InnerException: PostgresException { SqlState: PostgresErrorCodes.UniqueViolation } } => (StatusCodes.Status409Conflict, "Conflict.", "A record with the same name or code already exists.", null),
            BusinessRuleException b => (StatusCodes.Status422UnprocessableEntity, "Business rule violated.", b.Message, null),
            OperationCanceledException when httpContext.RequestAborted.IsCancellationRequested => (499, "Client closed request.", (string?)null, (Dictionary<string, string[]>?)null),
            _ => (StatusCodes.Status500InternalServerError, "An unexpected error occurred.", $"Reference: {httpContext.TraceIdentifier}", null),
        };

        if (status >= 500)
        {
            logger.LogError(exception, "Unhandled exception for {Method} {Path} (trace {TraceId})", httpContext.Request.Method, httpContext.Request.Path, httpContext.TraceIdentifier);
        }
        else
        {
            logger.LogInformation("{ExceptionType} mapped to {Status} for {Method} {Path}: {Message}", exception.GetType().Name, status, httpContext.Request.Method, httpContext.Request.Path, exception.Message);
        }

        httpContext.Response.StatusCode = status;
        ProblemDetails problem = errors is null
            ? new ProblemDetails { Status = status, Title = title, Detail = detail }
            : new ValidationProblemDetails(errors) { Status = status, Title = title };
        problem.Instance = httpContext.Request.Path;
        problem.Extensions["traceId"] = httpContext.TraceIdentifier;
        if (exception is BusinessRuleException { Code: { } code })
        {
            problem.Extensions["code"] = code;
        }

        return await problemDetails.TryWriteAsync(new ProblemDetailsContext { HttpContext = httpContext, ProblemDetails = problem, Exception = exception });
    }
}
