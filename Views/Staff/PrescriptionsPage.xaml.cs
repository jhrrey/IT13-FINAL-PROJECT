using Microsoft.Maui.Controls.Shapes;
using VetCare.Helpers;
using VetCare.Models;
using VetCare.Models.Entities;
using VetCare.Models.Repositories;
using VetCare.Views.Controls;
using VetCare.Views.Shared;

namespace VetCare.Views.Staff;

/// <summary>
/// The Prescriptions page: "To dispense" (grouped per visit, with "Dispense all" / "Mark all as not dispensed",
/// and a Waiting column) and "History" (dispensed and not dispensed, with Undo while the visit has no bill).
/// Displays what PharmacyController gives it and raises events; the rules live in the controller.
/// </summary>
public partial class PrescriptionsPage : ContentView
{
    // Pet, owner, vet and date are in each visit's group header, so the rows fit the normal window.
    // Medicine, Dosage and Instructions share the spare width; the numbers and the actions keep a fixed width.
    private static readonly FlexColumn[] DispenseColumns =
    {
        new("Medicine", 190, true), new("Qty", 90), new("Dosage", 100, true), new("Instructions", 130, true), new("Stock", 115), new("Waiting", 100), new("", 190)
    };

    private static readonly FlexColumn[] HistoryColumns =
    {
        new("Date", 115), new("Pet", 130, true), new("Owner", 140, true), new("Medicine", 170, true), new("Qty", 90), new("Status", 150), new("By", 115, true), new("", 110)
    };

    private static readonly (string Text, string Value)[] StatusOptions =
    {
        ("All statuses", null), ("Dispensed", DispenseStatuses.Dispensed), ("Not dispensed", DispenseStatuses.NotDispensed)
    };

    private readonly List<(Label Label, BoxView Line, Border Count)> _tabs = new();
    private IReadOnlyList<User> _vets = Array.Empty<User>();
    private IDispatcherTimer _searchTimer;
    private PagedResult<PharmacyPrescription> _page;
    private bool _canDispense;
    private bool _silent;
    private double _width;

    public PrescriptionsPage()
    {
        InitializeComponent();

        AddTab("To dispense", 0, withCount: true);
        AddTab("History", 1, withCount: false);
        SelectTab(0, raise: false);

        _silent = true;
        Fill(VetPicker, "All vets", Array.Empty<string>());
        Fill(StatusPicker, StatusOptions[0].Text, StatusOptions.Skip(1).Select(o => o.Text));
        _silent = false;
        VetPicker.SelectedIndexChanged += (s, e) => Raise();
        StatusPicker.SelectedIndexChanged += (s, e) => Raise();
        FromDate.DateChanged += (s, e) => Raise();
        ToDate.DateChanged += (s, e) => Raise();
        ClearDatesButton.Clicked += (s, e) => { _silent = true; FromDate.Date = null; ToDate.Date = null; _silent = false; Raise(); };
        SearchEntry.TextChanged += (s, e) =>
        {
            _searchTimer ??= CreateSearchTimer();
            _searchTimer.Stop();
            _searchTimer.Start();
        };
        PrevButton.Clicked += (s, e) => { if (_page?.HasPrevious == true) PageRequested?.Invoke(this, _page.Page - 1); };
        NextButton.Clicked += (s, e) => { if (_page?.HasNext == true) PageRequested?.Invoke(this, _page.Page + 1); };

        ScrollFocus.DontScrollOnFocus(PageScroll, TableScroll);
        SizeChanged += (s, e) =>
        {
            if (Width <= 0 || Math.Abs(Width - _width) < 1) return;
            bool wasWide = _width <= 0 || _width >= 980;
            _width = Width;
            if ((_width >= 980) != wasWide) PageKit.Reflow(SummaryGrid, SummaryColumns());
        };
    }

    public event EventHandler FiltersChanged;
    public event EventHandler<int> PageRequested;
    public event EventHandler<int> TabChanged;
    public event EventHandler<IReadOnlyList<PharmacyPrescription>> DispenseRequested;
    public event EventHandler<IReadOnlyList<PharmacyPrescription>> NotDispensedRequested;
    public event EventHandler<(View Anchor, PharmacyPrescription Prescription)> RowMenuRequested;
    public event EventHandler<PharmacyPrescription> UndoRequested;
    public event EventHandler VisitFilterCleared;
    public event EventHandler<PharmacyPrescription> ReprintRequested;
    public event EventHandler<int> RecordRequested;

    /// <summary>Pharmacy.DispenseWarnMinutes: the Waiting time turns amber after this.</summary>
    public int WarnMinutes { get; set; } = 15;

    /// <summary>History status filter: Dispensed, NotDispensed or null (all).</summary>
    public string CurrentStatus => StatusPicker.SelectedIndex > 0 && StatusPicker.SelectedIndex < StatusOptions.Length ? StatusOptions[StatusPicker.SelectedIndex].Value : null;

    /// <summary>Switches to "To dispense" without raising TabChanged (the caller refreshes).</summary>
    public void OpenToDispense() => SelectTab(0, raise: false);

    /// <summary>"Showing Luna (Pedro Reyes) only · Show all", or hidden for null.</summary>
    public void ShowVisitFilter(string visitLabel)
    {
        VisitFilterHost.IsVisible = visitLabel != null;
        if (visitLabel == null) { VisitFilterHost.Content = null; return; }
        var show = new TextLink { Text = "Show all", FontSize = 14, VerticalOptions = LayoutOptions.Center };
        show.Clicked += (s, e) => VisitFilterCleared?.Invoke(this, EventArgs.Empty);
        var row = new Grid
        {
            Padding = new Thickness(16, 10),
            ColumnSpacing = 12,
            BackgroundColor = ThemeResources.Color("CyanSoft"),
            ColumnDefinitions = { new ColumnDefinition(GridLength.Auto), new ColumnDefinition(GridLength.Star), new ColumnDefinition(GridLength.Auto) }
        };
        row.Add(new LucideIcon { Icon = "pill", StrokeColor = ThemeResources.Color("Navy"), WidthRequest = 18, HeightRequest = 18, VerticalOptions = LayoutOptions.Center }, 0, 0);
        row.Add(new Label { Text = "Showing " + visitLabel + " only.", FontFamily = "DMSansMedium", FontSize = 14, TextColor = ThemeResources.Color("Navy"), VerticalOptions = LayoutOptions.Center }, 1, 0);
        row.Add(show, 2, 0);
        VisitFilterHost.Content = new Border { StrokeThickness = 0, StrokeShape = new RoundRectangle { CornerRadius = 10 }, Content = row };
    }

    public int CurrentTab { get; private set; }
    public string CurrentSearch => SearchEntry.Text?.Trim();
    public DateTime? CurrentFrom => FromDate.Date;
    public DateTime? CurrentTo => ToDate.Date;
    public int? CurrentVetId => VetPicker.SelectedIndex > 0 && VetPicker.SelectedIndex - 1 < _vets.Count ? _vets[VetPicker.SelectedIndex - 1].UserId : null;

    /// <summary>Rule 1: only Cashier/Staff dispense.</summary>
    public void SetCanDispense(bool canDispense) => _canDispense = canDispense;

    /// <summary>Opening the record from a group header (when the user may see medical records).</summary>
    public bool CanOpenRecord { get; set; }

    public void SetVets(IReadOnlyList<User> vets)
    {
        _silent = true;
        _vets = vets;
        Fill(VetPicker, "All vets", vets.Select(v => "Dr. " + v.FullName));
        _silent = false;
    }

    public void ShowSummary(PrescriptionSummary s)
    {
        var cards = new[]
        {
            PageKit.SummaryCard("clipboard-list", "WarningBox", s.ToDispense.ToString("N0"), "To dispense", "ConsultText"),
            PageKit.SummaryCard("package-check", "Mint", s.DispensedToday.ToString("N0"), "Dispensed today", "CompletedText"),
            PageKit.SummaryCard("package-x", "DangerSoft", s.WaitingForStock.ToString("N0"), "Waiting for stock", "Danger")
        };
        PageKit.PlaceInGrid(SummaryGrid, cards, SummaryColumns());

        var count = _tabs[0].Count;
        ((Label)count.Content).Text = s.ToDispense.ToString();
        count.IsVisible = s.ToDispense > 0;
    }

    public void ShowLoading() => ShowState(PageKit.StateMessage("Loading prescriptions…"));

    public void ShowError(string message) => ShowState(PageKit.StateMessage(message, "circle-alert", "DangerSoft"));

    // To dispense -----------------------------------------------------------------------------------------

    public void ShowToDispense(IReadOnlyList<PharmacyPrescription> items)
    {
        TableStack.Children.Clear();
        PagerRow.IsVisible = false;
        if (items.Count == 0)
        {
            bool filtered = !string.IsNullOrWhiteSpace(CurrentSearch) || CurrentVetId != null || CurrentFrom != null || CurrentTo != null;
            if (filtered) { ShowState(PageKit.StateMessage("No prescriptions match your filters.")); return; }
            // (A visit filter with nothing left is cleared by the controller, which shows the whole list.)
            var empty = new VerticalStackLayout { Spacing = 8, Padding = new Thickness(24, 44), HorizontalOptions = LayoutOptions.Center };
            empty.Children.Add(new IconBadge { Icon = "package-check", Size = 56, IconSize = 26, CircleColor = ThemeResources.Color("Mint"), IconColor = ThemeResources.Color("CompletedText"), HorizontalOptions = LayoutOptions.Center });
            empty.Children.Add(new Label { Text = "All prescriptions dispensed", FontFamily = "DMSansBold", FontSize = 18, TextColor = ThemeResources.Color("Navy"), HorizontalOptions = LayoutOptions.Center, Margin = new Thickness(0, 4, 0, 0) });
            empty.Children.Add(new Label { Text = "New prescriptions appear here after a consultation.", FontSize = 14, TextColor = ThemeResources.Color("BodyText"), HorizontalOptions = LayoutOptions.Center });
            ShowState(empty);
            return;
        }

        var table = new FlexTable(DispenseColumns);
        foreach (var visit in items.GroupBy(p => p.AppointmentId))
        {
            var rows = visit.ToList();
            table.AddMessage(GroupHeader(rows));
            foreach (var p in rows) AddDispenseRow(table, p);
        }
        // The FlexTable has its own sideways scroll, so it sits in the state area.
        TableScroll.IsVisible = false;
        TableState.Content = table;
        TableState.IsVisible = true;
        Dispatcher.Dispatch(async () => await TableScroll.ScrollToAsync(0, 0, false));
    }

    /// <summary>"Luna · Pedro Reyes · Dr. Grace Lim · Nov 16, 2026" with "Dispense all" on the right.</summary>
    private View GroupHeader(IReadOnlyList<PharmacyPrescription> rows)
    {
        var first = rows[0];
        var grid = new Grid
        {
            HeightRequest = 60,
            Padding = new Thickness(20, 0),
            BackgroundColor = ThemeResources.Color("LightGray"),
            ColumnSpacing = 12,
            ColumnDefinitions = { new ColumnDefinition(GridLength.Star), new ColumnDefinition(GridLength.Auto) }
        };
        // Two lines, so the actions on the right fit: "Thalia  View record" / "Jessa Talili · Dr. … · Nov 29, 2026".
        var nameRow = new HorizontalStackLayout
        {
            Spacing = 10,
            Children = { new Label { Text = first.PetName, FontFamily = "DMSansBold", FontSize = 14, TextColor = ThemeResources.Color("Navy"), VerticalOptions = LayoutOptions.Center } }
        };
        if (CanOpenRecord)
        {
            var link = new TextLink { Text = "View record", FontSize = 13, VerticalOptions = LayoutOptions.Center };
            link.Clicked += (s, e) => RecordRequested?.Invoke(this, first.RecordId);
            nameRow.Children.Add(link);
        }
        var title = new HorizontalStackLayout
        {
            Spacing = 10,
            VerticalOptions = LayoutOptions.Center,
            Children =
            {
                PetsPage.SpeciesAvatar(first.Species, 30),
                new VerticalStackLayout
                {
                    Spacing = 1,
                    VerticalOptions = LayoutOptions.Center,
                    Children =
                    {
                        nameRow,
                        new Label { Text = first.OwnerName + "  ·  " + first.VetDisplay + "  ·  " + first.RecordDate.ToString("MMM dd, yyyy"), FontSize = 13, TextColor = ThemeResources.Color("BodyText") }
                    }
                }
            }
        };
        grid.Add(title, 0, 0);

        var ready = rows.Where(p => p.CanDispense).ToList();
        if (_canDispense && rows.Count > 1)
        {
            var buttons = new HorizontalStackLayout { Spacing = 8, VerticalOptions = LayoutOptions.Center };
            if (ready.Count > 0)
                buttons.Children.Add(PharmacyKit.SmallButton(ready.Count == rows.Count ? "Dispense all" : "Dispense " + ready.Count + " ready", "package-check", false,
                    () => DispenseRequested?.Invoke(this, ready), "Dispense all for " + first.PetName));
            var markAll = new TextLink { Text = "Mark all as not dispensed", FontSize = 13.5, VerticalOptions = LayoutOptions.Center };
            markAll.Clicked += (s, e) => NotDispensedRequested?.Invoke(this, rows);
            buttons.Children.Add(markAll);
            grid.Add(buttons, 1, 0);
        }
        return PageKit.WithBottomLine(grid);
    }

    /// <summary>"18 min", "2 h 5 min", "3 days"; amber bold with a clock past Pharmacy.DispenseWarnMinutes.</summary>
    private View WaitingCell(PharmacyPrescription p)
    {
        if (p.WaitMinutes is not int minutes) return PageKit.Cell("—", muted: true);
        string text = PendingVisit.WaitText(minutes);
        bool late = minutes > WarnMinutes;
        var label = new Label
        {
            Text = text,
            FontFamily = late ? "DMSansBold" : "DMSans",
            FontSize = 14,
            TextColor = ThemeResources.Color(late ? "ConsultText" : "BodyText"),
            VerticalOptions = LayoutOptions.Center
        };
        if (!late) return label;
        var stack = new HorizontalStackLayout
        {
            Spacing = 5,
            VerticalOptions = LayoutOptions.Center,
            Children = { new LucideIcon { Icon = "clock", StrokeColor = ThemeResources.Color("ConsultText"), WidthRequest = 15, HeightRequest = 15, VerticalOptions = LayoutOptions.Center }, label }
        };
        ToolTipProperties.SetText(stack, "Waiting longer than " + WarnMinutes + " minutes");
        return stack;
    }

    private void AddDispenseRow(FlexTable table, PharmacyPrescription p)
    {
        var grid = table.NewRow(64);
        grid.Add(new HorizontalStackLayout
        {
            Spacing = 10,
            Children =
            {
                PharmacyKit.MedicineTile(false, 34),
                new VerticalStackLayout
                {
                    VerticalOptions = LayoutOptions.Center,
                    Children =
                    {
                        new Label { Text = p.MedicineName, FontFamily = "DMSansBold", FontSize = 14, TextColor = ThemeResources.Color("Navy"), LineBreakMode = LineBreakMode.TailTruncation, MaximumWidthRequest = 240, HorizontalOptions = LayoutOptions.Start },
                        new Label { Text = p.AsMedicine().PerUnitText, FontSize = 12.5, TextColor = ThemeResources.Color("Muted") }
                    }
                }
            }
        }, 0, 0);
        grid.Add(PageKit.Cell(p.QuantityText), 1, 0);
        var dosage = PageKit.Cell(p.Dosage ?? "—");
        dosage.LineBreakMode = LineBreakMode.TailTruncation;
        dosage.Margin = new Thickness(0, 0, 12, 0);
        grid.Add(dosage, 2, 0);
        var instructions = PageKit.Cell(p.Instructions ?? "—", muted: true);
        instructions.LineBreakMode = LineBreakMode.TailTruncation;
        instructions.Margin = new Thickness(0, 0, 12, 0);
        if (!string.IsNullOrEmpty(p.Instructions)) ToolTipProperties.SetText(instructions, p.Instructions);
        grid.Add(instructions, 3, 0);
        grid.Add(new Label
        {
            Text = p.IsExpired ? "Expired" : p.StockQty.ToString("N0") + " available",
            FontFamily = "DMSansBold",
            FontSize = 13.5,
            TextColor = ThemeResources.Color(p.CanDispense ? "Success" : "Danger"),
            VerticalOptions = LayoutOptions.Center
        }, 4, 0);
        grid.Add(WaitingCell(p), 5, 0);

        View action;
        if (!_canDispense) action = Badges.Pill("Waiting", "ConsultText", "WarningBox");
        else
        {
            View dispense = p.CanDispense
                ? PharmacyKit.SmallButton("Dispense", "package-check", true, () => DispenseRequested?.Invoke(this, new[] { p }), "Dispense " + p.MedicineName)
                : new VerticalStackLayout
                {
                    Spacing = 2,
                    VerticalOptions = LayoutOptions.Center,
                    Children =
                    {
                        PharmacyKit.DisabledButton("Dispense", "package-check"),
                        new Label { Text = p.IsExpired ? "Medicine expired" : "Not enough stock", FontSize = 12, FontFamily = "DMSansMedium", TextColor = ThemeResources.Color("Danger") }
                    }
                };
            // ⋮ → "Mark as not dispensed" (also for rows that can't be dispensed: out of stock, expired).
            Border menu = null;
            menu = PageKit.IconButton("ellipsis-vertical", "More for " + p.MedicineName, () => RowMenuRequested?.Invoke(this, (menu, p)));
            action = new HorizontalStackLayout { Spacing = 6, VerticalOptions = LayoutOptions.Center, Children = { dispense, menu } };
        }
        grid.Add(action, 6, 0);
        PageKit.AddRowHover(grid);
        table.AddRow(grid);
    }

    // History --------------------------------------------------------------------------------------

    public void ShowHistory(PagedResult<PharmacyPrescription> page)
    {
        _page = page;
        TableStack.Children.Clear();
        if (page.TotalCount == 0)
        {
            bool filtered = !string.IsNullOrWhiteSpace(CurrentSearch) || CurrentVetId != null || CurrentFrom != null || CurrentTo != null || CurrentStatus != null;
            ShowState(filtered ? PageKit.StateMessage("No prescriptions match your filters.")
                               : PageKit.EmptyState("package-check", "No history yet", "Dispensed and not dispensed prescriptions appear here."));
            return;
        }

        PagerRow.IsVisible = true;
        var table = new FlexTable(HistoryColumns);
        foreach (var p in page.Items) AddHistoryRow(table, p);
        TableScroll.IsVisible = false;
        TableState.Content = table;
        TableState.IsVisible = true;
        PagerLabel.Text = $"Showing {page.From}–{page.To} of {page.TotalCount} {(page.TotalCount == 1 ? "prescription" : "prescriptions")}";
        PrevButton.IsEnabled = page.HasPrevious;
        NextButton.IsEnabled = page.HasNext;
        Dispatcher.Dispatch(async () => await TableScroll.ScrollToAsync(0, 0, false));
    }

    private void AddHistoryRow(FlexTable table, PharmacyPrescription p)
    {
        var grid = table.NewRow(64);
        var date = new VerticalStackLayout
        {
            Spacing = 1,
            VerticalOptions = LayoutOptions.Center,
            Children =
            {
                new Label { Text = p.ResolvedAt?.ToString("MMM dd, yyyy") ?? "—", FontSize = 14, TextColor = ThemeResources.Color("Navy") },
                new Label { Text = p.ResolvedAt?.ToString("h:mm tt", System.Globalization.CultureInfo.InvariantCulture) ?? string.Empty, FontSize = 12.5, TextColor = ThemeResources.Color("Muted") }
            }
        };
        if (p.SyncStatus != SyncStatuses.Synced) date.Children.Add(Badges.Sync(p.SyncStatus));
        grid.Add(date, 0, 0);
        grid.Add(new HorizontalStackLayout
        {
            Spacing = 10,
            Children =
            {
                PetsPage.SpeciesAvatar(p.Species, 34),
                new Label { Text = p.PetName, FontFamily = "DMSansBold", FontSize = 14, TextColor = ThemeResources.Color("Navy"), VerticalOptions = LayoutOptions.Center, LineBreakMode = LineBreakMode.TailTruncation, MaximumWidthRequest = 150 }
            }
        }, 1, 0);
        grid.Add(Trimmed(PageKit.Cell(p.OwnerName)), 2, 0);
        grid.Add(Trimmed(PageKit.Cell(p.MedicineName)), 3, 0);
        grid.Add(PageKit.Cell(p.QuantityText), 4, 0);

        // Status: Dispensed mint; Not dispensed light gray with the reason under it in small gray text.
        var status = new VerticalStackLayout { Spacing = 3, VerticalOptions = LayoutOptions.Center, Children = { Badges.DispenseStatus(p.DispenseStatus, p.NotDispensedReason) } };
        if (p.IsNotDispensed && !string.IsNullOrEmpty(p.NotDispensedReason))
        {
            var reason = new Label { Text = p.NotDispensedReason, FontSize = 12, TextColor = ThemeResources.Color("Muted"), LineBreakMode = LineBreakMode.TailTruncation, MaximumWidthRequest = 140, HorizontalOptions = LayoutOptions.Start };
            ToolTipProperties.SetText(reason, p.NotDispensedReason);
            status.Children.Add(reason);
        }
        grid.Add(status, 5, 0);
        grid.Add(Trimmed(PageKit.Cell(p.ResolvedByName ?? "—")), 6, 0);
        if (_canDispense)
        {
            if (p.IsDispensed)
            {
                var link = new TextLink { Text = "Reprint label", FontSize = 13.5, VerticalOptions = LayoutOptions.Center };
                link.Clicked += (s, e) => ReprintRequested?.Invoke(this, p);
                grid.Add(link, 7, 0);
            }
            else if (p.IsNotDispensed && !p.HasBill)
            {
                // Rule 6: only until the visit's bill is created.
                var undo = new TextLink { Text = "Undo", FontSize = 13.5, VerticalOptions = LayoutOptions.Center };
                ToolTipProperties.SetText(undo, "Move it back to To dispense");
                undo.Clicked += (s, e) => UndoRequested?.Invoke(this, p);
                grid.Add(undo, 7, 0);
            }
        }
        PageKit.AddRowHover(grid);
        table.AddRow(grid, lastColumnIsActions: false);
    }

    /// <summary>Cuts a long cell with "…" and leaves a gap before the next column.</summary>
    private static Label Trimmed(Label label)
    {
        label.LineBreakMode = LineBreakMode.TailTruncation;
        label.Margin = new Thickness(0, 0, 12, 0);
        return label;
    }

    // Building blocks -----------------------------------------------------------------------------------

    private void AddTab(string text, int index, bool withCount)
    {
        var label = new Label { Text = text, FontSize = 15, VerticalOptions = LayoutOptions.Center };
        var count = new Border
        {
            IsVisible = false,
            Padding = new Thickness(7, 1),
            StrokeThickness = 0,
            StrokeShape = new RoundRectangle { CornerRadius = 10 },
            BackgroundColor = ThemeResources.Color("Orange"),
            VerticalOptions = LayoutOptions.Center,
            Content = new Label { FontFamily = "DMSansBold", FontSize = 11.5, TextColor = Colors.White }
        };
        var line = new BoxView { HeightRequest = 2, CornerRadius = 1, VerticalOptions = LayoutOptions.End };
        var content = new HorizontalStackLayout { Spacing = 8, VerticalOptions = LayoutOptions.Center, Children = { label } };
        if (withCount) content.Children.Add(count);
        var tab = new Grid { HeightRequest = 40, Children = { content, line } };
        var tap = new TapGestureRecognizer();
        tap.Tapped += (s, e) => SelectTab(index, raise: true);
        tab.GestureRecognizers.Add(tap);
        HandCursor.Apply(tab);
        _tabs.Add((label, line, count));
        TabsRow.Children.Add(tab);
    }

    private void SelectTab(int index, bool raise)
    {
        bool changed = CurrentTab != index;
        CurrentTab = index;
        for (int i = 0; i < _tabs.Count; i++)
        {
            bool active = i == index;
            _tabs[i].Label.FontFamily = active ? "DMSansBold" : "DMSansMedium";
            _tabs[i].Label.TextColor = ThemeResources.Color(active ? "Orange" : "BodyText");
            _tabs[i].Line.Color = active ? ThemeResources.Color("Orange") : Colors.Transparent;
        }
        StatusBox.IsVisible = index == 1;
        if (raise && changed) TabChanged?.Invoke(this, index);
    }

    private void ShowState(View content)
    {
        TableStack.Children.Clear();
        TableScroll.IsVisible = false;
        PagerRow.IsVisible = false;
        TableState.Content = content;
        TableState.IsVisible = true;
    }

    private void Raise() { if (!_silent) FiltersChanged?.Invoke(this, EventArgs.Empty); }

    private static void Fill(Picker picker, string all, IEnumerable<string> items)
    {
        picker.Items.Clear();
        picker.Items.Add(all);
        foreach (string item in items) picker.Items.Add(item);
        picker.SelectedIndex = 0;
    }

    private int SummaryColumns() => _width <= 0 || _width >= 980 ? 3 : 2;

    private IDispatcherTimer CreateSearchTimer()
    {
        var timer = Dispatcher.CreateTimer();
        timer.Interval = TimeSpan.FromMilliseconds(350);
        timer.IsRepeating = false;
        timer.Tick += (s, e) => Raise();
        return timer;
    }
}
