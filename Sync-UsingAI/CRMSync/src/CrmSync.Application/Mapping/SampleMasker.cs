using System.Text;

namespace CrmSync.Application.Mapping;

/// <summary>
/// Turns real sample values into their "shape" so the LLM sees formats, not customer data:
/// letters become a/A, digits become 9, punctuation stays. Short values (3 characters or fewer),
/// such as status codes ("A", "P"), are kept because they help with picklist mapping.
/// </summary>
public static class SampleMasker
{
    public const int KeepIfShorterThan = 4;

    public static string? Mask(string? value)
    {
        if (value is null) return null;
        if (value.Length < KeepIfShorterThan) return value;

        var sb = new StringBuilder(value.Length);
        foreach (var ch in value)
        {
            if (char.IsDigit(ch)) sb.Append('9');
            else if (char.IsUpper(ch)) sb.Append('A');
            else if (char.IsLetter(ch)) sb.Append('a');
            else sb.Append(ch);
        }
        return sb.ToString();
    }

    public static IReadOnlyDictionary<string, string?> MaskRow(IReadOnlyDictionary<string, string?> row) =>
        row.ToDictionary(kv => kv.Key, kv => Mask(kv.Value));
}