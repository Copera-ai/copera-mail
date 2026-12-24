using GNative.Core.Mail;
using GNative.Core.Model;
using GNative.Core.Preferences;
using GNative.Desktop.ViewModels;

namespace GNative.Desktop.Settings;

/// <summary>What a template or signature editor holds: a name, a subject (templates only) and the text.</summary>
public sealed record LibraryEdit(string Kind, string Name, string Subject, string Body, bool ShowsSubject)
{
    public string Title => Name.Length == 0 ? $"New {Kind}" : $"Edit {Kind}";

    public static bool CanSave(string name) => name.Trim().Length > 0;
}

/// <summary>The Writing panel's lists: templates, signatures and the address-suggestion blocklist.</summary>
public sealed class WritingPaneModel : ObservableObject
{
    private readonly SettingsModel _settings;
    private IReadOnlyList<Signature> _signatures = [];
    private IReadOnlyList<Template> _templates = [];
    private string? _selectedSignature;
    private string? _selectedTemplate;

    public WritingPaneModel(SettingsModel settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        _settings = settings;
    }

    private ISettingsLibrary Library => _settings.Services.Library;

    public IReadOnlyList<Signature> Signatures => _signatures;

    public IReadOnlyList<Template> Templates => _templates;

    public string? SelectedSignature
    {
        get => _selectedSignature;
        set => Set(ref _selectedSignature, value);
    }

    public string? SelectedTemplate
    {
        get => _selectedTemplate;
        set => Set(ref _selectedTemplate, value);
    }

    public string TemplateCount => Count(_templates.Count, "template");

    public string SignatureCount => Count(_signatures.Count, "signature");

    public IReadOnlyList<string> Blocklist => _settings.Preferences.App.Writing.AddressSuggestionBlocklist;

    public async Task ReloadAsync()
    {
        _signatures = await Library.SignaturesAsync();
        _templates = await Library.TemplatesAsync();
        Raise(string.Empty);
    }

    /// <summary>The account colour dot of a signature that an account uses for new messages.</summary>
    public AccountId? DotAccount(Signature signature)
    {
        ArgumentNullException.ThrowIfNull(signature);
        foreach (var account in _settings.Accounts)
        {
            if (_settings.Preferences.Account(account.Id).NewMessageSignatureId == signature.Id)
            {
                return account.Id;
            }
        }

        return null;
    }

    public Signature NewSignature() => new(string.Empty, position: _signatures.Count);

    public Template NewTemplate() => new(string.Empty, position: _templates.Count);

    public static LibraryEdit EditOf(Signature signature)
    {
        ArgumentNullException.ThrowIfNull(signature);
        return new LibraryEdit("Signature", signature.Name, string.Empty, RichTextLite.Plain(signature.BodyHtml), ShowsSubject: false);
    }

    public static LibraryEdit EditOf(Template template)
    {
        ArgumentNullException.ThrowIfNull(template);
        return new LibraryEdit("Template", template.Name, template.Subject ?? string.Empty, RichTextLite.Plain(template.BodyHtml), ShowsSubject: true);
    }

    public async Task SaveAsync(Signature original, string name, string body)
    {
        ArgumentNullException.ThrowIfNull(original);
        await Library.SaveAsync(original with { Name = name.Trim(), BodyHtml = RichTextLite.Html(body) });
        await ReloadAsync();
    }

    public async Task SaveAsync(Template original, string name, string subject, string body)
    {
        ArgumentNullException.ThrowIfNull(original);
        await Library.SaveAsync(original with
        {
            Name = name.Trim(),
            Subject = subject.Length > 0 ? subject : null,
            BodyHtml = RichTextLite.Html(body),
        });
        await ReloadAsync();
    }

    public async Task DeleteSelectedSignatureAsync()
    {
        if (_selectedSignature is not { } id)
        {
            return;
        }

        await Library.DeleteSignatureAsync(id);
        SelectedSignature = null;
        await ReloadAsync();
    }

    public async Task DeleteSelectedTemplateAsync()
    {
        if (_selectedTemplate is not { } id)
        {
            return;
        }

        await Library.DeleteTemplateAsync(id);
        SelectedTemplate = null;
        await ReloadAsync();
    }

    /// <summary>Adds an address to the blocklist; false when it is not an address or is there already.</summary>
    public bool AddToBlocklist(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var address = text.Trim().ToLowerInvariant();
        if (!address.Contains('@', StringComparison.Ordinal) || Blocklist.Contains(address))
        {
            return false;
        }

        _settings.Edit(app => app with { Writing = app.Writing with { AddressSuggestionBlocklist = [.. app.Writing.AddressSuggestionBlocklist, address] } });
        Raise(nameof(Blocklist));
        return true;
    }

    public void RemoveFromBlocklist(string address)
    {
        _settings.Edit(app => app with
        {
            Writing = app.Writing with { AddressSuggestionBlocklist = [.. app.Writing.AddressSuggestionBlocklist.Where(entry => entry != address)] },
        });
        Raise(nameof(Blocklist));
    }

    private static string Count(int count, string noun) => $"{count} {noun}{(count == 1 ? string.Empty : "s")}";
}
