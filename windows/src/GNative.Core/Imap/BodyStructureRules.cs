using System.Globalization;
using MailKit;
using MimeKit;

namespace GNative.Core.Imap;

/// <summary>The parts of a <c>BODYSTRUCTURE</c> that decide whether a message has attachments.</summary>
internal abstract record BodyNode;

/// <summary><c>(child child ... "subtype" [params disposition language location])</c>.</summary>
internal sealed record MultipartNode(IReadOnlyList<BodyNode> Children, string Subtype, string? Disposition) : BodyNode;

/// <summary>A leaf part. Names are lowercased; RFC 2231 forms count as the plain name.</summary>
internal sealed record SingleNode(
    string Type,
    string Subtype,
    IReadOnlySet<string> ParameterNames,
    bool HasContentId,
    string? Disposition,
    IReadOnlySet<string> DispositionParameterNames) : BodyNode;

/// <summary>
/// Tells from a <c>BODYSTRUCTURE</c> whether a message carries attachments, so the list can show the paperclip before any body is
/// downloaded. The rules are those of the Mac (IMAPBodyStructure.swift); shared/vectors/bodystructure.json holds the cases both engines pass.
/// </summary>
internal static class BodyStructureRules
{
    /// <summary>Parts that travel with a message but that no one calls an attachment (signatures).</summary>
    private static readonly HashSet<string> IgnoredSubtypes = new(["pkcs7-signature", "x-pkcs7-signature", "pgp-signature"], StringComparer.Ordinal);

    /// <summary>
    /// Whether the message has a part a person would call an attachment: any part with <c>Content-Disposition: attachment</c>; a forwarded
    /// message (<c>message/rfc822</c>) that is not inline; a named part that is not <c>text/*</c> nor multipart and is not inline. An inline
    /// image with a Content-ID inside <c>multipart/related</c> (a picture of the HTML body) does not count.
    /// </summary>
    public static bool HasAttachments(BodyNode structure)
    {
        ArgumentNullException.ThrowIfNull(structure);
        return Part(structure, parentIsRelated: false);
    }

    /// <summary>The same for what MailKit parsed from the server's answer.</summary>
    public static bool HasAttachments(BodyPart structure) => HasAttachments(FromMailKit(structure));

    /// <summary>The same for the text of a <c>BODYSTRUCTURE</c> item; <c>null</c> when it is not one.</summary>
    public static bool? HasAttachments(string structure) => Parse(structure) is { } node ? HasAttachments(node) : null;

    private static bool Part(BodyNode part, bool parentIsRelated)
    {
        if (part is MultipartNode multipart)
        {
            if (multipart.Disposition == "attachment")
            {
                return true;
            }

            var related = multipart.Subtype == "related";
            return multipart.Children.Any(child => Part(child, related));
        }

        return part is SingleNode single && Single(single, parentIsRelated);
    }

    private static bool Single(SingleNode part, bool parentIsRelated)
    {
        if (part.Disposition == "attachment")
        {
            return true;
        }

        if (IgnoredSubtypes.Contains(part.Subtype))
        {
            return false;
        }

        if (parentIsRelated && part.HasContentId)
        {
            return false;
        }

        if (part.Type == "message" && part.Subtype == "rfc822")
        {
            return part.Disposition != "inline";
        }

        if (part.Type is "text" or "multipart")
        {
            return false;
        }

        var named = part.ParameterNames.Concat(part.DispositionParameterNames).Any(name => name is "name" or "filename");
        return named && part.Disposition != "inline";
    }

    // MARK: MailKit

    private static BodyNode FromMailKit(BodyPart part)
    {
        ArgumentNullException.ThrowIfNull(part);
        if (part is BodyPartMultipart multipart)
        {
            return new MultipartNode(
                [.. multipart.BodyParts.Select(FromMailKit)],
                multipart.ContentType.MediaSubtype.ToLowerInvariant(),
                multipart.ContentDisposition?.Disposition?.ToLowerInvariant());
        }

        var basic = (BodyPartBasic)part;
        return new SingleNode(
            basic.ContentType.MediaType.ToLowerInvariant(),
            basic.ContentType.MediaSubtype.ToLowerInvariant(),
            Names(basic.ContentType.Parameters.Select(parameter => parameter.Name)),
            basic.ContentId is not null,
            basic.ContentDisposition?.Disposition?.ToLowerInvariant(),
            Names((basic.ContentDisposition?.Parameters ?? []).Select(parameter => parameter.Name)));
    }

    private static HashSet<string> Names(IEnumerable<string> names)
    {
        var result = new HashSet<string>(StringComparer.Ordinal);
        foreach (var raw in names)
        {
            var name = raw.ToLowerInvariant();
            var star = name.IndexOf('*', StringComparison.Ordinal);
            _ = result.Add(star >= 0 ? name[..star] : name);
        }

        return result;
    }

    // MARK: Text (the shared vectors; the same positional reading as the Mac's parser)

    /// <summary>One IMAP value: a list, or a string (<c>null</c> text is NIL).</summary>
    private sealed record Value(IReadOnlyList<Value>? Items, string? Text);

    internal static BodyNode? Parse(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var index = 0;
        try
        {
            var value = ReadValue(text, ref index);
            return value?.Items is not null ? Node(value) : null;
        }
        catch (FormatException)
        {
            return null;
        }
    }

    private static Value? ReadValue(string text, ref int index)
    {
        while (index < text.Length && char.IsWhiteSpace(text[index]))
        {
            index++;
        }

        if (index >= text.Length)
        {
            return null;
        }

        if (text[index] == '(')
        {
            index++;
            var items = new List<Value>();
            while (true)
            {
                while (index < text.Length && char.IsWhiteSpace(text[index]))
                {
                    index++;
                }

                if (index >= text.Length)
                {
                    throw new FormatException("unterminated list");
                }

                if (text[index] == ')')
                {
                    index++;
                    return new Value(items, null);
                }

                items.Add(ReadValue(text, ref index) ?? throw new FormatException("missing value"));
            }
        }

        if (text[index] == '"')
        {
            index++;
            var builder = new System.Text.StringBuilder();
            while (index < text.Length && text[index] != '"')
            {
                if (text[index] == '\\' && index + 1 < text.Length)
                {
                    index++;
                }

                _ = builder.Append(text[index++]);
            }

            if (index >= text.Length)
            {
                throw new FormatException("unterminated string");
            }

            index++;
            return new Value(null, builder.ToString());
        }

        var start = index;
        while (index < text.Length && !char.IsWhiteSpace(text[index]) && text[index] is not ('(' or ')'))
        {
            index++;
        }

        var atom = text[start..index];
        return atom.Equals("NIL", StringComparison.OrdinalIgnoreCase)
            ? new Value(null, null)
            : new Value(null, atom);
    }

    private static BodyNode? Node(Value part)
    {
        if (part.Items is not { Count: > 0 } items)
        {
            return null;
        }

        return items[0].Items is not null ? Multipart(items) : SinglePart(items);
    }

    private static MultipartNode Multipart(IReadOnlyList<Value> items)
    {
        var children = items.TakeWhile(item => item.Items is not null).ToList();
        var subtype = items.Skip(children.Count).FirstOrDefault()?.Text?.ToLowerInvariant() ?? string.Empty;
        var extension = items.Skip(children.Count + 1).ToList();
        var disposition = extension.Count > 1 ? DispositionName(extension[1]) : null;
        return new MultipartNode([.. children.Select(Node).OfType<BodyNode>()], subtype, disposition);
    }

    private static SingleNode? SinglePart(IReadOnlyList<Value> items)
    {
        if (items.Count < 7 || items[0].Text?.ToLowerInvariant() is not { } type || items[1].Text?.ToLowerInvariant() is not { } subtype)
        {
            return null;
        }

        // text/* has a line count after the size; message/rfc822 has an envelope, a body and a line count.
        var extensionIndex = type == "text" ? 8 : type == "message" && subtype == "rfc822" ? 10 : 7;
        string? disposition = null;
        IReadOnlySet<string> dispositionNames = new HashSet<string>();
        if (items.Count > extensionIndex + 1)
        {
            var value = items[extensionIndex + 1];
            disposition = DispositionName(value);
            if (value.Items is { Count: > 1 } parts)
            {
                dispositionNames = ParameterNames(parts[1]);
            }
        }

        return new SingleNode(type, subtype, ParameterNames(items[2]), items[3].Text is not null, disposition, dispositionNames);
    }

    private static string? DispositionName(Value value) => value.Items is { Count: > 0 } items ? items[0].Text?.ToLowerInvariant() : null;

    /// <summary>The lowercased names of a parameter list <c>("name" "x" "charset" "y")</c>.</summary>
    private static HashSet<string> ParameterNames(Value value)
    {
        var names = new List<string>();
        if (value.Items is { } items)
        {
            for (var index = 0; index < items.Count; index += 2)
            {
                if (items[index].Text is { } name)
                {
                    names.Add(name);
                }
            }
        }

        return Names(names);
    }
}
