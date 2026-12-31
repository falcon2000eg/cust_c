namespace CustomerIssuesManager.Core.Models;

/// <summary>
/// مستوى خطورة نتيجة العملية (مستقل تماماً عن WPF).
/// </summary>
public enum OperationSeverity
{
    Information,
    Warning,
    Error
}

/// <summary>
/// نتيجة عملية مهيكلة تُعيدها خدمات طبقة Core بدلاً من عرض مربعات حوار واجهة المستخدم مباشرةً.
/// </summary>
public class OperationResult
{
    public bool Succeeded { get; }
    public string? ErrorTitle { get; }
    public string? ErrorMessage { get; }
    public OperationSeverity Severity { get; }

    protected OperationResult(
        bool succeeded,
        string? errorTitle = null,
        string? errorMessage = null,
        OperationSeverity severity = OperationSeverity.Information)
    {
        Succeeded = succeeded;
        ErrorTitle = errorTitle;
        ErrorMessage = errorMessage;
        Severity = severity;
    }

    public static OperationResult Success() =>
        new(succeeded: true);

    public static OperationResult Failure(
        string errorMessage,
        string? errorTitle = null,
        OperationSeverity severity = OperationSeverity.Error) =>
        new(succeeded: false, errorTitle: errorTitle, errorMessage: errorMessage, severity: severity);

    public static OperationResult Warning(string errorMessage, string? errorTitle = null) =>
        new(succeeded: false, errorTitle: errorTitle, errorMessage: errorMessage, severity: OperationSeverity.Warning);
}

/// <summary>
/// نتيجة عملية مهيكلة مع قيمة مُعادة عند النجاح.
/// </summary>
public sealed class OperationResult<T> : OperationResult
{
    public T? Value { get; }

    private OperationResult(
        bool succeeded,
        T? value = default,
        string? errorTitle = null,
        string? errorMessage = null,
        OperationSeverity severity = OperationSeverity.Information)
        : base(succeeded, errorTitle, errorMessage, severity)
    {
        Value = value;
    }

    public static OperationResult<T> Success(T value) =>
        new(succeeded: true, value: value);

    public new static OperationResult<T> Failure(
        string errorMessage,
        string? errorTitle = null,
        OperationSeverity severity = OperationSeverity.Error) =>
        new(succeeded: false, value: default, errorTitle: errorTitle, errorMessage: errorMessage, severity: severity);

    public new static OperationResult<T> Warning(string errorMessage, string? errorTitle = null) =>
        new(succeeded: false, value: default, errorTitle: errorTitle, errorMessage: errorMessage, severity: OperationSeverity.Warning);
}
