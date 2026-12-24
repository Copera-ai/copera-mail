using GNative.App.Theming;
using GNative.Desktop.Design;
using Microsoft.UI.Xaml.Media;

namespace GNative.App.Settings;

/// <summary>
/// Settings is built in code, so its colours cannot be <c>{ThemeResource}</c>. Every colour is a "live" brush: one
/// <see cref="SolidColorBrush"/> per token whose colour is changed in place when the window's theme changes. Controls that hold the
/// brush (and templates that look it up as a resource) repaint by themselves, so nothing is rebuilt and no focus or typed text is lost.
/// A pane gets a child binder that it detaches when it is replaced.
/// </summary>
internal sealed class ThemeBinder
{
    private readonly Dictionary<GnToken, SolidColorBrush> _tokens = [];
    private readonly List<Action<GnTheme>> _actions = [];
    private readonly List<ThemeBinder> _children = [];
    private readonly ThemeBinder? _parent;
    private GnTheme _theme;

    public ThemeBinder(GnTheme theme)
    {
        _theme = theme;
    }

    private ThemeBinder(ThemeBinder parent)
    {
        _parent = parent;
        _theme = parent._theme;
    }

    public GnTheme Theme => _theme;

    private ThemeBinder Root => _parent?.Root ?? this;

    public ThemeBinder Child()
    {
        var child = new ThemeBinder(this);
        _children.Add(child);
        return child;
    }

    public void Detach()
    {
        _parent?._children.Remove(this);
        _actions.Clear();
        _children.Clear();
    }

    /// <summary>Runs <paramref name="apply"/> now and again whenever the theme changes.</summary>
    public void Bind(Action<GnTheme> apply)
    {
        ArgumentNullException.ThrowIfNull(apply);
        _actions.Add(apply);
        apply(_theme);
    }

    public void Refresh(GnTheme theme)
    {
        _theme = theme;
        foreach (var (token, brush) in _tokens)
        {
            brush.Color = ThemeResources.ToColor(token.Rgb(theme));
        }

        foreach (var action in _actions.ToArray())
        {
            action(theme);
        }

        foreach (var child in _children.ToArray())
        {
            child.Refresh(theme);
        }
    }

    /// <summary>The live brush of a token.</summary>
    public SolidColorBrush Brush(GnToken token)
    {
        var root = Root;
        if (!root._tokens.TryGetValue(token, out var brush))
        {
            brush = new SolidColorBrush(ThemeResources.ToColor(token.Rgb(root._theme)));
            root._tokens[token] = brush;
        }

        return brush;
    }

    /// <summary>A live brush of an account colour (it follows the theme and, when <paramref name="tint"/> changes, the next refresh).</summary>
    public SolidColorBrush Tint(Func<AccountTint> tint)
    {
        ArgumentNullException.ThrowIfNull(tint);
        var brush = new SolidColorBrush(ThemeResources.ToColor(tint().Rgb(_theme)));
        _actions.Add(theme => brush.Color = ThemeResources.ToColor(tint().Rgb(theme)));
        return brush;
    }

    public SolidColorBrush Tint(AccountTint tint) => Tint(() => tint);

    /// <summary>A fixed brush of a colour in one specific theme (the "where it shows" panels draw both themes at once).</summary>
    public static SolidColorBrush Fixed(GnToken token, GnTheme theme) => new(ThemeResources.ToColor(token.Rgb(theme)));

    public static SolidColorBrush Fixed(AccountTint tint, GnTheme theme)
    {
        ArgumentNullException.ThrowIfNull(tint);
        return new SolidColorBrush(ThemeResources.ToColor(tint.Rgb(theme)));
    }
}
