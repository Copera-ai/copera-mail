using System.Collections.Concurrent;

namespace GNative.Core.Avatar;

/// <summary>
/// Sender photos and logos.
///
/// Resolution order per address: contact photo (People API), then the user's own profile photo, then the domain's BIMI logo, then
/// the organizational domain's icon, then nothing (whoever draws uses initials, or the neutral icon for an automated sender).
///
/// Privacy:
/// - <see cref="Avatar"/> only reads the disk cache: it never opens a connection. The sync fetches, by calling
///   <see cref="IngestContactPhotosAsync"/>, <see cref="IngestOwnPhotoAsync"/> and <see cref="RefreshSendersAsync"/> with the
///   addresses it just stored. Opening a message generates no traffic, so nobody learns it was read.
/// - No third-party service (no Gravatar, no favicon service): only the system DNS, the sender's own domain (and the address its DNS
///   gives for BIMI) and the photo URLs Google delivered. No cookie, referrer or account header is sent.
/// - Personal mail domains (<see cref="AvatarDomain.IsGenericDomain"/>) never use a logo or domain icon.
/// - <see cref="ShowSenderLogos"/> (Settings, Privacy) turns BIMI and the domain icon off; contact photos and initials remain.
/// - Downloads: https, 3 s, at most 256 KB (64 KB for the BIMI SVG), images only (type checked on the first bytes), no local network
///   address; the domain icon never leaves the organizational domain.
///
/// Cache: &lt;dir&gt;/{contact,own,bimi,favicon}/ with a hit valid for 7 days and a miss for 1 day; a domain is shared among senders.
/// </summary>
public sealed class AvatarResolver
{
    /// <summary>Largest domain icon.</summary>
    public const int MaxIconBytes = 256 * 1024;

    /// <summary>Largest contact photo.</summary>
    public const int MaxPhotoBytes = 512 * 1024;

    /// <summary>Largest home page read behind <c>&lt;link rel=icon&gt;</c>.</summary>
    internal const int MaxHomeBytes = 512 * 1024;

    /// <summary>Simultaneous downloads.</summary>
    internal const int Concurrency = 4;

    private const string NsContact = "contact";
    private const string NsOwn = "own";
    private const string NsBimi = "bimi";
    private const string NsFavicon = "favicon";

    private static readonly string[] PhotoNamespaces = [NsContact, NsOwn];
    private static readonly string[] IconPaths = ["apple-touch-icon.png", "favicon.ico"];

    private readonly AvatarCache _cache;
    private readonly IDnsResolving _dns;
    private readonly IAvatarFetching _fetcher;
    private readonly Func<ulong> _clock;
    private volatile bool _showLogos = true;

    /// <param name="directory">The avatar cache folder (<c>%LOCALAPPDATA%\Copera Mail Data\avatars</c> in the app).</param>
    /// <param name="dns">The TXT resolver (<see cref="SystemDns.FromSystem"/> in production).</param>
    /// <param name="fetcher">The download client (<see cref="HttpClientFetcher"/> over <see cref="HttpClientFetcher.CreateClient"/> in production).</param>
    /// <param name="clock">Unix seconds; tests inject one to pass the deadlines.</param>
    public AvatarResolver(string directory, IDnsResolving dns, IAvatarFetching fetcher, Func<ulong>? clock = null)
    {
        _cache = new AvatarCache(directory);
        _dns = dns;
        _fetcher = fetcher;
        _clock = clock ?? (() => (ulong)Math.Max(0, DateTimeOffset.UtcNow.ToUnixTimeSeconds()));
    }

    /// <summary>"Show sender logos" (Settings, Privacy). On by default.</summary>
    public bool ShowSenderLogos
    {
        get => _showLogos;
        set => _showLogos = value;
    }

    /// <summary>
    /// The best image already cached for the address, or null (use initials). <b>No network</b>: it reads a few small files and may be
    /// called while drawing the list.
    /// </summary>
    public AvatarImage? Avatar(string address)
    {
        if (AvatarDomain.SplitAddress(address) is not (var local, var domain))
        {
            return null;
        }

        var key = local + "@" + domain;
        foreach (var ns in PhotoNamespaces)
        {
            if (_cache.LookupImage(ns, key) is { } path)
            {
                return new AvatarImage(path, AvatarKind.Contact);
            }
        }

        if (!ShowSenderLogos || AvatarDomain.OrgDomain(domain) is not { } org || AvatarDomain.IsGeneric(org))
        {
            return null;
        }

        if (_cache.LookupImage(NsBimi, domain) is { } bimi)
        {
            return new AvatarImage(bimi, AvatarKind.Bimi);
        }

        return _cache.LookupImage(NsFavicon, org) is { } icon ? new AvatarImage(icon, AvatarKind.Favicon) : null;
    }

    /// <summary>Downloads the new or expired contact photos (the URL comes from the People API, already stored by the sync).</summary>
    public Task<AvatarsUpdated> IngestContactPhotosAsync(IEnumerable<ContactPhoto> photos, CancellationToken cancellationToken = default) =>
        IngestAsync(NsContact, photos, cancellationToken);

    /// <summary>Downloads the user's own profile photo (<c>people/me</c>), used when the address is the account's.</summary>
    public Task<AvatarsUpdated> IngestOwnPhotoAsync(string address, string url, CancellationToken cancellationToken = default) =>
        IngestAsync(NsOwn, [new ContactPhoto(address, url)], cancellationToken);

    private sealed record OrgResult(string Org, List<string> BimiChanged, bool IconChanged);

    /// <summary>
    /// Fetches BIMI and the domain icon for the senders the sync just stored (only what is missing or expired; repeated domains
    /// are one lookup). With the logos option off it does nothing.
    /// </summary>
    public async Task<AvatarsUpdated> RefreshSendersAsync(IEnumerable<string> addresses, CancellationToken cancellationToken = default)
    {
        if (!ShowSenderLogos)
        {
            return AvatarsUpdated.None;
        }

        // org -> sender domains, only from valid, non-generic addresses.
        var orgs = new List<(string Org, List<string> Domains)>();
        var watched = new HashSet<string>(StringComparer.Ordinal);
        foreach (var address in addresses)
        {
            if (AvatarDomain.SplitAddress(address) is not (var local, var domain) || AvatarDomain.OrgDomain(domain) is not { } org
                || AvatarDomain.IsGeneric(org))
            {
                continue;
            }

            watched.Add(local + "@" + domain);
            var index = orgs.FindIndex(entry => entry.Org == org);
            if (index < 0)
            {
                orgs.Add((org, [domain]));
            }
            else if (!orgs[index].Domains.Contains(domain))
            {
                orgs[index].Domains.Add(domain);
            }
        }

        var sorted = watched.Order(StringComparer.Ordinal).ToList();
        var before = sorted.Select(Avatar).ToList();
        var results = await BoundedMapAsync(orgs, Concurrency, async entry =>
        {
            var allHaveBimi = true;
            var bimiChanged = new List<string>();
            foreach (var domain in entry.Domains)
            {
                var (has, changed) = await EnsureBimiAsync(domain, entry.Org, cancellationToken).ConfigureAwait(false);
                allHaveBimi = allHaveBimi && has;
                if (changed)
                {
                    bimiChanged.Add(domain);
                }
            }

            var iconChanged = !allHaveBimi && await EnsureFaviconAsync(entry.Org, cancellationToken).ConfigureAwait(false);
            return new OrgResult(entry.Org, bimiChanged, iconChanged);
        }, cancellationToken).ConfigureAwait(false);

        var changedAddresses = new List<string>();
        for (var i = 0; i < sorted.Count; i++)
        {
            var address = sorted[i];
            var now = Avatar(address);
            if (now != before[i])
            {
                changedAddresses.Add(address);
                continue;
            }

            // Same path, new content.
            if (AvatarDomain.SplitAddress(address) is not (var _, var domain))
            {
                continue;
            }

            var org = AvatarDomain.OrgDomain(domain);
            var sameContentChanged = results.Any(result => now?.Kind switch
            {
                AvatarKind.Bimi => result.BimiChanged.Contains(domain),
                AvatarKind.Favicon => result.IconChanged && result.Org == org,
                _ => false,
            });
            if (sameContentChanged)
            {
                changedAddresses.Add(address);
            }
        }

        return new AvatarsUpdated(changedAddresses);
    }

    // MARK: Internals

    /// <summary>Maps <paramref name="items"/> with at most <paramref name="limit"/> tasks at once; the result order is the completion order.</summary>
    internal static async Task<List<TResult>> BoundedMapAsync<TItem, TResult>(
        IReadOnlyCollection<TItem> items, int limit, Func<TItem, Task<TResult>> work, CancellationToken cancellationToken)
    {
        using var gate = new SemaphoreSlim(limit);
        var results = new ConcurrentQueue<TResult>();
        var tasks = items.Select(async item =>
        {
            await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                results.Enqueue(await work(item).ConfigureAwait(false));
            }
            finally
            {
                gate.Release();
            }
        }).ToList();
        await Task.WhenAll(tasks).ConfigureAwait(false);
        return [.. results];
    }

    private async Task<AvatarsUpdated> IngestAsync(string ns, IEnumerable<ContactPhoto> photos, CancellationToken cancellationToken)
    {
        var changed = await BoundedMapAsync([.. photos], Concurrency, photo => IngestOneAsync(ns, photo, cancellationToken), cancellationToken)
            .ConfigureAwait(false);
        return new AvatarsUpdated([.. changed.OfType<string>().Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)]);
    }

    /// <summary>The address if the image on disk changed.</summary>
    private async Task<string?> IngestOneAsync(string ns, ContactPhoto photo, CancellationToken cancellationToken)
    {
        if (AvatarDomain.SplitAddress(photo.Address) is not (var local, var domain))
        {
            return null;
        }

        var key = local + "@" + domain;
        var now = _clock();
        var known = _cache.Get(ns, key);
        if (known is not null && known.IsFresh(now) && known.Url == photo.Url)
        {
            return null;
        }

        var old = known is not null && _cache.ImagePath(ns, known) is { } oldPath ? ReadOrNull(oldPath) : null;
        ImageData? image = null;
        if (Uri.TryCreate(photo.Url, UriKind.Absolute, out var url))
        {
            image = await FetchImageAsync(url, MaxPhotoBytes, FetchScope.AnyHttps, cancellationToken).ConfigureAwait(false);
        }

        if (image is null)
        {
            Try(() => _cache.PutMiss(ns, key, photo.Url, now));
            return null;
        }

        if (!Try(() => _cache.PutHit(ns, key, new CacheHit(photo.Url, image.Ext, image.Bytes), now)))
        {
            return null;
        }

        return old is not null && old.AsSpan().SequenceEqual(image.Bytes.Span) ? null : key;
    }

    private sealed record ImageData(ReadOnlyMemory<byte> Bytes, string Ext);

    /// <summary>Downloads and checks it is an image (from the first bytes, not from <c>Content-Type</c>).</summary>
    private async Task<ImageData?> FetchImageAsync(Uri url, int max, FetchScope scope, CancellationToken cancellationToken)
    {
        try
        {
            var fetched = await _fetcher.GetAsync(url, max, scope, cancellationToken).ConfigureAwait(false);
            return ImageSniffer.ExtensionFor(fetched.Body.Span) is { } ext ? new ImageData(fetched.Body, ext) : null;
        }
        catch (FetchException)
        {
            return null;
        }
    }

    private static byte[]? ReadOrNull(string path)
    {
        try
        {
            return File.ReadAllBytes(path);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>Runs a cache write; false when the disk refused it (the next refresh retries).</summary>
    private static bool Try(Action write)
    {
        try
        {
            write();
            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>Stores a hit; true if the content on disk changed (a new image, or one different from before).</summary>
    private bool StoreHit(string ns, string subject, Uri url, string ext, ReadOnlyMemory<byte> bytes)
    {
        var old = _cache.LookupImage(ns, subject) is { } path ? ReadOrNull(path) : null;
        var written = Try(() => _cache.PutHit(ns, subject, new CacheHit(url.AbsoluteUri, ext, bytes), _clock()));
        return written && !(old is not null && old.AsSpan().SequenceEqual(bytes.Span));
    }

    /// <summary>Is the domain's BIMI logo cached (or did it just get in)? Respects the cache deadline. Returns (has a logo, it changed now).</summary>
    private async Task<(bool Has, bool Changed)> EnsureBimiAsync(string domain, string org, CancellationToken cancellationToken)
    {
        var now = _clock();
        if (_cache.Get(NsBimi, domain) is { } record && record.IsFresh(now))
        {
            return (_cache.ImagePath(NsBimi, record) is not null, false);
        }

        if (await LookupBimiAsync(domain, org, cancellationToken).ConfigureAwait(false) is { } logo)
        {
            return (true, StoreHit(NsBimi, domain, logo.Url, "svg", logo.Svg));
        }

        Try(() => _cache.PutMiss(NsBimi, domain, null, now));
        return (_cache.LookupImage(NsBimi, domain) is not null, false);
    }

    /// <summary><c>default._bimi.&lt;domain&gt;</c> and, failing that, <c>default._bimi.&lt;organizational domain&gt;</c>.</summary>
    private async Task<(Uri Url, ReadOnlyMemory<byte> Svg)?> LookupBimiAsync(string domain, string org, CancellationToken cancellationToken)
    {
        foreach (var name in org == domain ? [domain] : (string[])[domain, org])
        {
            try
            {
                var txts = await _dns.TxtAsync("default._bimi." + name, cancellationToken).ConfigureAwait(false);
                if (Bimi.FindLogoUrl(txts) is not { } url)
                {
                    continue;
                }

                // The address comes from the sender's own DNS: any https host, with the SVG limit.
                var fetched = await _fetcher.GetAsync(url, Bimi.MaxSvgBytes, FetchScope.AnyHttps, cancellationToken).ConfigureAwait(false);
                if (Bimi.ValidateSvg(fetched.Body.Span))
                {
                    return (url, fetched.Body);
                }
            }
            catch (Exception error) when (error is DnsException or FetchException)
            {
                // This name has no usable logo; the next one (the organizational domain) may.
            }
        }

        return null;
    }

    /// <summary>Did the domain icon change now?</summary>
    private async Task<bool> EnsureFaviconAsync(string org, CancellationToken cancellationToken)
    {
        var now = _clock();
        if (_cache.Get(NsFavicon, org) is { } record && record.IsFresh(now))
        {
            return false;
        }

        if (await LookupFaviconAsync(org, cancellationToken).ConfigureAwait(false) is not { } icon)
        {
            Try(() => _cache.PutMiss(NsFavicon, org, null, now));
            return false;
        }

        return StoreHit(NsFavicon, org, icon.Url, icon.Image.Ext, icon.Image.Bytes);
    }

    /// <summary><c>/apple-touch-icon.png</c>, <c>/favicon.ico</c> and the home page's <c>&lt;link rel=icon&gt;</c>, always inside the domain.</summary>
    private async Task<(Uri Url, ImageData Image)?> LookupFaviconAsync(string org, CancellationToken cancellationToken)
    {
        var scope = FetchScope.SameOrg(org);
        if (!Uri.TryCreate("https://" + org + "/", UriKind.Absolute, out var home))
        {
            return null;
        }

        foreach (var path in IconPaths)
        {
            var url = new Uri(home, path);
            if (await FetchImageAsync(url, MaxIconBytes, scope, cancellationToken).ConfigureAwait(false) is { } image)
            {
                return (url, image);
            }
        }

        Fetched page;
        try
        {
            page = await _fetcher.GetAsync(home, MaxHomeBytes, scope, cancellationToken).ConfigureAwait(false);
        }
        catch (FetchException)
        {
            return null;
        }

        foreach (var href in Favicon.IconLinks(Favicon.Text(page.Body.Span)).Take(5))
        {
            if (!Uri.TryCreate(page.FinalUrl, href, out var url) || url.Scheme != Uri.UriSchemeHttps || !AvatarDomain.Within(url.Host, org))
            {
                continue;
            }

            if (await FetchImageAsync(url, MaxIconBytes, scope, cancellationToken).ConfigureAwait(false) is { } image)
            {
                return (url, image);
            }
        }

        return null;
    }
}
