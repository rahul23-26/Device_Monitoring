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
    public const string DatabaseUnavailableCode = "database_unavailable";

    /// <summary>
    /// The server cannot be reached or refuses connections, as opposed to a statement that failed. EF Core wraps the cause
    /// when its retries are used up, so the whole chain is searched.
    /// </summary>
    internal static bool DatabaseUnavailable(Exception exception)
    {
        for (var e = exception; e is not null; e = e.InnerException)
        {
            switch (e)
            {
                // FATAL ends the session or refuses it: shutting down, starting up, not accepting connections, no connection left,
                // database gone, login refused. A statement that merely failed is an ERROR. 08 is the connection class.
                case PostgresException p:
                    return p.InvariantSeverity is "FATAL" or "PANIC" || p.SqlState.StartsWith("08", StringComparison.Ordinal);
                case NpgsqlException:
                    return true; // without an answer of the server: refused, timed out or broken off
            }
        }

        return false;
    }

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
            _ when DatabaseUnavailable(exception) => (StatusCodes.Status503ServiceUnavailable, "The database is not reachable.", "Nothing was read or changed. Try again when the database is back.", null),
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
        else if (status == StatusCodes.Status503ServiceUnavailable)
        {
            // The console shows "database disconnected" on this code instead of an empty or stale page.
            problem.Extensions["code"] = DatabaseUnavailableCode;
            httpContext.Response.Headers.RetryAfter = "5";
        }

        return await problemDetails.TryWriteAsync(new ProblemDetailsContext { HttpContext = httpContext, ProblemDetails = problem, Exception = exception });
    }
}
