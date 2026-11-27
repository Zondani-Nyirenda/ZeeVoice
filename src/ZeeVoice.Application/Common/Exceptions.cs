namespace ZeeVoice.Application.Common;

public class AppException(string message, string code) : Exception(message)
{
    public string Code { get; } = code;
}

public sealed class NotFoundException(string what) : AppException($"{what} was not found.", "not_found");

/// <summary>A business rule prevents the operation (maps to HTTP 409).</summary>
public sealed class BusinessRuleException(string message, string code = "business_rule") : AppException(message, code);

public sealed class AppValidationException(string message) : AppException(message, "validation");
