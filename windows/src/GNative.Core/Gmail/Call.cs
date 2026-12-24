namespace GNative.Core.Gmail;

internal enum Service
{
    Gmail,
    People,
}

/// <summary>One HTTP call of the Gmail or People API, before it is sent.</summary>
internal sealed record Call
{
    public const string GmailPrefix = "/gmail/v1/users/me";

    public required string Operation { get; init; }

    public required string Method { get; init; }

    /// <summary>Full path from the host root (<c>/gmail/v1/users/me/messages</c>).</summary>
    public required string Path { get; init; }

    public IReadOnlyList<KeyValuePair<string, string?>> Query { get; init; } = [];

    public byte[]? Body { get; init; }

    public string ContentType { get; init; } = "application/json";

    public required int Cost { get; init; }

    public RetryClass Retry { get; init; } = RetryClass.Idempotent;

    public Service Service { get; init; } = Service.Gmail;

    public string PathAndQuery => Query.Count == 0 ? Path : Path + "?" + UrlEncoding.Query(Query);

    public static Call ForGmail(
        string operation,
        string method,
        string suffix,
        int cost,
        RetryClass retry = RetryClass.Idempotent,
        IReadOnlyList<KeyValuePair<string, string?>>? query = null,
        byte[]? body = null) =>
        new()
        {
            Operation = operation,
            Method = method,
            Path = GmailPrefix + suffix,
            Query = query ?? [],
            Body = body,
            Cost = cost,
            Retry = retry,
        };

    public static KeyValuePair<string, string?> Item(string name, string? value) => new(name, value);
}
