using GNative.Core.Preferences;
using GNative.Desktop.ViewModels;

namespace GNative.Desktop.Settings;

/// <summary>What the provider popup offers: "Off" is <c>Ai.Enabled == false</c>.</summary>
public enum AiChoice
{
    Off,
    Anthropic,
    OpenAI,
    Compatible,
    ClaudeCode,
    Codex,
}

public static class AiChoices
{
    public static string Title(this AiChoice choice) => choice switch
    {
        AiChoice.Off => "Off",
        AiChoice.Anthropic => "Anthropic (API key)",
        AiChoice.OpenAI => "OpenAI (API key)",
        AiChoice.Compatible => "OpenAI-compatible server",
        AiChoice.ClaudeCode => "Claude Code",
        _ => "Codex",
    };

    public static AIProvider? Provider(this AiChoice choice) => choice switch
    {
        AiChoice.Off => null,
        AiChoice.Anthropic => AIProvider.Anthropic,
        AiChoice.OpenAI => AIProvider.Openai,
        AiChoice.Compatible => AIProvider.OpenAICompatible,
        AiChoice.ClaudeCode => AIProvider.ClaudeCode,
        _ => AIProvider.Codex,
    };

    /// <summary>The name in the "What leaves your PC" diagram.</summary>
    public static string Destination(this AiChoice choice) => choice switch
    {
        AiChoice.Off => "No provider",
        AiChoice.Anthropic => "Anthropic",
        AiChoice.OpenAI => "OpenAI",
        AiChoice.Compatible => "Your server",
        AiChoice.ClaudeCode => "Claude Code",
        _ => "Codex",
    };

    public static bool UsesKey(this AiChoice choice) => choice is AiChoice.Anthropic or AiChoice.OpenAI or AiChoice.Compatible;

    public static bool IsCli(this AiChoice choice) => choice is AiChoice.ClaudeCode or AiChoice.Codex;

    public static AiChoice From(AIPreferences preferences)
    {
        ArgumentNullException.ThrowIfNull(preferences);
        if (!preferences.Enabled)
        {
            return AiChoice.Off;
        }

        return preferences.Provider switch
        {
            AIProvider.Anthropic => AiChoice.Anthropic,
            AIProvider.Openai => AiChoice.OpenAI,
            AIProvider.OpenAICompatible => AiChoice.Compatible,
            AIProvider.ClaudeCode or AIProvider.LocalAgent => AiChoice.ClaudeCode,
            AIProvider.Codex => AiChoice.Codex,
            _ => AiChoice.Off,
        };
    }

    public static string Title(this CliTool tool) => tool == CliTool.Claude ? "Claude" : "Codex";
}

/// <summary>The AI panel: provider, key, model, speed, effort, command-line tools and the connection test.</summary>
public sealed class AiPaneModel : ObservableObject
{
    private readonly SettingsModel _settings;
    private IReadOnlyList<CliInfo> _tools = [];
    private IReadOnlyList<ModelOption> _models = [ModelOption.Default];
    private ConnectionResult _connection = ConnectionResult.Idle;
    private string _keyDraft = string.Empty;
    private string? _keyError;
    private bool _keySaved;
    private bool _toolsChecked;

    public AiPaneModel(SettingsModel settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        _settings = settings;
    }

    private IAiSettings Ai => _settings.Services.Ai;

    public AIPreferences Preferences => _settings.Preferences.App.Ai;

    public AiChoice Choice => AiChoices.From(Preferences);

    public IReadOnlyList<CliInfo> Tools => _tools;

    public IReadOnlyList<ModelOption> Models => _models;

    public ConnectionResult Connection => _connection;

    public string? KeyError => _keyError;

    public bool KeySaved => _keySaved;

    public bool ToolsChecked => _toolsChecked;

    public string KeyDraft
    {
        get => _keyDraft;
        set
        {
            if (Set(ref _keyDraft, value))
            {
                Raise(nameof(CanSaveKey));
            }
        }
    }

    public bool CanSaveKey => _keyDraft.Trim().Length > 0;

    public string KeyHint => _keyError ?? "Encrypted for your Windows account, never kept in plain text.";

    public string KeyTitle => Choice == AiChoice.Compatible ? "API key (optional)" : "API key";

    /// <summary>The effort levels the CLI takes: Codex has no "Max".</summary>
    public IReadOnlyList<AIEffortChoice> EffortLevels => Choice == AiChoice.Codex
        ? [AIEffortChoice.Default, AIEffortChoice.Low, AIEffortChoice.Medium, AIEffortChoice.High, AIEffortChoice.Xhigh]
        : [AIEffortChoice.Default, AIEffortChoice.Low, AIEffortChoice.Medium, AIEffortChoice.High, AIEffortChoice.Xhigh, AIEffortChoice.Max];

    public bool ShowsModel => Choice.IsCli() || Choice.UsesKey();

    public void SetChoice(AiChoice choice)
    {
        _settings.Edit(app =>
        {
            var next = app.Ai with { Enabled = choice != AiChoice.Off };
            if (choice.Provider() is { } provider && provider != next.Provider)
            {
                next = next with { Provider = provider, Model = string.Empty };
            }

            return app with { Ai = next };
        });
        _connection = ConnectionResult.Idle;
        RaiseAll();
    }

    public static string StatusText(CliInfo? info)
    {
        if (info is null)
        {
            return "checking…";
        }

        return info.State switch
        {
            CliState.Ready => info.Path ?? "ready",
            CliState.NotSignedIn => "not signed in",
            CliState.NotFound => "not found",
            _ => "can’t run",
        };
    }

    public CliInfo? Info(CliTool tool) => _tools.FirstOrDefault(info => info.Tool == tool);

    public async Task RefreshAsync()
    {
        if (Choice.Provider() is { } provider)
        {
            _keySaved = Ai.HasKey(provider);
        }

        if (Choice.IsCli())
        {
            _tools = await Ai.CliInfoAsync();
            _toolsChecked = true;
        }

        if (Choice != AiChoice.Off)
        {
            _models = await Ai.ModelsAsync(Preferences);
        }

        RaiseAll();
    }

    public async Task SaveKeyAsync()
    {
        if (Choice.Provider() is not { } provider)
        {
            return;
        }

        try
        {
            Ai.SaveKey(_keyDraft, provider);
            _keyDraft = string.Empty;
            _keyError = null;
            _keySaved = true;
        }
        catch (Exception exception) when (exception is IOException or InvalidOperationException or UnauthorizedAccessException or System.Security.Cryptography.CryptographicException)
        {
            _keyError = "The key could not be saved.";
        }

        RaiseAll();
        _models = await Ai.ModelsAsync(Preferences);
        Raise(nameof(Models));
    }

    public void RemoveKey()
    {
        if (Choice.Provider() is not { } provider)
        {
            return;
        }

        try
        {
            Ai.RemoveKey(provider);
            _keySaved = false;
            _keyError = null;
            _connection = ConnectionResult.Idle;
        }
        catch (Exception exception) when (exception is IOException or InvalidOperationException or UnauthorizedAccessException)
        {
            _keyError = "The key could not be removed.";
        }

        RaiseAll();
    }

    public async Task LocateAsync(CliTool tool, string path)
    {
        await Ai.LocateAsync(tool, path);
        _tools = await Ai.CliInfoAsync();
        Raise(nameof(Tools));
    }

    public async Task TestAsync()
    {
        _connection = ConnectionResult.Testing;
        Raise(nameof(Connection));
        _connection = await Ai.TestConnectionAsync(Preferences);
        Raise(nameof(Connection));
    }

    private void RaiseAll() => Raise(string.Empty);
}
