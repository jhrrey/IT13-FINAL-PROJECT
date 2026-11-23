using System.Globalization;
using System.Text.Json;
using Microsoft.Maui.Controls.Shapes;
using VetCare.Models.Entities;
using VetCare.Views.Controls;

namespace VetCare.Views.Shared;

/// <summary>
/// Audit entry details (Audit trail, section 9.B, 460px): the action and severity, what happened, who and where,
/// the record, and the changed fields (before struck through, after in bold). Read-only.
/// </summary>
public sealed class AuditDetailDrawer : ContentView
{
    public const double PanelWidth = 460;

    public AuditDetailDrawer(AuditEntry e, bool showClinic)
    {
        // Header: pills + close ------------------------------------------------------------------------------------
        var header = new Grid { Padding = new Thickness(24, 18), ColumnSpacing = 8, ColumnDefinitions = { new ColumnDefinition(GridLength.Star), new ColumnDefinition(GridLength.Auto) } };
        header.Add(new VerticalStackLayout
        {
            Spacing = 10,
            Children =
            {
                new Label { Text = "Audit entry", FontFamily = "NunitoExtraBold", FontSize = 24, TextColor = ThemeResources.Color("Navy") },
                new HorizontalStackLayout { Spacing = 8, Children = { Badges.AuditAction(e.Action), Badges.AuditSeverity(e.Severity) } }
            }
        }, 0, 0);
        var close = PageKit.IconButton("x", "Close", () => CloseRequested?.Invoke(this, EventArgs.Empty));
        close.VerticalOptions = LayoutOptions.Start;
        header.Add(close, 1, 0);

        var body = new VerticalStackLayout { Padding = new Thickness(24, 20), Spacing = 24 };

        // What happened --------------------------------------------------------------------------------------------
        body.Children.Add(Section("What happened", new Label
        {
            Text = e.Summary,
            FontSize = 15,
            FontFamily = "DMSansMedium",
            TextColor = ThemeResources.Color("Navy"),
            LineBreakMode = LineBreakMode.WordWrap
        }));

        // Who and where --------------------------------------------------------------------------------------------
        var who = new VerticalStackLayout { Spacing = 12 };
        who.Children.Add(Row("user", "User", e.UserName ?? "Unknown"));
        who.Children.Add(Row("badge-check", "Role", e.RoleName));
        if (showClinic) who.Children.Add(Row("building-2", "Clinic", e.ClinicName ?? (e.ClinicId == null ? "Platform" : null)));
        who.Children.Add(Row("monitor", "Computer", e.DeviceName));
        who.Children.Add(Row("clock", "Date & time", e.OccurredAt.ToString("MMM d, yyyy h:mm:ss tt", CultureInfo.InvariantCulture)));
        who.Children.Add(Row("layout-grid", "Module", AuditModules.Label(e.Module)));
        if (e.SyncedLater)
            who.Children.Add(new Label
            {
                Text = "Synced later · made offline, received " + e.CreatedAt.ToString("MMM d, h:mm tt", CultureInfo.InvariantCulture),
                FontSize = 12.5,
                TextColor = ThemeResources.Color("Muted")
            });
        body.Children.Add(Section("Who and where", who));

        // Record ---------------------------------------------------------------------------------------------------
        if (e.EntityType != null || e.EntityLabel != null)
        {
            string id = e.EntityId == null ? null : (e.EntityType ?? "Record") + " #" + e.EntityId;
            var record = new VerticalStackLayout { Spacing = 2 };
            record.Children.Add(new Label { Text = e.EntityLabel ?? e.EntityType, FontFamily = "DMSansBold", FontSize = 14.5, TextColor = ThemeResources.Color("Navy"), LineBreakMode = LineBreakMode.WordWrap });
            if (id != null) record.Children.Add(new Label { Text = id, FontSize = 12.5, TextColor = ThemeResources.Color("Muted") });
            body.Children.Add(Section("Record", record));
        }

        // Changes --------------------------------------------------------------------------------------------------
        var changes = Changes(e);
        if (changes != null) body.Children.Add(Section("Changes", changes));

        var footer = new HorizontalStackLayout
        {
            Padding = new Thickness(24, 16),
            Spacing = 8,
            Children =
            {
                new LucideIcon { Icon = "lock", StrokeColor = ThemeResources.Color("Muted"), WidthRequest = 14, HeightRequest = 14, VerticalOptions = LayoutOptions.Center },
                new Label { Text = "Audit entries can't be edited or deleted.", FontSize = 13, TextColor = ThemeResources.Color("Muted"), VerticalOptions = LayoutOptions.Center }
            }
        };

        var layout = new Grid { RowDefinitions = { new RowDefinition(GridLength.Auto), new RowDefinition(GridLength.Star), new RowDefinition(GridLength.Auto) } };
        layout.Add(new Grid { Children = { header, Line(LayoutOptions.End) } }, 0, 0);
        layout.Add(new ScrollView { Content = body }, 0, 1);
        layout.Add(new Grid { Children = { footer, Line(LayoutOptions.Start) } }, 0, 2);
        Content = layout;
    }

    public event EventHandler CloseRequested;

    /// <summary>Field / Before / After. Medical record edits list the fields only (Audit trail rule 6).</summary>
    private static View Changes(AuditEntry e)
    {
        var before = Parse(e.OldValues);
        var after = Parse(e.NewValues);
        if (before.Count == 0 && after.Count == 0) return null;

        bool namesOnly = e.Module == AuditModules.MedicalRecord || after.Values.All(v => v == "(changed)");
        if (namesOnly)
        {
            var list = new VerticalStackLayout { Spacing = 8 };
            var fields = new FlexLayoutWrap();
            foreach (var field in after.Keys) fields.Add(Badges.Pill(field, "Navy", "PaleBlue"));
            list.Children.Add(fields.View);
            list.Children.Add(new HorizontalStackLayout
            {
                Spacing = 6,
                Children =
                {
                    new LucideIcon { Icon = "eye-off", StrokeColor = ThemeResources.Color("Muted"), WidthRequest = 14, HeightRequest = 14, VerticalOptions = LayoutOptions.Center },
                    new Label { Text = "Details are not stored for privacy.", FontSize = 13, TextColor = ThemeResources.Color("Muted"), VerticalOptions = LayoutOptions.Center }
                }
            });
            return list;
        }

        var table = new Grid
        {
            ColumnSpacing = 12,
            RowSpacing = 0,
            ColumnDefinitions = { new ColumnDefinition(new GridLength(1, GridUnitType.Star)), new ColumnDefinition(new GridLength(1.3, GridUnitType.Star)), new ColumnDefinition(new GridLength(1.3, GridUnitType.Star)) }
        };
        int row = 0;
        void AddRow(View a, View b, View c, bool head = false)
        {
            table.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
            if (head)
            {
                var bg = new BoxView { Color = ThemeResources.Color("InputBackground"), Margin = new Thickness(-8, 0) };
                table.Add(bg, 0, row);
                Grid.SetColumnSpan(bg, 3);
            }
            else if (row > 0)
            {
                var line = new BoxView { HeightRequest = 1, Color = ThemeResources.Color("BorderColor"), VerticalOptions = LayoutOptions.Start };
                table.Add(line, 0, row);
                Grid.SetColumnSpan(line, 3);
            }
            table.Add(a, 0, row);
            table.Add(b, 1, row);
            table.Add(c, 2, row);
            row++;
        }
        Label Head(string t) => new() { Text = t.ToUpperInvariant(), FontFamily = "DMSansBold", FontSize = 11.5, CharacterSpacing = 0.6, TextColor = ThemeResources.Color("SectionLabel"), Margin = new Thickness(0, 9) };
        AddRow(Head("Field"), Head("Before"), Head("After"), head: true);
        foreach (var field in before.Keys.Union(after.Keys))
        {
            before.TryGetValue(field, out string old);
            after.TryGetValue(field, out string @new);
            AddRow(
                new Label { Text = field, FontSize = 13.5, TextColor = ThemeResources.Color("BodyText"), Margin = new Thickness(0, 10), LineBreakMode = LineBreakMode.WordWrap },
                new Label { Text = string.IsNullOrEmpty(old) ? "—" : old, FontSize = 13.5, TextColor = ThemeResources.Color("Muted"), TextDecorations = string.IsNullOrEmpty(old) ? TextDecorations.None : TextDecorations.Strikethrough, Margin = new Thickness(0, 10), LineBreakMode = LineBreakMode.WordWrap },
                new Label { Text = string.IsNullOrEmpty(@new) ? "—" : @new, FontSize = 13.5, FontFamily = "DMSansBold", TextColor = ThemeResources.Color("Navy"), Margin = new Thickness(0, 10), LineBreakMode = LineBreakMode.WordWrap });
        }
        return new Border
        {
            Padding = new Thickness(8, 0),
            Stroke = ThemeResources.Color("BorderColor"),
            StrokeThickness = 1,
            StrokeShape = new RoundRectangle { CornerRadius = 8 },
            Content = table
        };
    }

    private static Dictionary<string, string> Parse(string json)
    {
        if (string.IsNullOrWhiteSpace(json)) return new Dictionary<string, string>();
        try
        {
            using var doc = JsonDocument.Parse(json);
            return doc.RootElement.EnumerateObject().ToDictionary(p => p.Name, p => p.Value.ValueKind == JsonValueKind.Null ? null : p.Value.ToString());
        }
        catch (JsonException) { return new Dictionary<string, string>(); }
    }

    private static View Section(string title, View content) => new VerticalStackLayout
    {
        Spacing = 10,
        Children = { new Label { Text = title, FontFamily = "DMSansBold", FontSize = 16, TextColor = ThemeResources.Color("Navy") }, content }
    };

    private static View Row(string icon, string label, string value)
    {
        var grid = new Grid { ColumnSpacing = 12, ColumnDefinitions = { new ColumnDefinition(GridLength.Auto), new ColumnDefinition(new GridLength(110)), new ColumnDefinition(GridLength.Star) } };
        grid.Add(new LucideIcon { Icon = icon, StrokeColor = ThemeResources.Color("BodyText"), WidthRequest = 17, HeightRequest = 17, VerticalOptions = LayoutOptions.Center }, 0, 0);
        grid.Add(new Label { Text = label, FontSize = 14, TextColor = ThemeResources.Color("Muted"), VerticalOptions = LayoutOptions.Center }, 1, 0);
        grid.Add(new Label { Text = string.IsNullOrEmpty(value) ? "—" : value, FontSize = 14.5, FontFamily = "DMSansMedium", TextColor = ThemeResources.Color("Navy"), LineBreakMode = LineBreakMode.WordWrap, VerticalOptions = LayoutOptions.Center }, 2, 0);
        return grid;
    }

    private static BoxView Line(LayoutOptions position) => new() { HeightRequest = 1, Color = ThemeResources.Color("BorderColor"), VerticalOptions = position };

    /// <summary>Pills that wrap onto new lines (WrapLayout).</summary>
    private sealed class FlexLayoutWrap
    {
        public WrapLayout View { get; } = new();
        public void Add(View v) { v.Margin = new Thickness(0, 0, 6, 6); View.Children.Add(v); }
    }
}
