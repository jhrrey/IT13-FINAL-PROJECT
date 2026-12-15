using Microsoft.Maui.Controls.Shapes;
using VetCare.Models;
using VetCare.Models.Entities;
using VetCare.Models.Repositories;
using VetCare.Views.Controls;

namespace VetCare.Views.Shared;

/// <summary>
/// "Mark as not dispensed" (centered, 460px): the pet, owner and medicine(s) in a gray info block, a required
/// Reason dropdown (Owner declined, Bought elsewhere, Out of stock, Vet cancelled, Other) with a 100-character
/// "Short note" for Other, the note "This medicine won't be billed and the stock won't change.", and
/// Cancel / the orange "Mark as not dispensed". The controller checks the rules and saves.
/// </summary>
public sealed class MarkNotDispensedDialog : ContentView
{
    public const string ReasonField = "reason";
    public const string NoteField = "note";

    private readonly Border _card;
    private readonly VerticalStackLayout _info;
    private readonly PickerField _reason;
    private readonly InputField _note;
    private readonly Label _footnote;
    private readonly Label _error;
    private readonly HoverButton _action;
    private string _actionText = "Mark as not dispensed";

    public MarkNotDispensedDialog()
    {
        IsVisible = false;
        var dim = new BoxView { Color = ThemeResources.Color("Dim") };
        var dimTap = new TapGestureRecognizer();
        dimTap.Tapped += (s, e) => CancelRequested?.Invoke(this, EventArgs.Empty);
        dim.GestureRecognizers.Add(dimTap);

        _info = new VerticalStackLayout { Spacing = 6 };
        var infoBox = new Border
        {
            BackgroundColor = ThemeResources.Color("LightGray"),
            StrokeThickness = 0,
            StrokeShape = new RoundRectangle { CornerRadius = 10 },
            Padding = new Thickness(16, 12),
            Content = _info
        };

        _reason = new PickerField(ReasonField, "Reason*");
        _reason.SetItems(DispenseStatuses.Reasons.Select(r => (r, (object)r)));
        _reason.SelectionChanged += (s, e) =>
        {
            _note.IsVisible = (string)_reason.SelectedValue == DispenseStatuses.Other;
            ShowError(null);
        };
        _note = new InputField(new AuthField(NoteField, "Short note", "e.g. Owner will come back tomorrow", AuthFieldKind.Text, maxLength: 100)) { IsVisible = false };
        _note.ValueChanged += (s, e) => ShowError(null);

        _footnote = new Label { FontSize = 14, TextColor = ThemeResources.Color("BodyText") };
        _error = new Label { IsVisible = false, FontFamily = "DMSansMedium", FontSize = 14, TextColor = ThemeResources.Color("Danger") };

        var cancel = new HoverButton { Text = "Cancel", Style = ThemeResources.Get<Style>("OutlineButton"), Padding = new Thickness(22, 0) };
        cancel.Clicked += (s, e) => CancelRequested?.Invoke(this, EventArgs.Empty);
        _action = new HoverButton { Text = _actionText, Style = ThemeResources.Get<Style>("WorkspaceButton") };
        _action.Clicked += (s, e) => { if (_action.IsEnabled) Confirmed?.Invoke(this, EventArgs.Empty); };
        var buttons = new Grid { ColumnSpacing = 12, Margin = new Thickness(0, 4, 0, 0), ColumnDefinitions = { new ColumnDefinition(GridLength.Auto), new ColumnDefinition(GridLength.Star) } };
        buttons.Add(cancel, 0, 0);
        buttons.Add(_action, 1, 0);

        _card = new Border
        {
            Style = ThemeResources.Get<Style>("WorkspaceCard"),
            WidthRequest = 460,
            Padding = new Thickness(28, 24),
            HorizontalOptions = LayoutOptions.Center,
            VerticalOptions = LayoutOptions.Center,
            Content = new VerticalStackLayout
            {
                Spacing = 14,
                Children =
                {
                    new IconBadge { Icon = "circle-minus", Size = 44, IconSize = 22, CircleColor = ThemeResources.Color("OrangeSoft"), IconColor = ThemeResources.Color("Orange") },
                    new Label { Text = "Mark as not dispensed", FontFamily = "NunitoExtraBold", FontSize = 22, TextColor = ThemeResources.Color("Navy") },
                    new ScrollView { Content = new VerticalStackLayout { Spacing = 14, Children = { infoBox, _reason, _note } }, MaximumHeightRequest = 420 },
                    _footnote,
                    _error,
                    buttons
                }
            }
        };
        Content = new Grid { Children = { dim, _card } };
    }

    public event EventHandler Confirmed;
    public event EventHandler CancelRequested;

    /// <summary>The picked reason (null if none).</summary>
    public string Reason => _reason.SelectedValue as string;

    public string Note => _note.Value?.Trim();

    public Task ShowAsync(IReadOnlyList<PharmacyPrescription> items)
    {
        var first = items[0];
        _info.Children.Clear();
        _info.Children.Add(new Label
        {
            FormattedText = new FormattedString
            {
                Spans =
                {
                    new Span { Text = first.PetName, FontFamily = "DMSansBold", FontSize = 15, TextColor = ThemeResources.Color("Navy") },
                    new Span { Text = "  ·  " + first.OwnerName, FontSize = 15, TextColor = ThemeResources.Color("BodyText") }
                }
            }
        });
        foreach (var p in items)
            _info.Children.Add(new Label { Text = p.MedicineName + " × " + p.QuantityText, FontFamily = "DMSansMedium", FontSize = 14.5, TextColor = ThemeResources.Color("Navy") });

        _footnote.Text = items.Count == 1
            ? "This medicine won't be billed and the stock won't change."
            : "These medicines won't be billed and the stock won't change.";
        _actionText = items.Count == 1 ? "Mark as not dispensed" : "Mark " + items.Count + " as not dispensed";
        _action.Text = _actionText;
        _action.IsEnabled = true;

        _reason.SetItems(DispenseStatuses.Reasons.Select(r => (r, (object)r)));   // no reason picked yet
        _reason.SetError(null);
        _note.Value = string.Empty;
        _note.SetError(null);
        _note.IsVisible = false;
        ShowError(null);

        Opacity = 0;
        _card.Scale = 0.97;
        IsVisible = true;
        return Task.WhenAll(this.FadeTo(1, 160, Easing.CubicOut), _card.ScaleTo(1, 160, Easing.CubicOut));
    }

    /// <summary>Field errors ("reason", "note") and a general message.</summary>
    public void ShowResult(OperationResult result)
    {
        if (result.FieldErrors != null)
        {
            if (result.FieldErrors.TryGetValue(ReasonField, out var r)) _reason.SetError(r);
            if (result.FieldErrors.TryGetValue(NoteField, out var n)) _note.SetError(n);
        }
        ShowError(result.FieldErrors?.Count > 0 ? null : result.Message);
    }

    public void SetBusy(bool busy)
    {
        _action.IsEnabled = !busy;
        _action.Text = busy ? "Saving…" : _actionText;
    }

    public async Task HideAsync()
    {
        if (!IsVisible) return;
        await Task.WhenAll(this.FadeTo(0, 140, Easing.CubicIn), _card.ScaleTo(0.97, 140, Easing.CubicIn));
        IsVisible = false;
    }

    private void ShowError(string message)
    {
        _error.Text = message ?? string.Empty;
        _error.IsVisible = !string.IsNullOrEmpty(message);
    }
}
