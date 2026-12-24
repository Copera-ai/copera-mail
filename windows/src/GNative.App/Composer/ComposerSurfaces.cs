using GNative.App.Settings;
using GNative.App.Theming;
using GNative.Desktop.Composer;
using GNative.Desktop.Design;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using WinRT.Interop;

namespace GNative.App.Composer;

/// <summary>
/// Creates the pieces of a composer. The hub asks for a session; the session needs an editor, which is a web view, so the surfaces keep
/// the editor views by message id and hand them to the view that shows the same message.
/// </summary>
internal sealed class ComposerSurfaces
{
    private readonly Dictionary<Guid, ComposerEditorView> _editors = [];
    private readonly IAiComposeService _ai;
    private readonly Func<nint> _window;

    public ComposerSurfaces(IAiComposeService ai, Func<nint> window)
    {
        _ai = ai;
        _window = window;
    }

    /// <summary>The factory for <see cref="ComposerHub"/>.</summary>
    public ComposerSession CreateSession(ComposerModel model)
    {
        ArgumentNullException.ThrowIfNull(model);
        var editor = new ComposerEditorView(model.Mode == ComposerMode.New ? string.Empty : "Write your reply…");
        _editors[model.Id] = editor;
        return new ComposerSession(model, editor.Controller, _ai, TimeProvider.System, new WinFilePicker(_window));
    }

    /// <summary>The view of a message the hub holds (panel or window). The binder is the one of the window it lives in.</summary>
    public ComposerView CreateView(ComposerHub hub, ComposerModel model, ComposerHostActions actions, ThemeBinder theme)
    {
        ArgumentNullException.ThrowIfNull(hub);
        ArgumentNullException.ThrowIfNull(model);
        var session = hub.SessionFor(model);
        return new ComposerView(hub, model, session, _editors[model.Id], actions, theme);
    }

    public void Forget(Guid id) => _editors.Remove(id);

    /// <summary>Opens a message in its own window (Ctrl+Shift+N, or a pop-out). The window closes itself when the message is sent or discarded.</summary>
    public ComposerWindow OpenWindow(ComposerHub hub, ComposerModel model, ComposerHostActions actions)
    {
        var window = new ComposerWindow(this, hub, model, actions);
        window.Activate();
        return window;
    }
}

/// <summary>A composer in its own window.</summary>
internal sealed class ComposerWindow : Window
{
    private readonly ThemeBinder _theme;

    public ComposerWindow(ComposerSurfaces surfaces, ComposerHub hub, ComposerModel model, ComposerHostActions actions)
    {
        ArgumentNullException.ThrowIfNull(surfaces);
        var root = new Grid();
        Content = root;
        _theme = new ThemeBinder(ThemeResources.ThemeOf(root.ActualTheme));
        var hosted = new ComposerHostActions
        {
            OpenAiSettings = actions.OpenAiSettings,
            TintOf = actions.TintOf,
            Contacts = actions.Contacts,
            CloseWindow = Close,
        };
        var view = surfaces.CreateView(hub, model, hosted, _theme);
        root.Background = _theme.Brush(GnToken.BgSurface);
        root.Children.Add(view);
        root.ActualThemeChanged += (_, _) => _theme.Refresh(ThemeResources.ThemeOf(root.ActualTheme));
        Title = model.Subject.Length == 0 ? "New message" : model.Subject;
        AppWindow.Resize(new Windows.Graphics.SizeInt32(760, 700));
        Closed += (_, _) =>
        {
            hub.CloseWindow(model.Id);
            surfaces.Forget(model.Id);
        };
    }
}
