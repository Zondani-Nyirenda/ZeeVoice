using ZeeVoice.Domain.Common;

namespace ZeeVoice.Domain.Entities;

public class Conversation : Entity
{
    public Guid UserId { get; set; }
    public string? Title { get; set; }
    public DateTimeOffset LastActivityAt { get; set; } = DateTimeOffset.UtcNow;
    public List<ConversationMessage> Messages { get; set; } = [];
}

/// <summary>Content is always passed through the sensitive-data redactor before it is stored.</summary>
public class ConversationMessage : Entity
{
    public Guid ConversationId { get; set; }
    public MessageRole Role { get; set; }
    public required string Content { get; set; }
    public string? ToolName { get; set; }
    public string? ToolCallId { get; set; }
    /// <summary>Raw tool calls emitted by the model (JSON), kept so the model context can be rebuilt.</summary>
    public string? ToolCallsJson { get; set; }
}

/// <summary>Catalogue row for a registered tool, letting admins enable or disable it without a deploy.</summary>
public class AgentTool : Entity
{
    public required string Name { get; set; }
    public ToolCategory Category { get; set; }
    public RiskLevel Risk { get; set; }
    public bool Enabled { get; set; } = true;
}

public class ToolExecution : Entity
{
    public Guid UserId { get; set; }
    public Guid? ConversationId { get; set; }
    public required string ToolName { get; set; }
    public RiskLevel Risk { get; set; }
    public ToolExecutionStatus Status { get; set; }
    /// <summary>Redacted argument JSON.</summary>
    public string? ArgumentsJson { get; set; }
    public string? ResultSummary { get; set; }
    public string? Error { get; set; }
    public long DurationMs { get; set; }
}
