using Microsoft.Maui.Controls.Shapes;
using VetCare.Models.Repositories;
using VetCare.Views.Controls;

namespace VetCare.Views.Shared;

/// <summary>
/// The dispensing popup (bottom right, Cashier/Staff): a white card with a 4px amber left border, a pill icon,
/// bold "2 prescriptions to dispense", the gray line "Luna · Pedro Reyes · Dr. Grace Lim" and an orange "View"
/// button. It disappears after 8 seconds. On narrow windows it spans the bottom.
/// </summary>
public sealed class DispenseAlertToast : ContentView
{
    private readonly Border _card;
    private readonly Label _title;
    private readonly Label _line;
    private int _number;
    private PendingVisit _visit;

    public DispenseAlertToast()
    {
        IsVisible = false;
        HorizontalOptions = LayoutOptions.End;
        VerticalOptions = LayoutOptions.End;

        _title = new Label { FontFamily = "DMSansBold", FontSize = 15, TextColor = ThemeResources.Color("Navy"), LineBreakMode = LineBreakMode.TailTruncation };
        _line = new Label { FontSize = 13, TextColor = ThemeResources.Color("Muted"), LineBreakMode = LineBreakMode.TailTruncation };
        var view = new HoverButton { Text = "View", Style = ThemeResources.Get<Style>("WorkspaceButton"), HeightRequest = 36, Padding = new Thickness(18, 0), VerticalOptions = LayoutOptions.Center };
        view.Clicked += (s, e) =>
        {
            var visit = _visit;
            Hide();
            if (visit != null) ViewRequested?.Invoke(this, visit);
        };
        var close = PageKit.IconButton("x", "Close", Hide);
        close.WidthRequest = close.HeightRequest = 28;
        close.VerticalOptions = LayoutOptions.Start;

        var body = new Grid
        {
            ColumnSpacing = 12,
            Padding = new Thickness(16, 14, 10, 14),
            ColumnDefinitions = { new ColumnDefinition(GridLength.Auto), new ColumnDefinition(GridLength.Star), new ColumnDefinition(GridLength.Auto), new ColumnDefinition(GridLength.Auto) }
        };
        body.Add(new IconBadge { Icon = "pill", Size = 38, IconSize = 19, CircleColor = ThemeResources.Color("WarningSoft"), IconColor = ThemeResources.Color("ConsultText"), VerticalOptions = LayoutOptions.Center }, 0, 0);
        body.Add(new VerticalStackLayout { Spacing = 2, VerticalOptions = LayoutOptions.Center, Children = { _title, _line } }, 1, 0);
        body.Add(view, 2, 0);
        body.Add(close, 3, 0);

        _card = new Border
        {
            WidthRequest = 440,
            Margin = new Thickness(0, 0, 28, 28),
            StrokeThickness = 1,
            Stroke = ThemeResources.Color("BorderColor"),
            StrokeShape = new RoundRectangle { CornerRadius = 10 },
            BackgroundColor = ThemeResources.Color("Surface"),
            Shadow = new Shadow { Brush = ThemeResources.Color("Navy"), Offset = new Point(0, 6), Radius = 18, Opacity = 0.18f },
            Content = new Grid
            {
                ColumnDefinitions = { new ColumnDefinition(new GridLength(4)), new ColumnDefinition(GridLength.Star) },
                Children = { new BoxView { Color = ThemeResources.Color("Warning") } }
            }
        };
        ((Grid)_card.Content).Add(body, 1, 0);
        Content = _card;

        SizeChanged += (s, e) => Fit();
    }

    /// <summary>"View" was pressed: open Prescriptions for this visit.</summary>
    public event EventHandler<PendingVisit> ViewRequested;

    public async void Show(PendingVisit visit)
    {
        _visit = visit;
        _title.Text = visit.CountText;
        _line.Text = visit.PetName + " · " + visit.OwnerName + " · " + visit.VetName;
        SemanticProperties.SetDescription(_card, visit.PetName + " (" + visit.OwnerName + "): " + visit.CountText);
        int mine = ++_number;
        Opacity = 0;
        TranslationY = 12;
        IsVisible = true;
        Fit();
        await Task.WhenAll(this.FadeTo(1, 180, Easing.CubicOut), this.TranslateTo(0, 0, 180, Easing.CubicOut));
        await Task.Delay(8000);
        if (mine == _number && IsVisible) await HideAnimatedAsync();
    }

    private void Hide()
    {
        _number++;
        IsVisible = false;
    }

    private async Task HideAnimatedAsync()
    {
        await this.FadeTo(0, 200, Easing.CubicIn);
        IsVisible = false;
    }

    /// <summary>Full width (16px gutters) when the window is narrow.</summary>
    private void Fit()
    {
        var host = Parent as View;
        double width = host?.Width ?? 0;
        bool narrow = width > 0 && width < 520;
        _card.WidthRequest = narrow ? width - 32 : 440;
        _card.Margin = narrow ? new Thickness(16, 0, 16, 16) : new Thickness(0, 0, 28, 28);
    }
}
