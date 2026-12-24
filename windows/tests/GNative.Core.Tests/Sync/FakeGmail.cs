using System.Net;
using System.Text;
using System.Text.Json.Nodes;

namespace GNative.Core.Tests.Sync;

internal sealed record FakeMessage(
    string Id,
    string ThreadId,
    IReadOnlySet<string> Labels,
    string Subject,
    string From,
    string To,
    long Date,
    string Body,
    string RfcId,
    string? SendToken);

internal enum FakeSendMode
{
    Normal,
    CreateButFail500,
}

/// <summary>What the fake Gmail holds. Touched only under <see cref="FakeGmail.With{T}"/>.</summary>
internal sealed class FakeState
{
    public Dictionary<string, FakeMessage> Messages { get; set; } = [];

    public int HistoryId { get; set; } = 1_000;

    public List<(int Id, JsonObject Json)> History { get; } = [];

    public bool HistoryExpired { get; set; }

    public bool Offline { get; set; }

    public FakeSendMode SendMode { get; set; }

    public List<string> SentRaw { get; } = [];

    public List<string> BatchModifies { get; } = [];

    public Dictionary<string, string> Drafts { get; set; } = [];

    public int Counter { get; set; }

    public List<string> Watches { get; } = [];

    public int Stops { get; set; }

    public int PeopleStatus { get; set; } = 200;

    public Dictionary<string, List<int>> Injected { get; } = [];

    /// <summary>Routes (<c>"METHOD /path-suffix"</c>) whose calls never get an answer.</summary>
    public HashSet<string> Hung { get; set; } = [];

    public int ThreadListCalls { get; set; }

    public int ThreadGetCalls { get; set; }

    public int HistoryCalls { get; set; }
}

internal sealed record FakeRequest(string Method, string Path, string Query, string Body);

/// <summary>An in-memory Gmail behind an <see cref="HttpMessageHandler"/>: threads, history, labels, sends and drafts. Ports FakeGmail.swift.</summary>
internal sealed class FakeGmail : HttpMessageHandler
{
    private const string Prefix = "/gmail/v1/users/me";
    private readonly object _gate = new();
    private readonly FakeState _state = new();
    private readonly List<FakeRequest> _requests = [];

    public FakeGmail(string email) => Email = email;

    public string Email { get; }

    public IReadOnlyList<FakeRequest> Requests
    {
        get
        {
            lock (_gate)
            {
                return [.. _requests];
            }
        }
    }

    // MARK: Test-side mutations

    public T With<T>(Func<FakeState, T> body)
    {
        lock (_gate)
        {
            return body(_state);
        }
    }

    public void With(Action<FakeState> body)
    {
        lock (_gate)
        {
            body(_state);
        }
    }

    public string AddMessage(
        string thread,
        string? id = null,
        IEnumerable<string>? labels = null,
        string subject = "Hello",
        string from = "carol@example.test",
        long ageSeconds = 0,
        string body = "plain body text")
    {
        lock (_gate)
        {
            _state.Counter++;
            var messageId = id ?? $"m-{thread}-{_state.Counter}";
            _state.Messages[messageId] = new FakeMessage(
                messageId,
                thread,
                new HashSet<string>(labels ?? ["INBOX", "UNREAD"]),
                subject,
                from,
                Email,
                1_700_000_000_000 - (ageSeconds * 1_000) + _state.Counter,
                body,
                $"{messageId}@example.test",
                null);
            Log(new JsonObject { ["messagesAdded"] = new JsonArray(Added(messageId, thread)) });
            return messageId;
        }
    }

    public void ChangeLabels(string id, IEnumerable<string>? add = null, IEnumerable<string>? remove = null)
    {
        lock (_gate)
        {
            var addList = (add ?? []).ToList();
            var removeList = (remove ?? []).ToList();
            Mutate(id, addList, removeList);
            var thread = _state.Messages.TryGetValue(id, out var message) ? message.ThreadId : id;
            var record = new JsonObject();
            if (addList.Count > 0)
            {
                record["labelsAdded"] = new JsonArray(Changed(id, thread, addList));
            }

            if (removeList.Count > 0)
            {
                record["labelsRemoved"] = new JsonArray(Changed(id, thread, removeList));
            }

            Log(record);
        }
    }

    public void DeleteMessage(string id)
    {
        lock (_gate)
        {
            var thread = _state.Messages.TryGetValue(id, out var message) ? message.ThreadId : id;
            _state.Messages.Remove(id);
            Log(new JsonObject { ["messagesDeleted"] = new JsonArray(Added(id, thread)) });
        }
    }

    /// <summary>Changes the mailbox without leaving a history record (what an expired history id looks like from outside).</summary>
    public void SilentlyChangeLabels(string id, IEnumerable<string>? add = null, IEnumerable<string>? remove = null)
    {
        lock (_gate)
        {
            Mutate(id, (add ?? []).ToList(), (remove ?? []).ToList());
            _state.HistoryId++;
        }
    }

    /// <summary>Every call to <c>"METHOD /path-suffix"</c> hangs: the request is accepted and never answered.</summary>
    public void Hang(string route) => With(state => state.Hung.Add(route));

    /// <summary>The next <paramref name="count"/> calls to <c>"METHOD /path-suffix"</c> answer with <paramref name="status"/>.</summary>
    public void FailNext(string route, int status, int count = 1) =>
        With(state =>
        {
            if (!state.Injected.TryGetValue(route, out var list))
            {
                list = [];
                state.Injected[route] = list;
            }

            list.AddRange(Enumerable.Repeat(status, count));
        });

    private void Mutate(string id, List<string> add, List<string> remove)
    {
        if (!_state.Messages.TryGetValue(id, out var message))
        {
            return;
        }

        var labels = new HashSet<string>(message.Labels);
        labels.UnionWith(add);
        labels.ExceptWith(remove);
        _state.Messages[id] = message with { Labels = labels };
    }

    private static JsonObject Added(string id, string thread) => new() { ["message"] = new JsonObject { ["id"] = id, ["threadId"] = thread } };

    private static JsonObject Changed(string id, string thread, List<string> labels) =>
        new() { ["message"] = new JsonObject { ["id"] = id, ["threadId"] = thread }, ["labelIds"] = new JsonArray([.. labels.Select(label => (JsonNode)label)]) };

    private void Log(JsonObject record)
    {
        _state.HistoryId++;
        record["id"] = _state.HistoryId.ToString(System.Globalization.CultureInfo.InvariantCulture);
        _state.History.Add((_state.HistoryId, record));
    }

    // MARK: Server side

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var body = request.Content is { } content ? await content.ReadAsByteArrayAsync(cancellationToken) : [];
        var path = Uri.UnescapeDataString(request.RequestUri!.AbsolutePath);
        var query = ParseQuery(request.RequestUri.Query);
        var method = request.Method.Method;
        lock (_gate)
        {
            _requests.Add(new FakeRequest(method, path, request.RequestUri.Query.TrimStart('?'), Encoding.UTF8.GetString(body)));
        }

        if (With(state => state.Offline))
        {
            throw new HttpRequestException(HttpRequestError.ConnectionError, "offline");
        }

        var route = $"{method} {path}";
        if (With(state => state.Hung.Any(suffix => route.EndsWith(suffix, StringComparison.Ordinal))))
        {
            await Task.Delay(Timeout.Infinite, cancellationToken);
        }

        if (NextInjectedFailure(route) is { } status)
        {
            return Reply(status, $"{{\"error\":{{\"code\":{status},\"message\":\"injected\"}}}}");
        }

        var local = path.StartsWith(Prefix, StringComparison.Ordinal) ? path[Prefix.Length..] : path;
        string? Param(string name) => query.FirstOrDefault(pair => pair.Key == name).Value;
        return (method, local) switch
        {
            ("GET", "/profile") => Json(new JsonObject { ["emailAddress"] = Email, ["historyId"] = With(state => state.HistoryId).ToString(System.Globalization.CultureInfo.InvariantCulture) }),
            ("GET", "/labels") => Labels(),
            ("GET", "/threads") => ListThreads(Param("labelIds"), int.TryParse(Param("maxResults"), out var max) ? max : 100, Param("pageToken")),
            ("GET", "/history") => History(int.TryParse(Param("startHistoryId"), out var start) ? start : 0),
            ("POST", "/messages/batchModify") => BatchModify(body),
            ("POST", "/messages/send") => Send(body),
            ("GET", "/messages") => ListMessages(Param("q") ?? string.Empty),
            ("GET", "/drafts") => Json(new JsonObject
            {
                ["drafts"] = new JsonArray([.. With(state => state.Drafts.Keys.Order(StringComparer.Ordinal).ToList())
                    .Select(id => (JsonNode)new JsonObject { ["id"] = id, ["message"] = new JsonObject { ["id"] = "dm-" + id, ["threadId"] = "dt-" + id } })]),
            }),
            ("POST", "/drafts") => SaveDraft(local, body),
            ("PUT", _) when local.StartsWith("/drafts/", StringComparison.Ordinal) => SaveDraft(local, body),
            ("DELETE", _) when local.StartsWith("/drafts/", StringComparison.Ordinal) => DeleteDraft(local["/drafts/".Length..]),
            _ => Other(method, path, local, body),
        };
    }

    private static List<KeyValuePair<string, string>> ParseQuery(string query) =>
        [.. query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries).Select(part =>
        {
            var split = part.Split('=', 2);
            return new KeyValuePair<string, string>(Uri.UnescapeDataString(split[0].Replace('+', ' ')), split.Length > 1 ? Uri.UnescapeDataString(split[1].Replace('+', ' ')) : string.Empty);
        })];

    private int? NextInjectedFailure(string route) =>
        With(state =>
        {
            var key = state.Injected.Keys.FirstOrDefault(suffix => route.EndsWith(suffix, StringComparison.Ordinal) && state.Injected[suffix].Count > 0);
            if (key is null)
            {
                return (int?)null;
            }

            var status = state.Injected[key][0];
            state.Injected[key].RemoveAt(0);
            return status;
        });

    private HttpResponseMessage Other(string method, string path, string local, byte[] body)
    {
        if (method == "POST" && local == "/watch")
        {
            With(state => state.Watches.Add(Encoding.UTF8.GetString(body)));
            return Json(new JsonObject { ["historyId"] = "1", ["expiration"] = "4102444800000" });
        }

        if (method == "POST" && local == "/stop")
        {
            With(state => state.Stops++);
            return Reply(204, string.Empty);
        }

        if (path.StartsWith("/v1/", StringComparison.Ordinal))
        {
            var status = With(state => state.PeopleStatus);
            if (status != 200)
            {
                return Reply(status, $"{{\"error\":{{\"code\":{status},\"message\":\"scope\"}}}}");
            }

            var key = path.Contains("otherContacts", StringComparison.Ordinal) ? "otherContacts" : "connections";
            var person = new JsonObject
            {
                ["resourceName"] = "people/" + key,
                ["names"] = new JsonArray(new JsonObject { ["displayName"] = "Dana Example" }),
                ["emailAddresses"] = new JsonArray(new JsonObject { ["value"] = "dana@example.test" }),
            };
            return Json(new JsonObject { [key] = new JsonArray(person), ["nextSyncToken"] = "sync-1" });
        }

        if (local.StartsWith("/threads/", StringComparison.Ordinal))
        {
            return GetThread(local["/threads/".Length..]);
        }

        if (local.StartsWith("/messages/", StringComparison.Ordinal))
        {
            return GetMessage(local["/messages/".Length..]);
        }

        if (local.StartsWith("/drafts/", StringComparison.Ordinal))
        {
            var id = local["/drafts/".Length..];
            return With(state => state.Drafts.ContainsKey(id))
                ? Json(new JsonObject { ["id"] = id, ["message"] = new JsonObject { ["id"] = "dm-" + id, ["threadId"] = "dt-" + id } })
                : Reply(404, "{\"error\":{\"code\":404,\"message\":\"nope\"}}");
        }

        return Reply(404, $"{{\"error\":{{\"code\":404,\"message\":\"unrouted {method} {local}\"}}}}");
    }

    private static HttpResponseMessage Reply(int status, string json) =>
        new((HttpStatusCode)status) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    private static HttpResponseMessage Json(JsonNode node) => Reply(200, node.ToJsonString());

    private static HttpResponseMessage Labels()
    {
        var labels = new JsonArray();
        foreach (var id in new[] { "INBOX", "SENT", "DRAFT", "TRASH", "SPAM", "UNREAD", "STARRED" })
        {
            labels.Add(new JsonObject { ["id"] = id, ["name"] = id, ["type"] = "system" });
        }

        labels.Add(new JsonObject { ["id"] = "Label_1", ["name"] = "Projects", ["type"] = "user" });
        return Json(new JsonObject { ["labels"] = labels });
    }

    private HttpResponseMessage ListThreads(string? label, int max, string? token) =>
        With(state =>
        {
            state.ThreadListCalls++;
            var inLabel = state.Messages.Values.Where(message => label is null || message.Labels.Contains(label)).ToList();
            var newest = new Dictionary<string, long>();
            foreach (var message in inLabel)
            {
                newest[message.ThreadId] = Math.Max(newest.GetValueOrDefault(message.ThreadId), message.Date);
            }

            var ordered = newest.OrderByDescending(pair => pair.Value).ThenBy(pair => pair.Key, StringComparer.Ordinal).Select(pair => pair.Key).ToList();
            var offset = token is not null && token.StartsWith("off:", StringComparison.Ordinal) ? int.Parse(token[4..], System.Globalization.CultureInfo.InvariantCulture) : 0;
            var page = ordered.Skip(offset).Take(max).ToList();
            var json = new JsonObject
            {
                ["threads"] = new JsonArray([.. page.Select(id => (JsonNode)new JsonObject { ["id"] = id, ["snippet"] = "s", ["historyId"] = "1" })]),
            };
            if (offset + max < ordered.Count)
            {
                json["nextPageToken"] = "off:" + (offset + max).ToString(System.Globalization.CultureInfo.InvariantCulture);
            }

            return Json(json);
        });

    private HttpResponseMessage History(int start) =>
        With(state =>
        {
            state.HistoryCalls++;
            if (state.HistoryExpired || start < 0)
            {
                return Reply(404, "{\"error\":{\"code\":404,\"message\":\"expired\"}}");
            }

            var records = new JsonArray([.. state.History.Where(entry => entry.Id > start).Select(entry => (JsonNode)JsonNode.Parse(entry.Json.ToJsonString())!)]);
            return Json(new JsonObject { ["history"] = records, ["historyId"] = state.HistoryId.ToString(System.Globalization.CultureInfo.InvariantCulture) });
        });

    private HttpResponseMessage BatchModify(byte[] body)
    {
        lock (_gate)
        {
            if (JsonNode.Parse(body) is not JsonObject json || json["ids"] is not JsonArray ids)
            {
                return Reply(400, "{}");
            }

            _state.BatchModifies.Add(Encoding.UTF8.GetString(body));
            var add = (json["addLabelIds"] as JsonArray)?.Select(node => node!.GetValue<string>()).ToList() ?? [];
            var remove = (json["removeLabelIds"] as JsonArray)?.Select(node => node!.GetValue<string>()).ToList() ?? [];
            foreach (var node in ids)
            {
                var id = node!.GetValue<string>();
                Mutate(id, add, remove);
                var thread = _state.Messages.TryGetValue(id, out var message) ? message.ThreadId : id;
                var record = new JsonObject();
                if (add.Count > 0)
                {
                    record["labelsAdded"] = new JsonArray(Changed(id, thread, add));
                }

                if (remove.Count > 0)
                {
                    record["labelsRemoved"] = new JsonArray(Changed(id, thread, remove));
                }

                Log(record);
            }

            return Reply(204, string.Empty);
        }
    }

    private HttpResponseMessage Send(byte[] body)
    {
        lock (_gate)
        {
            if (JsonNode.Parse(body) is not JsonObject json || json["raw"]?.GetValue<string>() is not { } raw)
            {
                return Reply(400, "{}");
            }

            var base64 = raw.Replace('-', '+').Replace('_', '/');
            base64 += new string('=', (4 - (base64.Length % 4)) % 4);
            var text = Encoding.UTF8.GetString(Convert.FromBase64String(base64));
            _state.SentRaw.Add(text);
            _state.Counter++;
            var id = $"sent-{_state.Counter}";
            var thread = json["threadId"]?.GetValue<string>() ?? $"t-{id}";
            string? Header(string name) =>
                text.Split("\r\n").FirstOrDefault(line => line.StartsWith(name + ":", StringComparison.OrdinalIgnoreCase)) is { } line ? line[(name.Length + 1)..].Trim() : null;
            _state.Messages[id] = new FakeMessage(
                id,
                thread,
                new HashSet<string> { "SENT" },
                Header("Subject") ?? string.Empty,
                Email,
                Header("To") ?? string.Empty,
                1_700_000_000_000 + _state.Counter,
                "sent",
                (Header("Message-ID") ?? string.Empty).Trim('<', '>'),
                Header("X-Gnative-Send-Id"));
            Log(new JsonObject { ["messagesAdded"] = new JsonArray(Added(id, thread)) });
            return _state.SendMode == FakeSendMode.CreateButFail500
                ? Reply(500, "{\"error\":{\"code\":500,\"message\":\"boom\"}}")
                : Json(new JsonObject { ["id"] = id, ["threadId"] = thread });
        }
    }

    private HttpResponseMessage ListMessages(string query) =>
        With(state =>
        {
            var found = state.Messages.Values.Where(message => message.Labels.Contains("SENT")).ToList();
            var marker = query.IndexOf("rfc822msgid:", StringComparison.Ordinal);
            if (marker >= 0)
            {
                var wanted = query[(marker + "rfc822msgid:".Length)..].Trim();
                found = [.. found.Where(message => message.RfcId == wanted)];
            }

            return Json(new JsonObject
            {
                ["messages"] = new JsonArray([.. found.OrderBy(message => message.Id, StringComparer.Ordinal)
                    .Select(message => (JsonNode)new JsonObject { ["id"] = message.Id, ["threadId"] = message.ThreadId })]),
            });
        });

    private HttpResponseMessage GetMessage(string id) =>
        With(state => state.Messages.TryGetValue(id, out var message)
            ? Json(MessageJson(message))
            : Reply(404, "{\"error\":{\"code\":404,\"message\":\"nope\"}}"));

    private HttpResponseMessage GetThread(string id) =>
        With(state =>
        {
            state.ThreadGetCalls++;
            var messages = state.Messages.Values.Where(message => message.ThreadId == id).OrderBy(message => message.Date).ToList();
            return messages.Count == 0
                ? Reply(404, "{\"error\":{\"code\":404,\"message\":\"nope\"}}")
                : Json(new JsonObject
                {
                    ["id"] = id,
                    ["historyId"] = state.HistoryId.ToString(System.Globalization.CultureInfo.InvariantCulture),
                    ["messages"] = new JsonArray([.. messages.Select(message => (JsonNode)MessageJson(message))]),
                });
        });

    private static JsonObject MessageJson(FakeMessage message)
    {
        var data = Convert.ToBase64String(Encoding.UTF8.GetBytes(message.Body)).Replace('+', '-').Replace('/', '_');
        var headers = new JsonArray(
            new JsonObject { ["name"] = "Subject", ["value"] = message.Subject },
            new JsonObject { ["name"] = "From", ["value"] = message.From },
            new JsonObject { ["name"] = "To", ["value"] = message.To },
            new JsonObject { ["name"] = "Message-ID", ["value"] = $"<{message.RfcId}>" });
        if (message.SendToken is { } token)
        {
            headers.Add(new JsonObject { ["name"] = "X-Gnative-Send-Id", ["value"] = token });
        }

        return new JsonObject
        {
            ["id"] = message.Id,
            ["threadId"] = message.ThreadId,
            ["labelIds"] = new JsonArray([.. message.Labels.Order(StringComparer.Ordinal).Select(label => (JsonNode)label)]),
            ["snippet"] = "snippet",
            ["historyId"] = "1",
            ["internalDate"] = message.Date.ToString(System.Globalization.CultureInfo.InvariantCulture),
            ["sizeEstimate"] = 500,
            ["payload"] = new JsonObject
            {
                ["mimeType"] = "text/plain",
                ["headers"] = headers,
                ["body"] = new JsonObject { ["size"] = message.Body.Length, ["data"] = data },
            },
        };
    }

    private HttpResponseMessage SaveDraft(string path, byte[] body) =>
        With(state =>
        {
            var raw = (JsonNode.Parse(body) as JsonObject)?["message"]?["raw"]?.GetValue<string>() ?? string.Empty;
            string id;
            if (path.StartsWith("/drafts/", StringComparison.Ordinal))
            {
                id = path["/drafts/".Length..];
            }
            else
            {
                state.Counter++;
                id = $"d-{state.Counter}";
            }

            state.Drafts[id] = raw;
            return Json(new JsonObject { ["id"] = id, ["message"] = new JsonObject { ["id"] = "dm-" + id, ["threadId"] = "dt-" + id } });
        });

    private HttpResponseMessage DeleteDraft(string id)
    {
        With(state => state.Drafts.Remove(id));
        return Reply(204, string.Empty);
    }
}
