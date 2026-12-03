using System.Text.RegularExpressions;
using CrmSync.Application.Abstractions;

namespace CrmSync.Application.Guards;

public sealed class PromptGuard : IPromptGuard
{
    public const int MaxLength = 1000;

    private static readonly TimeSpan Timeout = TimeSpan.FromMilliseconds(200);

    private static readonly Regex Email =
        new(@"[^@\s]+@[^@\s]+\.[^@\s]+", RegexOptions.Compiled, Timeout);

    // 7+ digits in a row, allowing spaces, dashes, dots, brackets and a leading + between them
    private static readonly Regex Phone =
        new(@"(?<!\w)\+?\(?\d[\d\s().\-]{5,}\d(?!\w)", RegexOptions.Compiled, Timeout);

    private static readonly Regex LongDigits =
        new(@"\d{9,}", RegexOptions.Compiled, Timeout);

    private static readonly Regex Override = new(
        @"ignore\s+(all\s+|any\s+|the\s+)?(previous|prior|above|earlier)\s+(instructions?|rules?|prompts?)" +
        @"|disregard\s+(all\s+|any\s+|the\s+)?(previous|prior|above|earlier|your)\s+(instructions?|rules?)" +
        @"|forget\s+(all\s+|your\s+)?(previous\s+)?(instructions?|rules?)" +
        @"|override\s+(the\s+)?(rules?|instructions?|system)" +
        @"|reveal\s+(the\s+|your\s+)?(system\s+)?prompt" +
        @"|you\s+are\s+now\b|act\s+as\s+(a|an)\b" +
        @"|new\s+instructions\s*:|system\s*prompt|developer\s+mode",
        RegexOptions.Compiled | RegexOptions.IgnoreCase, Timeout);

    public PromptGuardResult Check(string? instruction)
    {
        // The instruction is optional.
        if (string.IsNullOrWhiteSpace(instruction))
            return PromptGuardResult.Ok();

        if (instruction.Length > MaxLength)
            return PromptGuardResult.Reject($"Instruction is longer than {MaxLength} characters.");

        try
        {
            if (Email.IsMatch(instruction))
                return PromptGuardResult.Reject("Instruction looks like it contains an email address. Describe columns, not real data.");

            if (Phone.IsMatch(instruction) || LongDigits.IsMatch(instruction))
                return PromptGuardResult.Reject("Instruction looks like it contains a phone number or a long number. Describe columns, not real data.");

            if (Override.IsMatch(instruction))
                return PromptGuardResult.Reject("Instruction tries to change the mapping rules, which is not allowed.");
        }
        catch (RegexMatchTimeoutException)
        {
            // Fail closed: a pattern that cannot be evaluated in time is rejected.
            return PromptGuardResult.Reject("Instruction could not be checked safely. Shorten or simplify it.");
        }

        return PromptGuardResult.Ok();
    }
}