using System.Globalization;
using VetCare.Models;
using VetCare.Models.Entities;
using VetCare.Models.Repositories;
using VetCare.Views.Controls;
using VetCare.Views.SuperAdmin;

namespace VetCare.Views.Shared;

/// <summary>
/// Audit trail (Audit Trail module, section 9.A): summary cards, the All / Security / Critical tabs, filters and the
/// read-only events table. The Super Admin version shows platform events and has a Clinic filter and column.
/// </summary>
public sealed class AuditTrailPage : ContentView
{
    public const int AllTab = 0;
    public const int SecurityTab = 1;
    public const int CriticalTab = 2;

    private readonly bool _platform;
    private readonly Grid _summary = new();
    private readonly TabStrip _tabs;
    private readonly ContentView _body = new();
    private readonly DateBox _from, _to;
    private readonly PickerField _user, _module, _action, _severity, _clinic;
    private readonly Entry _search;
    private readonly Border _exportButton;
    private CancellationTokenSource _searchDelay;
    private bool _quiet;

    public AuditTrailPage(bool platform)
    {
        _platform = platform;

        var header = new Grid { ColumnSpacing = 16, ColumnDefinitions = { new ColumnDefinition(GridLength.Star), new ColumnDefinition(GridLength.Auto) } };
        header.Add(new PageHeader
        {
            Icon = "scroll-text",
            Title = "Audit trail",
            Subtitle = platform ? "A read-only record of platform activity." : "A read-only record of who did what, and when."
        }, 0, 0);
        _exportButton = (Border)PharmacyKit.SmallButton("Export", "download", false, () => ExportRequested?.Invoke(this, _exportButton), "Export the filtered events");
        _exportButton.VerticalOptions = LayoutOptions.Center;
        header.Add(_exportButton, 1, 0);

        _tabs = new TabStrip().Add("All activity").Add("Security events").Add("Critical only", ("DangerSoft", "Danger"));
        _tabs.TabChanged += (s, i) => TabChanged?.Invoke(this, i);

        // Filters ------------------------------------------------------------------------------------------------------
        _from = new DateBox { Placeholder = "From", WidthRequest = 160, MaximumDate = DateTime.Today, Date = DateTime.Today.AddDays(-6) };
        _to = new DateBox { Placeholder = "To", WidthRequest = 160, MaximumDate = DateTime.Today, Date = DateTime.Today };
        _from.DateChanged += (s, e) => Changed();
        _to.DateChanged += (s, e) => Changed();
        _user = Picker("user", "User", 200, ("All users", null));
        var modules = platform ? AuditModules.PlatformModules : AuditModules.ClinicModules;
        _module = Picker("module", "Module", 180, new (string, object)[] { ("All modules", null) }.Concat(modules.Select(m => (AuditModules.Label(m), (object)m))).ToArray());
        _action = Picker("action", "Action", 170, new (string, object)[] { ("All actions", null) }.Concat(AuditActions.All.Select(a => (AuditActions.Label(a), (object)a))).ToArray());
        _severity = Picker("severity", "Severity", 150, new (string, object)[] { ("All severity", null) }.Concat(AuditSeverity.All.Select(s => (s, (object)s))).ToArray());
        _clinic = Picker("clinic", "Clinic", 200, ("All clinics", null));

        (Border searchBox, _search) = PharmacyKit.TextInput("Search summary or record name", maxLength: 100);
        _search.TextChanged += async (s, e) => await DelayedAsync();
        var clear = new TextLink { Text = "Clear filters", FontSize = 13.5, TextColor = ThemeResources.Color("BodyText"), VerticalOptions = LayoutOptions.End, Margin = new Thickness(0, 0, 0, 18) };
        clear.Clicked += (s, e) => ClearFilters();

        var wrap = new WrapLayout();
        foreach (var (label, view) in new (string, View)[] { ("From", _from), ("To", _to) })
            wrap.Children.Add(new VerticalStackLayout { Margin = new Thickness(0, 0, 12, 8), Children = { PharmacyKit.FieldLabel(label), view } });
        if (platform) wrap.Children.Add(_clinic);
        wrap.Children.Add(_user);
        wrap.Children.Add(_module);
        wrap.Children.Add(_action);
        wrap.Children.Add(_severity);
        wrap.Children.Add(clear);
        var filters = ClinicsPage.Card(new VerticalStackLayout
        {
            Spacing = 12,
            Children = { new VerticalStackLayout { Children = { PharmacyKit.FieldLabel("Search"), searchBox } }, wrap }
        }, new Thickness(20, 16, 8, 8));

        var page = DashboardKit.Page(header, _summary, _tabs, filters, _body);
        ScrollFocus.DontScrollOnFocus(page);   // the search box would pull the page down when the window focuses it
        Content = page;
        ShowSummary(null);
        ShowLoading();
    }

    public event EventHandler FiltersChanged;
    public event EventHandler<int> TabChanged;
    public event EventHandler<int> PageRequested;
    public event EventHandler<AuditEntry> EntrySelected;
    public event EventHandler<View> ExportRequested;

    public int CurrentTab => _tabs.Current;

    public AuditQuery ReadQuery(int page)
    {
        var from = _from.Date ?? DateTime.Today.AddDays(-6);
        var to = _to.Date ?? DateTime.Today;
        if (to < from) (from, to) = (to, from);
        return new AuditQuery
        {
            From = from,
            To = to,
            UserId = _user.SelectedValue as int?,
            ClinicId = _platform ? _clinic.SelectedValue as int? : null,
            Module = _module.SelectedValue as string,
            Action = _action.SelectedValue as string,
            Severity = _severity.SelectedValue as string,
            Search = string.IsNullOrWhiteSpace(_search.Text) ? null : _search.Text.Trim(),
            Tab = CurrentTab switch { SecurityTab => "security", CriticalTab => "critical", _ => "all" },
            Page = page
        };
    }

    /// <summary>"View activity" (one user, last 30 days) and the bell (Critical only); no reload.</summary>
    public void Preset(int? userId = null, int? tab = null, int days = 7)
    {
        _quiet = true;
        _from.Date = DateTime.Today.AddDays(-(days - 1));
        _to.Date = DateTime.Today;
        if (userId != null) _user.Select(userId);
        if (tab != null) _tabs.Select(tab.Value, raise: false);
        _quiet = false;
    }

    public void SetPickers(IReadOnlyList<(int Id, string Name)> users, IReadOnlyList<Clinic> clinics, (int Id, string Name)? keepUser = null)
    {
        _quiet = true;
        object user = keepUser?.Id ?? _user.SelectedValue, clinic = _clinic.SelectedValue;
        var list = users.ToList();
        if (keepUser is var (id, name) && list.All(u => u.Id != id)) list.Insert(0, (id, name));
        _user.SetItems(new (string, object)[] { ("All users", null) }.Concat(list.Select(u => (u.Name, (object)u.Id))), user);
        if (_user.SelectedValue == null) _user.Select(null);
        _clinic.SetItems(new (string, object)[] { ("All clinics", null) }.Concat(clinics.Select(c => (c.ClinicName, (object)c.ClinicId))), clinic);
        if (_clinic.SelectedValue == null) _clinic.Select(null);
        _quiet = false;
    }

    public void ShowSummary(AuditSummary s)
    {
        string N(int? v) => s == null ? "–" : v.ToString();
        var cards = new List<View>
        {
            DashboardKit.StatCard("activity", "Cyan", "Navy", N(s?.EventsToday), "Events today", onTap: () => QuickRange(1, AllTab)),
            DashboardKit.StatCard("triangle-alert", "DangerSoft", "Danger", N(s?.CriticalWeek), "Critical events, last 7 days", onTap: () => QuickRange(7, CriticalTab)),
            DashboardKit.StatCard("shield-alert", "WarningSoft", "Warning", N(s?.FailedLoginsWeek), "Failed logins, last 7 days", onTap: () => QuickRange(7, SecurityTab)),
            MostActiveCard(s)
        };
        _summary.Children.Clear();
        _summary.Children.Add(DashboardKit.StatGrid(cards, 4));
        _tabs.SetCount(CriticalTab, s?.CriticalWeek ?? 0);
    }

    private static View MostActiveCard(AuditSummary s)
    {
        string name = s == null ? "–" : ShortName(s.MostActiveUser) ?? "No one yet";
        var card = DashboardKit.StatCard("user", "Mint", "Success", name,
            s?.MostActiveUser == null ? "Most active user today" : "Most active user · " + s.MostActiveCount + (s.MostActiveCount == 1 ? " action today" : " actions today"));
        return card;
    }

    /// <summary>"Pricicive V." when the full name would not fit the card.</summary>
    private static string ShortName(string name)
    {
        if (name == null || name.Length <= 13) return name;
        var parts = name.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return parts.Length < 2 ? name : parts[0] + " " + parts[^1][0] + ".";
    }

    private void QuickRange(int days, int tab)
    {
        Preset(tab: tab, days: days);
        TabChanged?.Invoke(this, tab);
    }

    public void ShowLoading() => _body.Content = ClinicsPage.Card(PageKit.StateMessage("Loading…"), new Thickness(0));

    public void ShowError(string message) => _body.Content = ClinicsPage.Card(PageKit.StateMessage(message, "circle-alert", "DangerSoft"), new Thickness(0));

    public void ShowNoAccess() => Content = new VerticalStackLayout
    {
        Padding = new Thickness(40),
        Children = { PageKit.EmptyState("lock", "You don't have access", "The audit trail is for the clinic Administrator and the Super Admin.") }
    };

    // Table ------------------------------------------------------------------------------------------------------

    public void ShowEntries(PagedResult<AuditEntry> page, int retentionDays)
    {
        var columns = new List<FlexColumn> { new("Date & time", 112), new("User", 128, true) };
        if (_platform) columns.Add(new FlexColumn("Clinic", 130, true));
        columns.AddRange(new FlexColumn[] { new("Module", 100), new("Action", 114), new("Record", 108, true), new("Summary", 190, true), new("Severity", 104), new("Device", 92) });
        var table = new FlexTable(columns.ToArray());

        if (page.TotalCount == 0)
            table.AddMessage(PageKit.EmptyState("scroll-text", "No activity found", "Try a different date range or clear the filters."));

        bool security = CurrentTab == SecurityTab;
        foreach (var e in page.Items)
        {
            int col = 0;
            bool critical = e.Severity == AuditSeverity.Critical;
            var row = table.NewRow(68);
            if (security && e.Action == AuditActions.LoginFailed) row.BackgroundColor = Color.FromArgb("#FFF8EB");
            else if (security && e.Action == AuditActions.Locked) row.BackgroundColor = Color.FromArgb("#FFF1F0");

            row.Add(TwoLines(e.OccurredAt.ToString("MMM d, yyyy", CultureInfo.InvariantCulture),
                e.OccurredAt.ToString("h:mm tt", CultureInfo.InvariantCulture) + (e.SyncedLater ? " · synced later" : ""), bold: false), col++, 0);
            row.Add(TwoLines(e.UserName ?? "Unknown", e.RoleName ?? (e.UserId == null ? "Not signed in" : null)), col++, 0);
            if (_platform) row.Add(PageKit.Cell(e.ClinicName ?? "Platform", muted: e.ClinicName == null), col++, 0);
            row.Add(PageKit.Cell(AuditModules.Label(e.Module)), col++, 0);
            row.Add(Badges.AuditAction(e.Action), col++, 0);
            row.Add(e.EntityLabel == null && e.EntityId == null ? PageKit.Cell("—", muted: true)
                : TwoLines(e.EntityLabel ?? e.EntityType, e.EntityId == null ? null : "#" + e.EntityId, bold: false), col++, 0);
            var summary = new Label { Text = e.Summary, FontSize = 13.5, TextColor = ThemeResources.Color("Navy"), LineBreakMode = LineBreakMode.TailTruncation, MaxLines = 2, VerticalOptions = LayoutOptions.Center, Margin = new Thickness(0, 0, 14, 0) };
            ToolTipProperties.SetText(summary, e.Summary);
            row.Add(summary, col++, 0);
            row.Add(Badges.AuditSeverity(e.Severity), col++, 0);
            var device = PageKit.Cell(e.DeviceName ?? "—", muted: true);
            device.FontSize = 12.5;
            row.Add(device, col, 0);

            if (critical)
            {
                // 3px red bar on the left edge (inside the row's side padding).
                var bar = new BoxView { WidthRequest = 3, Color = ThemeResources.Color("Danger"), HorizontalOptions = LayoutOptions.Start, Margin = new Thickness(-20, 0, 0, 0) };
                row.Add(bar, 0, 0);
            }
            var entry = e;
            table.AddRow(row, () => EntrySelected?.Invoke(this, entry), lastColumnIsActions: false);
        }

        var pager = new Grid { Padding = new Thickness(20, 12), ColumnSpacing = 6, ColumnDefinitions = { new ColumnDefinition(GridLength.Star), new ColumnDefinition(GridLength.Auto), new ColumnDefinition(GridLength.Auto) } };
        int pages = Math.Max(1, (page.TotalCount + page.PageSize - 1) / page.PageSize);
        string retention = "Entries older than " + retentionDays + " days are removed automatically (Critical: " + retentionDays * 2 + " days).";
        pager.Add(new Label
        {
            Text = page.TotalCount == 0 ? retention : $"Showing {page.From}–{page.To} of {page.TotalCount:N0} events · {retention}",
            FontSize = 13.5,
            TextColor = ThemeResources.Color("BodyText"),
            VerticalOptions = LayoutOptions.Center,
            LineBreakMode = LineBreakMode.WordWrap
        }, 0, 0);
        if (pages > 1)
        {
            var prev = PageKit.IconButton("chevron-left", "Previous page", () => { if (page.Page > 1) PageRequested?.Invoke(this, page.Page - 1); });
            var next = PageKit.IconButton("chevron-right", "Next page", () => { if (page.Page < pages) PageRequested?.Invoke(this, page.Page + 1); });
            prev.Opacity = page.Page > 1 ? 1 : 0.4;
            next.Opacity = page.Page < pages ? 1 : 0.4;
            pager.Add(prev, 1, 0);
            pager.Add(next, 2, 0);
        }
        _body.Content = ClinicsPage.Card(new VerticalStackLayout { Children = { table, pager } }, new Thickness(0));
    }

    private static View TwoLines(string first, string second, bool bold = true)
    {
        var stack = new VerticalStackLayout { VerticalOptions = LayoutOptions.Center, Margin = new Thickness(0, 0, 12, 0) };
        stack.Children.Add(new Label { Text = first ?? "—", FontFamily = bold ? "DMSansBold" : "DMSansRegular", FontSize = 14, TextColor = ThemeResources.Color("Navy"), LineBreakMode = LineBreakMode.TailTruncation, MaxLines = 1 });
        if (!string.IsNullOrEmpty(second))
            stack.Children.Add(new Label { Text = second, FontSize = 12.5, TextColor = ThemeResources.Color("Muted"), LineBreakMode = LineBreakMode.TailTruncation, MaxLines = 1 });
        return stack;
    }

    // Filters ------------------------------------------------------------------------------------------------------

    private void ClearFilters()
    {
        _quiet = true;
        _from.Date = DateTime.Today.AddDays(-6);
        _to.Date = DateTime.Today;
        foreach (var p in new[] { _user, _module, _action, _severity, _clinic }) p.Select(null);
        _search.Text = string.Empty;
        _quiet = false;
        FiltersChanged?.Invoke(this, EventArgs.Empty);
    }

    private void Changed()
    {
        if (!_quiet) FiltersChanged?.Invoke(this, EventArgs.Empty);
    }

    private PickerField Picker(string field, string label, double width, params (string Text, object Value)[] items)
    {
        var picker = new PickerField(field, label) { WidthRequest = width, Margin = new Thickness(0, 0, 12, 8) };
        picker.SetItems(items, null);
        picker.Select(null);
        picker.SelectionChanged += (s, e) => Changed();
        return picker;
    }

    private async Task DelayedAsync()
    {
        if (_quiet) return;
        _searchDelay?.Cancel();
        var cts = _searchDelay = new CancellationTokenSource();
        try { await Task.Delay(300, cts.Token); }
        catch (TaskCanceledException) { return; }
        FiltersChanged?.Invoke(this, EventArgs.Empty);
    }
}
