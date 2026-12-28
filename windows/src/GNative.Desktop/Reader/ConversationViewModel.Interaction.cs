using GNative.Core.Mail;
using GNative.Core.Web;
using GNative.Desktop.ViewModels;

namespace GNative.Desktop.Reader;

public sealed partial class ConversationViewModel
{
    // MARK: Intents

    public void Perform(ConversationIntent intent)
    {
        ArgumentNullException.ThrowIfNull(intent);
        _lastIntent = intent;
        OnIntent(intent);
    }

    public void Reply(string messageId, bool all)
    {
        if (_currentKey is not { } key)
        {
            return;
        }

        _replyAll = all;
        _isReplyFocused = true;
        RaiseAll();
        Perform(all ? new ConversationIntent.ReplyAll(key, messageId) : new ConversationIntent.Reply(key, messageId));
    }

    public void DownloadAttachments(string messageId)
    {
        if (_currentKey is { } key)
        {
            Perform(new ConversationIntent.DownloadAttachments(key, messageId));
        }
    }

    public void Forward(string messageId)
    {
        if (_currentKey is { } key)
        {
            Perform(new ConversationIntent.Forward(key, messageId));
        }
    }

    public void ToggleStar(string messageId)
    {
        if (_currentKey is not { } key || _phase is not ConversationPhase.Loaded loaded)
        {
            return;
        }

        var messages = loaded.Content.Messages.ToList();
        var index = messages.FindIndex(message => message.Id == messageId);
        if (index < 0)
        {
            return;
        }

        messages[index] = messages[index] with { IsStarred = !messages[index].IsStarred };
        Phase = new ConversationPhase.Loaded(loaded.Content with { Messages = messages });
        Perform(new ConversationIntent.SetStarred(key, messageId, messages[index].IsStarred));
    }

    public void Unsnooze()
    {
        if (_currentKey is not { } key || _phase is not ConversationPhase.Loaded loaded)
        {
            return;
        }

        Phase = new ConversationPhase.Loaded(loaded.Content with { SnoozedUntil = null });
        Perform(new ConversationIntent.Unsnooze(key));
    }

    // MARK: Reply box

    public void ApplySuggestion(string text)
    {
        ReplyText = text;
        IsReplyFocused = true;
    }

    /// <summary>Stops a load that is still running.</summary>
    public void Dispose()
    {
        if (_provider is IConversationRefreshSource source)
        {
            source.ContentRefreshed -= OnContentRefreshed;
        }

        _loadCancel?.Cancel();
        _loadCancel?.Dispose();
        _loadCancel = null;
    }

    public void SendReply()
    {
        if (_currentKey is not { } key || string.IsNullOrWhiteSpace(_replyText) || _progress == ReplyProgress.Sending)
        {
            return;
        }

        var from = _fromAccount ?? key.Account;

        _progress = ReplyProgress.Sending;
        RaiseAll();
        Perform(new ConversationIntent.SendReply(key, _replyText, from, _fromAddress));
    }

    /// <summary>The host reports how sending ended: success clears the box, failure keeps the text and shows the error.</summary>
    public void ReplyDidFinish(bool success)
    {
        if (success)
        {
            ReplyText = string.Empty;
            _progress = ReplyProgress.Editing;
            _isReplyFocused = false;
        }
        else
        {
            _progress = ReplyProgress.Failed;
        }

        RaiseAll();
    }

    public void PopOutReply()
    {
        if (_currentKey is { } key)
        {
            Perform(new ConversationIntent.PopOutReply(key, _replyText));
        }
    }

    // MARK: Zoom and find

    public void ZoomIn() => SetUserZoom(Math.Min(_userZoom + ZoomStep, 2));

    public void ZoomOut() => SetUserZoom(Math.Max(_userZoom - ZoomStep, 0.6));

    public void ResetZoom() => SetUserZoom(1);

    private void SetUserZoom(double value)
    {
        _userZoom = Math.Round(value, 2);
        RaiseAll();
    }

    /// <summary>The page shows the body of this message (it is open): find can look in it.</summary>
    public void RegisterBody(string id) => _bodies.Add(id);

    public void ReleaseBody(string id) => _bodies.Remove(id);

    public void ToggleFind()
    {
        _isFinding = !_isFinding;
        if (!_isFinding)
        {
            _findText = string.Empty;
            _findMiss = false;
        }

        RaiseAll();
    }

    /// <summary>Finds the next match in the open messages, in order, starting at the one that matched last.</summary>
    public async Task FindNextAsync(IBodyFinder finder, bool backwards = false)
    {
        ArgumentNullException.ThrowIfNull(finder);
        if (Content is not { } content || _findText.Length == 0)
        {
            return;
        }

        var ids = content.Messages.Select(message => message.Id).Where(_bodies.Contains).ToList();
        if (ids.Count == 0)
        {
            return;
        }

        var count = ids.Count;
        var start = Math.Min(_findCursor, count - 1);
        for (var step = 0; step < count; step++)
        {
            var offset = backwards ? count - step : step;
            var position = (start + offset) % count;
            if (await finder.FindAsync(ids[position], _findText, backwards, wraps: false))
            {
                _findCursor = position;
                _findMiss = false;
                RaiseAll();
                return;
            }
        }

        // Nothing after the cursor: start over from the first message.
        if (_findCursor != 0 && await finder.FindAsync(ids[0], _findText, backwards: false, wraps: true))
        {
            _findCursor = 0;
            _findMiss = false;
            RaiseAll();
            return;
        }

        _findMiss = true;
        RaiseAll();
    }

    private void RaiseAll() => Raise(string.Empty);
}
