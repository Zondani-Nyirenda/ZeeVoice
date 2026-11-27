namespace ZeeVoice.Domain.Common;

public abstract class Entity
{
    public Guid Id { get; protected set; } = Guid.NewGuid();
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? UpdatedAt { get; set; }
}

/// <summary>Thrown when a domain rule is violated (e.g. illegal state transition).</summary>
public sealed class DomainException(string message) : Exception(message);
