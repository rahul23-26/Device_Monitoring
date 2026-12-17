namespace EdgeAI.Application.Common;

/// <summary>Mapped to HTTP 404.</summary>
public class NotFoundException : Exception
{
    public NotFoundException() { }
    public NotFoundException(string message) : base(message) { }
    public NotFoundException(string message, Exception innerException) : base(message, innerException) { }
    public NotFoundException(string entity, Guid id) : base($"{entity} '{id}' was not found.") { }
    public NotFoundException(string entity, string key) : base($"{entity} '{key}' was not found.") { }
}

/// <summary>Mapped to HTTP 409.</summary>
public class ConflictException : Exception
{
    public ConflictException() { }
    public ConflictException(string message) : base(message) { }
    public ConflictException(string message, Exception innerException) : base(message, innerException) { }
}

/// <summary>Mapped to HTTP 401. Message is safe to show (never reveals which factor failed).</summary>
public class UnauthorizedException : Exception
{
    public UnauthorizedException() { }
    public UnauthorizedException(string message) : base(message) { }
    public UnauthorizedException(string message, Exception innerException) : base(message, innerException) { }
}

/// <summary>Mapped to HTTP 403.</summary>
public class ForbiddenException : Exception
{
    public ForbiddenException() { }
    public ForbiddenException(string message) : base(message) { }
    public ForbiddenException(string message, Exception innerException) : base(message, innerException) { }
}
