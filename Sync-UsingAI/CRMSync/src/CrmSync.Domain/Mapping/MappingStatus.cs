namespace CrmSync.Domain.Mapping;

/// <summary>Mapping lifecycle (design document, section 11): Draft, Validated, Approved, Retired.</summary>
public enum MappingStatus
{
    Draft,
    Validated,
    Approved,
    Retired
}

/// <summary>Values of sync.MappingRule.ReviewStatus.</summary>
public static class ReviewStatus
{
    public const string Pending = "Pending";
    public const string Accepted = "Accepted";
    public const string Rejected = "Rejected";
    public const string Edited = "Edited";
}