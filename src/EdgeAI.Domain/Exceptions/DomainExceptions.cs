namespace EdgeAI.Domain.Exceptions;

public class DomainException : Exception
{
    public DomainException() { }
    public DomainException(string message) : base(message) { }
    public DomainException(string message, Exception innerException) : base(message, innerException) { }
}

/// <summary>Raised when a state machine refuses a transition. Mapped to HTTP 409.</summary>
public sealed class InvalidStateTransitionException : DomainException
{
    public InvalidStateTransitionException() { }
    public InvalidStateTransitionException(string message) : base(message) { }
    public InvalidStateTransitionException(string message, Exception innerException) : base(message, innerException) { }

    public InvalidStateTransitionException(string entity, string from, string to)
        : base($"{entity} cannot transition from {from} to {to}.")
    {
        Entity = entity;
        From = from;
        To = to;
    }

    public string? Entity { get; }
    public string? From { get; }
    public string? To { get; }
}

/// <summary>Raised when a business rule rejects an operation. Mapped to HTTP 422.</summary>
public sealed class BusinessRuleException : DomainException
{
    public BusinessRuleException() { }
    public BusinessRuleException(string message) : base(message) { }
    public BusinessRuleException(string message, Exception innerException) : base(message, innerException) { }
    public BusinessRuleException(string code, string message) : base(message) => Code = code;
    public BusinessRuleException(string code, string message, Exception innerException) : base(message, innerException) => Code = code;

    public string? Code { get; }
}
