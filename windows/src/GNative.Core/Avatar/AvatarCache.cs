using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace GNative.Core.Avatar;

/// <summary>A stored record: where an image came from and when. <c>File</c> null is a stored failure.</summary>
internal sealed record CacheRecord(string Subject, string? Url, string? File, ulong At)
{
    /// <summary>Is the record still good at <paramref name="now"/> (Unix seconds)?</summary>
    internal bool IsFresh(ulong now)
    {
        var ttl = File is null ? AvatarCache.MissTtl : AvatarCache.HitTtl;
        return (now >= At ? now - At : 0) < ttl;
    }
}

/// <summary>A downloaded image: where it came from, its extension and its bytes.</summary>
internal sealed record CacheHit(string Url, string Ext, ReadOnlyMemory<byte> Bytes);

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(CacheRecord))]
internal sealed partial class AvatarJsonContext : JsonSerializerContext;

/// <summary>
/// Disk cache: one image file and one JSON record per address or domain.
/// A hit is good for 7 days and a miss for 1 day (so it is not retried right away). Past the deadline the old image is still
/// served until the sync fetches again: better an old photo than initials flickering.
/// </summary>
internal sealed class AvatarCache(string directory)
{
    internal const ulong HitTtl = 7 * 24 * 3600;
    internal const ulong MissTtl = 24 * 3600;

    internal string Directory { get; } = directory;

    /// <summary>FNV-1a, 64 bits: a short, stable file name.</summary>
    internal static ulong Fnv(string text)
    {
        var hash = 0xcbf29ce484222325UL;
        foreach (var value in Encoding.UTF8.GetBytes(text))
        {
            hash = (hash ^ value) * 0x100000001b3UL;
        }

        return hash;
    }

    internal static string Stem(string subject)
    {
        var readable = new StringBuilder();
        var count = 0;
        foreach (var rune in subject.EnumerateRunes())
        {
            if (count++ >= 40)
            {
                break;
            }

            var ok = rune.IsAscii && (char.IsAsciiLetterOrDigit((char)rune.Value) || rune.Value is '.' or '-');
            readable.Append(ok ? (char)rune.Value : '_');
        }

        return readable + "-" + Fnv(subject).ToString("x16", System.Globalization.CultureInfo.InvariantCulture);
    }

    private string NamespaceDirectory(string ns) => Path.Combine(Directory, ns);

    internal CacheRecord? Get(string ns, string subject)
    {
        var path = Path.Combine(NamespaceDirectory(ns), Stem(subject) + ".json");
        try
        {
            var record = JsonSerializer.Deserialize(File.ReadAllBytes(path), AvatarJsonContext.Default.CacheRecord);
            return record is not null && record.Subject == subject ? record : null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    /// <summary>The record's image file, when it exists.</summary>
    internal string? ImagePath(string ns, CacheRecord record)
    {
        if (record.File is null)
        {
            return null;
        }

        var path = Path.Combine(NamespaceDirectory(ns), record.File);
        return File.Exists(path) ? path : null;
    }

    internal string? LookupImage(string ns, string subject) => Get(ns, subject) is { } record ? ImagePath(ns, record) : null;

    /// <summary>Writes the image and the record (each through an atomic write, so a file is never half written).</summary>
    internal void PutHit(string ns, string subject, CacheHit hit, ulong now)
    {
        var dir = NamespaceDirectory(ns);
        System.IO.Directory.CreateDirectory(dir);
        var file = Stem(subject) + "." + hit.Ext;
        WriteAtomic(Path.Combine(dir, file), hit.Bytes.Span);
        var old = Get(ns, subject);
        PutRecord(ns, new CacheRecord(subject, hit.Url, file, now));
        // New extension: remove the old image.
        if (old?.File is { } oldFile && oldFile != file)
        {
            try
            {
                File.Delete(Path.Combine(dir, oldFile));
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                // A stale image left behind is harmless: the record no longer points at it.
            }
        }
    }

    /// <summary>Stores a failure. If there already is an image (from before) it is kept and only the date moves, so it is not retried.</summary>
    internal void PutMiss(string ns, string subject, string? url, ulong now)
    {
        System.IO.Directory.CreateDirectory(NamespaceDirectory(ns));
        if (Get(ns, subject) is { } kept && ImagePath(ns, kept) is not null)
        {
            PutRecord(ns, kept with { At = now });
        }
        else
        {
            PutRecord(ns, new CacheRecord(subject, url, null, now));
        }
    }

    private void PutRecord(string ns, CacheRecord record)
    {
        var path = Path.Combine(NamespaceDirectory(ns), Stem(record.Subject) + ".json");
        WriteAtomic(path, JsonSerializer.SerializeToUtf8Bytes(record, AvatarJsonContext.Default.CacheRecord));
    }

    private static void WriteAtomic(string path, ReadOnlySpan<byte> bytes)
    {
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllBytes(temporary, bytes);
            File.Move(temporary, path, overwrite: true);
        }
        catch
        {
            try
            {
                File.Delete(temporary);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                // Nothing more to do: the original failure is rethrown below.
            }

            throw;
        }
    }
}
