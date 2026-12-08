using CrmSync.Application.Sync;

namespace CrmSync.Application.Abstractions;

/// <summary>The push use cases. Preview comes first; dry run and the real push are added on top of it.</summary>
public interface IPushService
{
    /// <summary>
    /// Maps the first rows that match the filter and returns the payloads, with phone and email values masked.
    /// Writes nothing. The mapping must be Validated or Approved (409 otherwise).
    /// </summary>
    Task<PushPreview> PreviewAsync(PushPreviewCommand command, CancellationToken ct = default);
}
