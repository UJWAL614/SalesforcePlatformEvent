namespace CrmSync.Application.Mapping;

public enum IssueSeverity
{
    Error = 0,
    Warning = 1
}

public sealed record ValidationIssue(
    IssueSeverity Severity,
    string Code,
    string Message,
    string? SourceColumn = null,
    string? TargetField = null);

public sealed record ValidationResult(IReadOnlyList<ValidationIssue> Issues)
{
    public IEnumerable<ValidationIssue> Errors => Issues.Where(i => i.Severity == IssueSeverity.Error);
    public IEnumerable<ValidationIssue> Warnings => Issues.Where(i => i.Severity == IssueSeverity.Warning);
    public int ErrorCount => Errors.Count();
    public int WarningCount => Warnings.Count();

    /// <summary>A mapping can only be approved while this is true.</summary>
    public bool IsValid => ErrorCount == 0;
}