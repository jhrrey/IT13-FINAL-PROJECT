using Microsoft.Maui.Controls.Shapes;
using VetCare.Helpers;
using VetCare.Models;
using VetCare.Models.Entities;
using VetCare.Views.Controls;

namespace VetCare.Views.Shared;

/// <summary>
/// Log contact (CRM features, section 3.B, 440px): who and why (read only), how the owner was contacted, the outcome
/// and an optional short note. "Reached - will book" offers "Book appointment now".
/// </summary>
public sealed class LogContactPanel : ContentView
{
    public const double PanelWidth = 440;
    public const string MethodField = "method";
    public const string OutcomeField = "outcome";
    public const string NotesField = "notes";

    private readonly List<(string Method, Border Chip, Label Text, LucideIcon Icon)> _chips = new();
    private readonly PickerField _outcome;
    private readonly Editor _notes;
    private readonly Border _notesBox;
    private readonly Label _counter, _methodError, _outcomeError, _notesError, _message;
    private readonly View _bookBox;
    private readonly HoverButton _save;
    private string _method;

    public LogContactPanel(FollowUpItem item)
    {
        Item = item;

        // Who and why (read only) ---------------------------------------------------------------------------------
        var (bg, fg) = ContactReasons.ColorsFor(item.Reason);
        var details = new Label { FontSize = 13.5, TextColor = ThemeResources.Color("BodyText"), LineBreakMode = LineBreakMode.WordWrap };
        details.FormattedText = new FormattedString
        {
            Spans =
            {
                new Span { Text = item.Details ?? string.Empty },
                new Span { Text = item.DetailsStrong ?? string.Empty, FontFamily = "DMSansBold", TextColor = ThemeResources.Color(item.Urgent ? "Danger" : "Navy") }
            }
        };
        var summary = new Border
        {
            Padding = new Thickness(16, 14),
            StrokeThickness = 0,
            StrokeShape = new RoundRectangle { CornerRadius = 10 },
            BackgroundColor = ThemeResources.Color("CyanSoft"),
            Content = new VerticalStackLayout
            {
                Spacing = 6,
                Children =
                {
                    new Label { Text = item.OwnerName + (item.IsGuest ? " (guest)" : string.Empty), FontFamily = "DMSansBold", FontSize = 16, TextColor = ThemeResources.Color("Navy") },
                    new Label { Text = Validator.FormatPhMobile(item.ContactNo) + (string.IsNullOrEmpty(item.PetName) ? string.Empty : " · " + item.PetName), FontSize = 14, TextColor = ThemeResources.Color("BodyText") },
                    new HorizontalStackLayout { Spacing = 8, Children = { Badges.Pill(ContactReasons.Label(item.Reason), fg, bg) } },
                    details
                }
            }
        };

        // Method chips --------------------------------------------------------------------------------------------
        var chipRow = new WrapLayout();
        foreach (var method in ContactMethods.All)
        {
            var icon = new LucideIcon { Icon = ContactMethods.IconFor(method), WidthRequest = 16, HeightRequest = 16, VerticalOptions = LayoutOptions.Center };
            var text = new Label { Text = method, FontSize = 14, VerticalOptions = LayoutOptions.Center };
            var chip = new Border
            {
                Padding = new Thickness(12, 8),
                Margin = new Thickness(0, 0, 8, 8),
                StrokeThickness = 1,
                StrokeShape = new RoundRectangle { CornerRadius = 8 },
                Content = new HorizontalStackLayout { Spacing = 6, Children = { icon, text } }
            };
            var tap = new TapGestureRecognizer();
            string m = method;
            tap.Tapped += (s, e) => SelectMethod(m);
            chip.GestureRecognizers.Add(tap);
            HandCursor.Apply(chip);
            SemanticProperties.SetDescription(chip, method);
            _chips.Add((method, chip, text, icon));
            chipRow.Children.Add(chip);
        }
        _methodError = PharmacyKit.ErrorLabel();
        SelectMethod(ContactMethods.Call);

        // Outcome ---------------------------------------------------------------------------------------------------
        _outcome = new PickerField("outcome", "Outcome *");
        _outcome.SetItems(ContactOutcomes.All.Select(o => (o, (object)o)), null);
        _outcomeError = PharmacyKit.ErrorLabel();

        // "Reached - will book": book right away.
        var book = PharmacyKit.SmallButton("Book appointment now", "calendar-plus", true, () => BookNowRequested?.Invoke(this, EventArgs.Empty), "Book appointment now");
        _bookBox = new Border
        {
            IsVisible = false,
            Padding = new Thickness(14, 12),
            StrokeThickness = 0,
            StrokeShape = new RoundRectangle { CornerRadius = 10 },
            BackgroundColor = ThemeResources.Color("Mint"),
            Content = new VerticalStackLayout
            {
                Spacing = 8,
                Children =
                {
                    new Label { Text = "They want to come in. Book the visit while you have them on the line.", FontSize = 13.5, TextColor = ThemeResources.Color("CompletedText"), LineBreakMode = LineBreakMode.WordWrap },
                    book
                }
            }
        };
        _outcome.SelectionChanged += (s, e) =>
        {
            PharmacyKit.SetError(_outcomeError, null, null);
            _bookBox.IsVisible = _outcome.SelectedValue as string == ContactOutcomes.WillBook && BookAvailable;
        };

        // Notes -------------------------------------------------------------------------------------------------------
        _notes = new Editor
        {
            Placeholder = "e.g., Will come on Saturday morning",
            MaxLength = 255,
            AutoSize = EditorAutoSizeOption.TextChanges,
            MinimumHeightRequest = 80,
            FontFamily = "DMSans",
            FontSize = 15,
            TextColor = ThemeResources.Color("Navy"),
            PlaceholderColor = ThemeResources.Color("Placeholder"),
            BackgroundColor = Colors.Transparent
        };
        _notesBox = new Border { Style = ThemeResources.Get<Style>("InputBox"), Padding = new Thickness(10, 4), Content = _notes };
        _counter = new Label { Text = "0/255", FontSize = 12, TextColor = ThemeResources.Color("Muted"), HorizontalOptions = LayoutOptions.End };
        _notesError = PharmacyKit.ErrorLabel();
        _notes.TextChanged += (s, e) => { _counter.Text = (_notes.Text?.Length ?? 0) + "/255"; PharmacyKit.SetError(_notesError, null, _notesBox); };

        _message = new Label { IsVisible = false, FontFamily = "DMSansMedium", FontSize = 14, TextColor = ThemeResources.Color("Danger") };

        var form = new VerticalStackLayout
        {
            Padding = new Thickness(24, 20),
            Spacing = 18,
            Children =
            {
                summary,
                new VerticalStackLayout { Children = { PharmacyKit.FieldLabel("How did you contact them?"), chipRow, _methodError } },
                new VerticalStackLayout { Children = { _outcome, _outcomeError } },
                _bookBox,
                new VerticalStackLayout
                {
                    Children =
                    {
                        PharmacyKit.FieldLabel("Notes"), _notesBox,
                        new Grid { ColumnDefinitions = { new ColumnDefinition(GridLength.Star), new ColumnDefinition(GridLength.Auto) }, Children = { PharmacyKit.Hint("Don't write medical details here.") } },
                        _counter, _notesError
                    }
                },
                _message
            }
        };

        _save = new HoverButton { Text = "Save", Style = ThemeResources.Get<Style>("WorkspaceButton") };
        _save.Clicked += (s, e) => SaveRequested?.Invoke(this, EventArgs.Empty);
        Content = PharmacyKit.PanelFrame("Log contact", null, form, () => CancelRequested?.Invoke(this, EventArgs.Empty), _save);
    }

    public FollowUpItem Item { get; }

    /// <summary>Show "Book appointment now" (someone can open the booking panel).</summary>
    public bool BookAvailable { get; set; } = true;

    public event EventHandler SaveRequested;
    public event EventHandler CancelRequested;
    public event EventHandler BookNowRequested;

    public (string Method, string Outcome, string Notes) Read() => (_method, _outcome.SelectedValue as string, _notes.Text?.Trim());

    public void ShowResult(OperationResult result)
    {
        var errors = result.FieldErrors ?? new Dictionary<string, string>();
        string Get(string key) => errors.TryGetValue(key, out var m) ? m : null;
        PharmacyKit.SetError(_methodError, Get(MethodField), null);
        PharmacyKit.SetError(_outcomeError, Get(OutcomeField), null);
        PharmacyKit.SetError(_notesError, Get(NotesField), _notesBox);
        _message.Text = result.Message ?? string.Empty;
        _message.IsVisible = !string.IsNullOrEmpty(result.Message) && errors.Count == 0;
    }

    public void SetBusy(bool busy)
    {
        _save.IsEnabled = !busy;
        _save.Text = busy ? "Saving…" : "Save";
    }

    /// <summary>Selected chip: cyan background, bold navy text, navy border.</summary>
    private void SelectMethod(string method)
    {
        _method = method;
        foreach (var (m, chip, text, icon) in _chips)
        {
            bool on = m == method;
            chip.BackgroundColor = ThemeResources.Color(on ? "Cyan" : "Surface");
            chip.Stroke = ThemeResources.Color(on ? "Navy" : "BorderColor");
            text.FontFamily = on ? "DMSansBold" : "DMSansMedium";
            text.TextColor = ThemeResources.Color("Navy");
            icon.StrokeColor = ThemeResources.Color("Navy");
        }
        PharmacyKit.SetError(_methodError, null, null);
    }
}
