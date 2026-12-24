using GNative.Core.Model;
using GNative.Core.Preferences;
using GNative.Desktop.Design;
using GNative.Desktop.Settings;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace GNative.App.Settings;

/// <summary>Writing: sending, format, quoting, signatures, templates and the address blocklist.</summary>
internal sealed class WritingPane : PaneBase
{
    private readonly WritingPaneModel _writing;

    public WritingPane(PaneContext context)
        : base(context)
    {
        _writing = new WritingPaneModel(context.Model);
    }

    private WritingPreferences Writing => Model.Preferences.App.Writing;

    public override UIElement Build()
    {
        var sending = Card(
            PopupRow("Undo send", Writing.UndoSend, value => Model.Edit(app => app with { Writing = app.Writing with { UndoSend = value } }), SettingsTitles.Title, "How long a sent message can still be taken back."),
            PopupRow("Default format", Writing.Format, value => Model.Edit(app => app with { Writing = app.Writing with { Format = value } }), SettingsTitles.Title),
            PopupRow("Default font", Writing.DefaultFont, value => Model.Edit(app => app with { Writing = app.Writing with { DefaultFont = value } }), SettingsTitles.Title),
            PopupRow("When replying with text selected", Writing.SelectionQuoting, value => Model.Edit(app => app with { Writing = app.Writing with { SelectionQuoting = value } }), SettingsTitles.Title),
            SwitchRow("Show the entire address", Writing.ShowEntireAddress, on => Model.Edit(app => app with { Writing = app.Writing with { ShowEntireAddress = on } }), "Show name@example.com instead of just the name."),
            SwitchRow("Insert the signature before the quoted text", Writing.InsertSignatureBeforeQuotedText, on => Model.Edit(app => app with { Writing = app.Writing with { InsertSignatureBeforeQuotedText = on } })));

        var lists = Region(() => Column(GnSpacing.Xl, Group("Signatures", SignatureCard(), "Each account picks its own in its Account page."), Group("Templates", TemplateCard()), Group("Address suggestions", BlocklistCard(), "Addresses here are never suggested while you type.")));
        _regionRoot = lists;
        _ = LoadAsync();
        return Stack(Group("Sending", sending), lists.Root);
    }

    private RebuildHost? _regionRoot;

    private async Task LoadAsync()
    {
        await _writing.ReloadAsync();
        _regionRoot?.Rebuild();
    }

    private Border SignatureCard()
    {
        var list = new StackPanel();
        foreach (var signature in _writing.Signatures)
        {
            var captured = signature;
            var selected = _writing.SelectedSignature == signature.Id;
            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = GnSpacing.S, Padding = new Thickness(GnSpacing.L, 0, GnSpacing.L, 0) };
            row.Children.Add(Text(signature.Name, GnToken.Text, GnFont.Control, FontWeights.Medium));
            if (_writing.DotAccount(signature) is { } owner)
            {
                row.Children.Add(Dot(() => Model.Tint(owner)));
            }

            row.Children.Add(Text(RichTextLite.FirstLine(signature.BodyHtml), GnToken.Text3, GnFont.Hint));
            list.Children.Add(Selectable(row, selected, () =>
            {
                _writing.SelectedSignature = captured.Id;
                _regionRoot?.Rebuild();
            }, () => EditSignature(captured)));
        }

        return Card(
            list,
            ListFooter(_writing.SignatureCount, _writing.SelectedSignature is not null, () => EditSignature(_writing.NewSignature()), () => _ = DeleteAsync(_writing.DeleteSelectedSignatureAsync)));
    }

    private Border TemplateCard()
    {
        var list = new StackPanel();
        foreach (var template in _writing.Templates)
        {
            var captured = template;
            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = GnSpacing.S, Padding = new Thickness(GnSpacing.L, 0, GnSpacing.L, 0) };
            row.Children.Add(Text(template.Name, GnToken.Text, GnFont.Control, FontWeights.Medium));
            row.Children.Add(Text(template.Subject ?? RichTextLite.FirstLine(template.BodyHtml), GnToken.Text3, GnFont.Hint));
            list.Children.Add(Selectable(row, _writing.SelectedTemplate == template.Id, () =>
            {
                _writing.SelectedTemplate = captured.Id;
                _regionRoot?.Rebuild();
            }, () => EditTemplate(captured)));
        }

        return Card(
            list,
            ListFooter(_writing.TemplateCount, _writing.SelectedTemplate is not null, () => EditTemplate(_writing.NewTemplate()), () => _ = DeleteAsync(_writing.DeleteSelectedTemplateAsync)));
    }

    private Border BlocklistCard()
    {
        var list = new StackPanel();
        foreach (var address in _writing.Blocklist)
        {
            var captured = address;
            list.Children.Add(Row(address, IconButton("\uE711", "Remove " + address, () =>
            {
                _writing.RemoveFromBlocklist(captured);
                _regionRoot?.Rebuild();
            })));
        }

        var entry = string.Empty;
        var field = Field("Add an address to ignore", string.Empty, text => entry = text, width: 260);
        var add = SecondaryButton("Add", () =>
        {
            if (_writing.AddToBlocklist(entry))
            {
                _regionRoot?.Rebuild();
            }
        });
        return Card(list, Row("Never suggest", RowOf(GnSpacing.S, field, add)));
    }

    private Button Selectable(UIElement content, bool selected, Action select, Action open)
    {
        var button = RowButton(content, selected, select, 40);
        button.DoubleTapped += (_, _) => open();
        return button;
    }

    private async Task DeleteAsync(Func<Task> delete)
    {
        await delete();
        _regionRoot?.Rebuild();
    }

    private void EditSignature(Signature signature) => _ = OpenEditorAsync(WritingPaneModel.EditOf(signature), async (name, _, body) => await _writing.SaveAsync(signature, name, body));

    private void EditTemplate(Template template) => _ = OpenEditorAsync(WritingPaneModel.EditOf(template), async (name, subject, body) => await _writing.SaveAsync(template, name, subject, body));

    private async Task OpenEditorAsync(LibraryEdit edit, Func<string, string, string, Task> save)
    {
        var name = Field("Name", edit.Name, _ => { }, width: 420);
        var subject = Field("Subject", edit.Subject, _ => { }, width: 420);
        var body = Field("Body", edit.Body, _ => { }, width: 420, multiline: true);
        body.MinHeight = 160;
        var content = new StackPanel { Spacing = GnSpacing.S };
        content.Children.Add(name);
        if (edit.ShowsSubject)
        {
            content.Children.Add(subject);
        }

        content.Children.Add(body);
        var dialog = Dialog(edit.Title, content, "Save");
        dialog.IsPrimaryButtonEnabled = LibraryEdit.CanSave(name.Text);
        name.TextChanged += (_, _) => dialog.IsPrimaryButtonEnabled = LibraryEdit.CanSave(name.Text);
        if (await dialog.ShowAsync() == ContentDialogResult.Primary)
        {
            await save(name.Text, subject.Text, body.Text);
            _regionRoot?.Rebuild();
        }
    }
}
