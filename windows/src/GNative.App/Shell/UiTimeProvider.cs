using Microsoft.UI.Dispatching;

namespace GNative.App.Shell;

/// <summary>
/// The system clock, with timers whose callbacks run on the UI thread: the shell's logic (HUD, clipboard) is single-threaded and its
/// presenters are windows.
/// </summary>
internal sealed class UiTimeProvider(DispatcherQueue dispatcher) : TimeProvider
{
    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period) =>
        System.CreateTimer(_ => dispatcher.TryEnqueue(() => callback(state)), null, dueTime, period);
}
