namespace ZeeVoice.Domain;

public enum RiskLevel { Low = 0, Medium = 1, High = 2, Critical = 3 }

public enum ToolCategory { Phone, Financial, General }

/// <summary>Where a tool actually runs. Device tools are returned to the app as actions to perform natively.</summary>
public enum ToolExecutionTarget { Server, Device }

public enum ToolExecutionStatus { Succeeded, Failed, Rejected, AwaitingConfirmation, DispatchedToDevice }

public enum TransactionType { Transfer, Airtime, BillPayment, MerchantPayment }

/// <summary>
/// Lifecycle: Previewed -> Confirmed -> Submitted -> (Succeeded | Failed | Uncertain)
///            Previewed -> (Cancelled | Expired)
///            Uncertain -> (Succeeded | Failed) via reconciliation only.
/// </summary>
public enum TransactionStatus
{
    Previewed = 0,
    Confirmed = 1,
    Submitted = 2,
    Succeeded = 3,
    Failed = 4,
    Uncertain = 5,
    Cancelled = 6,
    Expired = 7
}

public enum MessageRole { User, Assistant, Tool, System }

public enum NotificationType { TransactionSucceeded, TransactionFailed, Security, AssistantStatus, System }

public enum SecurityEventType { LoginSucceeded, LoginFailed, TokenRefreshed, TokenReuseDetected, DeviceRegistered, WebhookSignatureInvalid, SensitiveDataRedacted,
    PasswordResetRequested, PasswordResetCompleted, PasswordResetFailed, UssdSessionStarted }
