using System.Globalization;

namespace GNative.Core.Gmail;

public sealed partial class GmailClient
{
    private const string PersonFields = "names,emailAddresses,photos";

    private sealed record ConnectionsResponse
    {
        public IReadOnlyList<Contact>? Connections { get; init; }

        public string? NextPageToken { get; init; }

        public string? NextSyncToken { get; init; }
    }

    private sealed record OtherContactsResponse
    {
        public IReadOnlyList<Contact>? OtherContacts { get; init; }

        public string? NextPageToken { get; init; }

        public string? NextSyncToken { get; init; }
    }

    /// <summary><c>people.connections.list</c> (needs <c>contacts.readonly</c>). The People API has its own quota: nothing is charged to Gmail's.</summary>
    public async Task<ContactsPage> ListConnectionsAsync(
        int pageSize = 1_000,
        string? pageToken = null,
        string? syncToken = null,
        CancellationToken cancellationToken = default)
    {
        List<KeyValuePair<string, string?>> query =
        [
            Call.Item("personFields", PersonFields),
            Call.Item("pageSize", pageSize.ToString(CultureInfo.InvariantCulture)),
            Call.Item("requestSyncToken", "true"),
        ];
        AddTokens(query, pageToken, syncToken);
        var call = new Call
        {
            Operation = "people.connections.list",
            Method = "GET",
            Path = "/v1/people/me/connections",
            Query = query,
            Cost = 0,
            Service = Service.People,
        };
        var response = await FetchAsync<ConnectionsResponse>(call, cancellationToken).ConfigureAwait(false);
        return new ContactsPage(response.Connections ?? [], response.NextPageToken, response.NextSyncToken);
    }

    /// <summary><c>otherContacts.list</c> (people the user wrote to; needs <c>contacts.other.readonly</c>).</summary>
    public async Task<ContactsPage> ListOtherContactsAsync(
        int pageSize = 1_000,
        string? pageToken = null,
        string? syncToken = null,
        CancellationToken cancellationToken = default)
    {
        List<KeyValuePair<string, string?>> query =
        [
            Call.Item("readMask", PersonFields),
            Call.Item("pageSize", Math.Min(pageSize, 1_000).ToString(CultureInfo.InvariantCulture)),
            Call.Item("requestSyncToken", "true"),
        ];
        AddTokens(query, pageToken, syncToken);
        var call = new Call
        {
            Operation = "people.otherContacts.list",
            Method = "GET",
            Path = "/v1/otherContacts",
            Query = query,
            Cost = 0,
            Service = Service.People,
        };
        var response = await FetchAsync<OtherContactsResponse>(call, cancellationToken).ConfigureAwait(false);
        return new ContactsPage(response.OtherContacts ?? [], response.NextPageToken, response.NextSyncToken);
    }

    private static void AddTokens(List<KeyValuePair<string, string?>> query, string? pageToken, string? syncToken)
    {
        if (pageToken is not null)
        {
            query.Add(Call.Item("pageToken", pageToken));
        }

        if (syncToken is not null)
        {
            query.Add(Call.Item("syncToken", syncToken));
        }
    }
}
