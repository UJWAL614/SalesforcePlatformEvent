namespace CrmSync.Application.Abstractions;

public sealed record PromptGuardResult(bool IsAllowed, string? Reason)
{
    public static PromptGuardResult Ok() => new(true, null);
    public static PromptGuardResult Reject(string reason) => new(false, reason);
}

/// <summary>
/// Checks a typed instruction before it reaches the LLM: length cap, real data
/// (emails, phone numbers, long digit strings) and attempts to override the rules.
/// A rejected instruction becomes an HTTP 400 with the reason.
/// </summary>
public interface IPromptGuard
{
    PromptGuardResult Check(string? instruction);
}