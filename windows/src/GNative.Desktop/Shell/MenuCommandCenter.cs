namespace GNative.Desktop.Shell;

/// <summary>
/// The one place where a menu item, a single key, a context-menu entry or a button finds what to run. A command is enabled only while a
/// handler is registered for it: the owner of the screen that can do it (the reader, the composer, the list) registers it on appearing
/// and removes it on leaving. Menus read <see cref="IsEnabled"/> and rebuild on <see cref="Changed"/>. UI thread only.
/// </summary>
public sealed class MenuCommandCenter
{
    private readonly Dictionary<AppCommand, Action> _handlers = [];
    private readonly Dictionary<AppCommand, Func<bool>> _conditions = [];

    /// <summary>Raised after a handler was added or removed (the menus rebuild; a condition changing is read on demand).</summary>
    public event EventHandler? Changed;

    public int Count => _handlers.Count;

    public void Register(AppCommand command, Action handler, Func<bool>? enabled = null)
    {
        ArgumentNullException.ThrowIfNull(handler);
        _handlers[command] = handler;
        if (enabled is null)
        {
            _ = _conditions.Remove(command);
        }
        else
        {
            _conditions[command] = enabled;
        }

        Changed?.Invoke(this, EventArgs.Empty);
    }

    public void Unregister(AppCommand command)
    {
        var removed = _handlers.Remove(command);
        _ = _conditions.Remove(command);
        if (removed)
        {
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }

    public bool IsRegistered(AppCommand command) => _handlers.ContainsKey(command);

    public bool IsEnabled(AppCommand command) =>
        _handlers.ContainsKey(command) && (!_conditions.TryGetValue(command, out var condition) || condition());

    /// <summary>Runs the command when it is on. False (and nothing runs) when no handler is registered or its condition is off.</summary>
    public bool Perform(AppCommand command)
    {
        if (!IsEnabled(command))
        {
            return false;
        }

        _handlers[command]();
        return true;
    }
}
