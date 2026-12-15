using System.Globalization;
using Microsoft.Maui.Controls.Shapes;
using VetCare.Helpers;
using VetCare.Models.Entities;
using VetCare.Views.Controls;

namespace VetCare.Views.Shared;

/// <summary>
/// Owner history summary (CRM features, section 3.D): client since, pets, visits, last and next visit, billed, paid,
/// outstanding balance and no-shows. Veterinarians don't see the three money blocks (rule 8).
/// Eight blocks in a row on wide windows, two rows of four otherwise.
/// </summary>
public sealed class OwnerSummaryCard : ContentView
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
    private readonly Grid _grid = new() { ColumnSpacing = 0, RowSpacing = 14 };
    private readonly List<View> _blocks = new();
    private int _columns;

    public OwnerSummaryCard(OwnerHistory h, bool showMoney)
    {
        _blocks.Add(Block("paw-print", h.Pets.ToString(), "Pets"));
        _blocks.Add(Block("calendar-check", h.TotalVisits.ToString(), "Total visits"));
        _blocks.Add(Block("history", h.LastVisit?.ToString("MMM dd, yyyy", Inv) ?? "None", "Last visit", h.LastVisit == null ? "Muted" : "Navy"));
        _blocks.Add(Block("calendar-days", h.NextAppointment?.ToString("MMM dd, yyyy", Inv) ?? "None", "Next appointment", h.NextAppointment == null ? "Muted" : "Navy"));
        if (showMoney)
        {
            _blocks.Add(Block("receipt", CurrencyHelper.Peso(h.TotalBilled), "Total billed"));
            _blocks.Add(Block("wallet", CurrencyHelper.Peso(h.TotalPaid), "Total paid", "Success"));
            _blocks.Add(Block("circle-dollar-sign", CurrencyHelper.Peso(h.Outstanding), "Outstanding balance", h.Outstanding > 0 ? "Orange" : "Success", bold: h.Outstanding > 0));
        }
        _blocks.Add(Block("user-x", h.NoShows.ToString(), "No-shows", h.NoShows > 0 ? "Warning" : "Navy"));

        var title = new HorizontalStackLayout
        {
            Spacing = 10,
            Children =
            {
                new Label { Text = "Owner history", FontFamily = "NunitoExtraBold", FontSize = 18, TextColor = ThemeResources.Color("Navy"), VerticalOptions = LayoutOptions.Center },
                Badges.Pill("Client since " + h.ClientSince.ToString("MMM yyyy", Inv), "Navy", "CyanSoft")
            }
        };
        Content = new Border
        {
            Style = ThemeResources.Get<Style>("WorkspaceCard"),
            Padding = new Thickness(20, 16),
            Content = new VerticalStackLayout { Spacing = 14, Children = { title, _grid } }
        };
        SizeChanged += (s, e) => Arrange(Width);
        Arrange(0);
    }

    private void Arrange(double width)
    {
        int columns = width <= 0 || width >= 1100 ? _blocks.Count : (_blocks.Count + 1) / 2;
        if (columns == _columns) return;
        _columns = columns;
        _grid.Children.Clear();
        _grid.ColumnDefinitions.Clear();
        _grid.RowDefinitions.Clear();
        for (int c = 0; c < columns; c++) _grid.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Star));
        for (int i = 0; i < _blocks.Count; i++)
        {
            int row = i / columns, col = i % columns;
            if (col == 0) _grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
            var cell = new Grid { Padding = new Thickness(col == 0 ? 0 : 14, 0, 8, 0) };
            if (col > 0) cell.Add(new BoxView { WidthRequest = 1, Color = ThemeResources.Color("BorderColor"), HorizontalOptions = LayoutOptions.Start, Margin = new Thickness(-14, 0, 0, 0) });
            if (_blocks[i].Parent is Layout old) old.Children.Remove(_blocks[i]);
            cell.Add(_blocks[i]);
            _grid.Add(cell, col, row);
        }
    }

    /// <summary>Small icon, big value, gray label.</summary>
    private static View Block(string icon, string value, string label, string colorKey = "Navy", bool bold = true) => new VerticalStackLayout
    {
        Spacing = 4,
        Children =
        {
            new LucideIcon { Icon = icon, StrokeColor = ThemeResources.Color("BodyText"), WidthRequest = 18, HeightRequest = 18, HorizontalOptions = LayoutOptions.Start },
            new Label { Text = value, FontFamily = bold ? "NunitoExtraBold" : "DMSansBold", FontSize = 18, TextColor = ThemeResources.Color(colorKey), LineBreakMode = LineBreakMode.NoWrap },
            new Label { Text = label, FontSize = 13, TextColor = ThemeResources.Color("BodyText"), LineBreakMode = LineBreakMode.WordWrap }
        }
    };
}
