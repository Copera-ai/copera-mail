using GNative.Core.Avatar;

namespace GNative.Core.Sync;

/// <summary>
/// What the sync tells the avatar layer after it stored something (the Swift engine forwards the same three calls). Optional: without
/// one, nothing is downloaded. Implementations must never throw for a network problem.
/// </summary>
public interface IAvatarIngest
{
    /// <summary>Downloads the new or expired contact photos (the URLs come from the People API, already stored).</summary>
    Task<AvatarsUpdated> IngestContactPhotosAsync(IReadOnlyList<ContactPhoto> photos, CancellationToken cancellationToken);

    /// <summary>Fetches BIMI logos and domain icons for the senders just stored (addresses only; never a subject or a body).</summary>
    Task<AvatarsUpdated> RefreshSendersAsync(IReadOnlyList<string> addresses, CancellationToken cancellationToken);
}

/// <summary>Connects the sync to the on-disk avatar cache.</summary>
public sealed class AvatarResolverIngest : IAvatarIngest
{
    private readonly AvatarResolver _resolver;

    public AvatarResolverIngest(AvatarResolver resolver)
    {
        ArgumentNullException.ThrowIfNull(resolver);
        _resolver = resolver;
    }

    public Task<AvatarsUpdated> IngestContactPhotosAsync(IReadOnlyList<ContactPhoto> photos, CancellationToken cancellationToken) =>
        _resolver.IngestContactPhotosAsync(photos, cancellationToken);

    public Task<AvatarsUpdated> RefreshSendersAsync(IReadOnlyList<string> addresses, CancellationToken cancellationToken) =>
        _resolver.RefreshSendersAsync(addresses, cancellationToken);
}
