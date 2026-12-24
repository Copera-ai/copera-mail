using GNative.Core.Mail;
using GNative.Core.Preferences;
using GNative.Desktop.Mail;
using GNative.Desktop.Shell;

namespace GNative.Desktop.Tests.Shell;

/// <summary>A clock that moves only when the test says so; timers fire synchronously inside <see cref="Advance"/>.</summary>
internal sealed class ManualClock : TimeProvider
{
    private readonly List<ManualTimer> _timers = [];
    private DateTimeOffset _now = new(2026, 12, 20, 9, 41, 0, TimeSpan.Zero);

    public override DateTimeOffset GetUtcNow() => _now;

    public int PendingTimers => _timers.Count;

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        var timer = new ManualTimer(this, () => callback(state), _now + dueTime);
        _timers.Add(timer);
        return timer;
    }

    public void Advance(TimeSpan by)
    {
        _now += by;
        var due = _timers.Where(timer => timer.Due <= _now).ToList();
        _ = _timers.RemoveAll(due.Contains);
        due.ForEach(timer => timer.Fire());
    }

    private sealed class ManualTimer(ManualClock owner, Action fire, DateTimeOffset due) : ITimer
    {
        public DateTimeOffset Due => due;

        public void Fire() => fire();

        public bool Change(TimeSpan dueTime, TimeSpan period) => throw new NotSupportedException();

        public void Dispose() => owner._timers.Remove(this);

        public ValueTask DisposeAsync()
        {
            Dispose();
            return ValueTask.CompletedTask;
        }
    }
}

internal sealed class FakeHud : IHudPresenter
{
    public List<(HudContent Content, CodeHUDPosition Position, double Offset)> Shown { get; } = [];

    public List<(CodeHUDPosition Position, double Offset)> Moves { get; } = [];

    public int Hidden { get; private set; }

    public Action? LastAction { get; private set; }

    public void Show(HudContent content, CodeHUDPosition position, double offset, Action? onAction)
    {
        Shown.Add((content, position, offset));
        LastAction = onAction;
    }

    public void Move(CodeHUDPosition position, double offset) => Moves.Add((position, offset));

    public void Hide() => Hidden++;
}

internal sealed class FakeClipboard : IClipboardPort
{
    public long ChangeCount { get; private set; }

    public string? Text { get; private set; }

    public int Cleared { get; private set; }

    public void SetSensitiveText(string text)
    {
        Text = text;
        ChangeCount++;
    }

    public void Clear()
    {
        Text = null;
        Cleared++;
        ChangeCount++;
    }

    /// <summary>Something else copies (the user, another app).</summary>
    public void CopyElsewhere(string text) => SetSensitiveText(text);
}

internal sealed class FakeHost : IShellHost
{
    public static readonly AccountId Personal = new("acct-personal");
    public static readonly AccountId Nodo = new("acct-nodo");

    public bool IsAppActive { get; set; }

    public IReadOnlyList<RailAccount> Accounts { get; set; } =
    [
        new(Personal, "Personal", "lia@personal.example", 2),
        new(Nodo, "Nodo", "lia@nodo.example", 4),
    ];

    public List<string> Calls { get; } = [];

    public List<MailtoDraft> Composed { get; } = [];

    public string TintKeyOf(AccountId account) => account == Personal ? "GN.Tint.Tomato" : "GN.Tint.Blue";

    public void ShowMainWindow() => Calls.Add("show");

    public void OpenUrl(Uri address) => Calls.Add("open " + address.Host);

    public void MarkThreadRead(ThreadKey key) => Calls.Add("read " + key.Account.Value + "/" + key.ThreadId);

    public void Compose(MailtoDraft draft) => Composed.Add(draft);

    public void CheckMail() => Calls.Add("check");

    public void OpenSettings() => Calls.Add("settings");

    public void SelectAccount(AccountId account) => Calls.Add("select " + account.Value);

    public void Quit() => Calls.Add("quit");
}
