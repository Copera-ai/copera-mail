using GNative.Core.Preferences;
using GNative.Desktop.Mail;
using GNative.Desktop.ViewModels;

namespace GNative.Desktop.Settings;

/// <summary>
/// The account's Gmail filters: the list on the left, the editor on the right. Filters live in Gmail and run on Google's side
/// (ported from FiltersPage.swift).
/// </summary>
public sealed class FiltersPageModel : ObservableObject
{
    private readonly SettingsModel _settings;
    private IReadOnlyList<FilterItem> _filters = [];
    private IReadOnlyList<LabelItem> _labels = [];
    private string? _selection;
    private FilterDraft? _draft;
    private bool _isNew;
    private string? _error;
    private bool _saving;
    private bool _loaded;

    public FiltersPageModel(SettingsModel settings, RailAccount account)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(account);
        _settings = settings;
        Account = account;
    }

    public RailAccount Account { get; }

    private IAccountAdmin Admin => _settings.Services.Accounts;

    public IReadOnlyList<FilterItem> Filters => _filters;

    public IReadOnlyList<LabelItem> Labels => _labels;

    public string? Selection => _selection;

    public FilterDraft? Draft => _draft;

    public bool IsNew => _isNew;

    public string? Error => _error;

    public bool Saving => _saving;

    public bool Loaded => _loaded;

    public string ListTitle => $"Filters in {Account.Name}";

    public static string ListFootnote => "Filters live in Gmail and run on Google’s side; gnative edits them for this account.";

    public string Count => $"{_filters.Count} filter{(_filters.Count == 1 ? string.Empty : "s")}";

    public string EditorTitle => _isNew ? "New Filter" : "Edit Filter";

    /// <summary>The line next to the buttons: the save error, else why the filter cannot be saved yet.</summary>
    public string? Message => _error ?? _draft?.Problem;

    public bool CanSave => _draft is { IsValid: true } && !_saving;

    public async Task LoadAsync()
    {
        try
        {
            _filters = await Admin.FiltersAsync(Account.Id);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            _filters = [];
        }

        try
        {
            _labels = await Admin.LabelsAsync(Account.Id);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            _labels = [];
        }

        _settings.SetFilterCount(Account.Id, _filters.Count);
        _loaded = true;
        if (FilterPrefill.Shared.Take(Account.Id) is { } prefilled)
        {
            StartNew();
            _draft = prefilled;
        }
        else if (_draft is null && _filters.Count > 0)
        {
            Select(_filters[0]);
        }

        RaiseAll();
    }

    public void Select(FilterItem filter)
    {
        ArgumentNullException.ThrowIfNull(filter);
        _selection = filter.Id;
        _draft = filter.Draft;
        _isNew = false;
        _error = null;
        RaiseAll();
    }

    public void StartNew()
    {
        _selection = null;
        _draft = new FilterDraft();
        _isNew = true;
        _error = null;
        RaiseAll();
    }

    public void Cancel()
    {
        _error = null;
        if (_filters.FirstOrDefault(item => item.Id == _selection) is { } selected)
        {
            Select(selected);
            return;
        }

        _draft = null;
        _isNew = false;
        RaiseAll();
    }

    public void Edit(Func<FilterDraft, FilterDraft> edit)
    {
        ArgumentNullException.ThrowIfNull(edit);
        if (_draft is { } draft)
        {
            _draft = edit(draft);
            Raise(nameof(Draft));
            Raise(nameof(Message));
            Raise(nameof(CanSave));
        }
    }

    /// <summary>Picks the label to apply; picking one switches "Apply label" on.</summary>
    public void SetLabel(string? id) => Edit(draft => draft with
    {
        LabelId = id,
        LabelName = _labels.FirstOrDefault(label => label.Id == id)?.Name,
        ApplyLabel = id is not null || draft.ApplyLabel,
    });

    public async Task SaveAsync()
    {
        if (_draft is not { IsValid: true } current)
        {
            return;
        }

        _saving = true;
        Raise(nameof(CanSave));
        try
        {
            var saved = await Admin.SaveFilterAsync(current, _isNew ? null : _selection, Account.Id);
            await LoadAsync();
            if (_filters.FirstOrDefault(item => item.Id == saved.Id) is { } item)
            {
                Select(item);
            }
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            _error = "Gmail could not save the filter. Try again.";
            RaiseAll();
        }
        finally
        {
            _saving = false;
            Raise(nameof(CanSave));
        }
    }

    public async Task DeleteSelectedAsync()
    {
        if (_selection is not { } id)
        {
            return;
        }

        try
        {
            await Admin.DeleteFilterAsync(id, Account.Id);
            _selection = null;
            _draft = null;
            await LoadAsync();
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            _error = "Gmail could not delete the filter.";
            RaiseAll();
        }
    }

    private void RaiseAll() => Raise(string.Empty);
}
