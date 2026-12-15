using System.Globalization;
using VetCare.Helpers;
using VetCare.Models;
using VetCare.Models.Entities;
using VetCare.Views.Controls;
using VetCare.Views.Shared;
using VetCare.Views.SuperAdmin;

namespace VetCare.Views.Staff;

/// <summary>
/// Follow-ups (CRM features, section 3.A): who to contact today and why. Summary cards, the All / Vaccines /
/// Reminders / Missed / Unpaid / Not seen tabs, search, species and "Hide contacted", and the list with Log contact
/// and Book. The Administrator version is view only (no action buttons).
/// </summary>
public sealed class FollowUpsPage : ContentView
{
    public const int PageSize = 10;

    private static readonly FollowUpTab[] TabOrder =
        { FollowUpTab.All, FollowUpTab.Vaccines, FollowUpTab.Reminders, FollowUpTab.Missed, FollowUpTab.Unpaid, FollowUpTab.NotSeen };

    private readonly bool _canLog;
    private readonly Grid _summary = new();
    private readonly TabStrip _tabs;
    private readonly Entry _search;
    private readonly PickerField _species;
    private readonly ToggleSwitch _hideContacted;
    private readonly ContentView _body = new();
    private readonly Label _updated;
    private CancellationTokenSource _searchDelay;

    public FollowUpsPage(bool canLog)
    {
        _canLog = canLog;

        _updated = new Label { FontSize = 13, TextColor = ThemeResources.Color("Muted"), VerticalOptions = LayoutOptions.Center };
        var print = PharmacyKit.SmallButton("Print tomorrow's reminders", "printer", false, () => PrintTomorrowRequested?.Invoke(this, EventArgs.Empty), "Print tomorrow's reminders");
        var header = new Grid { ColumnSpacing = 16, ColumnDefinitions = { new ColumnDefinition(GridLength.Star), new ColumnDefinition(GridLength.Auto) } };
        header.Add(new PageHeader { Icon = "phone-call", Title = "Follow-ups", Subtitle = "Who to contact today, and why." }, 0, 0);
        header.Add(new VerticalStackLayout { Spacing = 6, VerticalOptions = LayoutOptions.Center, Children = { print, _updated } }, 1, 0);
        _updated.HorizontalOptions = LayoutOptions.End;

        _tabs = new TabStrip();
        foreach (var tab in TabOrder) _tabs.Add(TabText(tab), ("NeutralSoft", "BodyText"));
        _tabs.TabChanged += (s, i) => TabChanged?.Invoke(this, i);

        (Border searchBox, _search) = PharmacyKit.TextInput("Search owner, pet, or contact no.", maxLength: 60);
        _search.TextChanged += async (s, e) => await DelayedAsync();
        _species = new PickerField("species", "Species") { WidthRequest = 190, Margin = new Thickness(0, 0, 16, 8) };
        _species.SetItems(new (string, object)[] { ("All species", null) }.Concat(PetSpecies.All.Select(x => (x, (object)x))), null);
        _species.Select(null);
        _species.SelectionChanged += (s, e) => FiltersChanged?.Invoke(this, EventArgs.Empty);
        _hideContacted = new ToggleSwitch("Hide contacted", true) { VerticalOptions = LayoutOptions.End, Margin = new Thickness(0, 0, 0, 18) };
        _hideContacted.Toggled += (s, on) => FiltersChanged?.Invoke(this, EventArgs.Empty);
        ToolTipProperties.SetText(_hideContacted, "Rows contacted in the last few days are hidden (System settings → Follow-ups)");

        var wrap = new WrapLayout { Children = { _species, _hideContacted } };
        var toolbar = ClinicsPage.Card(new VerticalStackLayout
        {
            Spacing = 12,
            Children = { new VerticalStackLayout { Children = { PharmacyKit.FieldLabel("Search"), searchBox } }, wrap }
        }, new Thickness(20, 16, 8, 8));

        var page = DashboardKit.Page(header, _summary, _tabs, toolbar, _body);
        ScrollFocus.DontScrollOnFocus(page);
        Content = page;
        ShowSummary(null);
        ShowLoading();
    }

    public event EventHandler FiltersChanged;
    public event EventHandler<int> TabChanged;
    public event EventHandler<int> PageRequested;
    public event EventHandler<FollowUpItem> LogRequested;
    public event EventHandler<FollowUpItem> BookRequested;
    public event EventHandler<(View Anchor, FollowUpItem Item)> MenuRequested;
    public event EventHandler<FollowUpItem> OwnerSelected;
    public event EventHandler PrintTomorrowRequested;

    public FollowUpTab CurrentTab => TabOrder[Math.Max(0, _tabs.Current)];
    public string SearchText => string.IsNullOrWhiteSpace(_search.Text) ? null : _search.Text.Trim();
    public string Species => _species.SelectedValue as string;
    public bool HideContacted => _hideContacted.IsOn;

    public void OpenTab(FollowUpTab tab) => _tabs.Select(Array.IndexOf(TabOrder, tab), raise: true);

    private static string TabText(FollowUpTab tab) => tab switch
    {
        FollowUpTab.Vaccines => "Vaccines",
        FollowUpTab.Reminders => "Reminders (tomorrow)",
        FollowUpTab.Missed => "Missed",
        FollowUpTab.Unpaid => "Unpaid",
        FollowUpTab.NotSeen => "Not seen",
        _ => "All"
    };

    public void ShowUpdated(DateTime when) => _updated.Text = "Updated " + when.ToString("h:mm tt", CultureInfo.InvariantCulture);

    public void ShowSummary(FollowUpSummary s)
    {
        string N(int? v) => s == null ? "–" : v.ToString();
        var cards = new List<View>
        {
            DashboardKit.StatCard("phone-call", "Cyan", "Navy", N(s?.ToContact), "To contact today", onTap: () => OpenTab(FollowUpTab.All)),
            DashboardKit.StatCard("syringe", "Mint", "CompletedText", N(s?.Vaccines), "Vaccines due or overdue", onTap: () => OpenTab(FollowUpTab.Vaccines)),
            DashboardKit.StatCard("calendar-x", "OrangeSoft", "Orange", N(s?.Missed), "Missed appointments", onTap: () => OpenTab(FollowUpTab.Missed)),
            DashboardKit.StatCard("receipt", "WarningSoft", "Warning", N(s?.Unpaid), "Unpaid balances", onTap: () => OpenTab(FollowUpTab.Unpaid))
        };
        _summary.Children.Clear();
        _summary.Children.Add(DashboardKit.StatGrid(cards, 4));
        if (s == null) return;
        int[] counts = { s.ToContact, s.Vaccines, s.Reminders, s.Missed, s.Unpaid, s.NotSeen };
        for (int i = 0; i < counts.Length; i++) _tabs.SetCount(i, counts[i]);
    }

    public void ShowLoading() => _body.Content = ClinicsPage.Card(PageKit.StateMessage("Loading…"), new Thickness(0));

    public void ShowError(string message) => _body.Content = ClinicsPage.Card(PageKit.StateMessage(message, "circle-alert", "DangerSoft"), new Thickness(0));

    // Table ----------------------------------------------------------------------------------------------------

    public void ShowItems(IReadOnlyList<FollowUpItem> all, int page, bool filtered)
    {
        // The contact no. sits under the owner's name (with its copy button) so the actions fit at the normal window size.
        var columns = new List<FlexColumn>
        {
            new("Reason", 92), new("Owner · contact no.", 165, true), new("Pet", 105, true),
            new("Details", 165, true), new("Last contacted", 125)
        };
        if (_canLog) columns.Add(new FlexColumn("", 196));
        var table = new FlexTable(columns.ToArray());

        if (all.Count == 0)
        {
            table.AddMessage(filtered
                ? PageKit.StateMessage("No follow-ups match your search.")
                : PageKit.EmptyState("phone-call", "All caught up!", "No one needs a follow-up right now."));
        }
        int pages = Math.Max(1, (all.Count + PageSize - 1) / PageSize);
        page = Math.Clamp(page, 1, pages);
        var items = all.Skip((page - 1) * PageSize).Take(PageSize).ToList();
        foreach (var item in items)
        {
            int col = 0;
            var row = table.NewRow(66);
            var (bg, fg) = ContactReasons.ColorsFor(item.Reason);
            row.Add(Badges.Pill(ContactReasons.Label(item.Reason), fg, bg), col++, 0);

            var owner = new VerticalStackLayout { VerticalOptions = LayoutOptions.Center, Margin = new Thickness(0, 0, 12, 0) };
            owner.Children.Add(new Label
            {
                Text = item.OwnerName + (item.IsGuest ? " (guest)" : string.Empty),
                FontFamily = "DMSansBold",
                FontSize = 14,
                TextColor = ThemeResources.Color("Navy"),
                LineBreakMode = LineBreakMode.TailTruncation,
                MaxLines = 1
            });
            var copy = PageKit.IconButton("copy", "Copy contact number", async () => await Clipboard.Default.SetTextAsync(item.ContactNo));
            copy.WidthRequest = copy.HeightRequest = 24;
            owner.Children.Add(new HorizontalStackLayout
            {
                Spacing = 2,
                Children = { new Label { Text = Validator.FormatPhMobile(item.ContactNo), FontSize = 13, TextColor = ThemeResources.Color("BodyText"), VerticalOptions = LayoutOptions.Center }, copy }
            });
            row.Add(owner, col++, 0);

            var pet = new HorizontalStackLayout { Spacing = 8, VerticalOptions = LayoutOptions.Center, Margin = new Thickness(0, 0, 12, 0) };
            if (!string.IsNullOrEmpty(item.Species)) pet.Children.Add(PetsPage.SpeciesAvatar(item.Species, 28));
            pet.Children.Add(new Label { Text = item.PetName ?? "—", FontSize = 14, TextColor = ThemeResources.Color("Navy"), VerticalOptions = LayoutOptions.Center, LineBreakMode = LineBreakMode.TailTruncation });
            row.Add(pet, col++, 0);

            var details = new Label { FontSize = 13.5, TextColor = ThemeResources.Color("BodyText"), VerticalOptions = LayoutOptions.Center, LineBreakMode = LineBreakMode.WordWrap, MaxLines = 2, Margin = new Thickness(0, 0, 12, 0) };
            details.FormattedText = new FormattedString
            {
                Spans =
                {
                    new Span { Text = item.Details ?? string.Empty },
                    new Span { Text = item.DetailsStrong ?? string.Empty, FontFamily = "DMSansBold", TextColor = ThemeResources.Color(item.Urgent ? "Danger" : "Navy") }
                }
            };
            row.Add(details, col++, 0);
            row.Add(LastContacted(item), col++, 0);

            if (_canLog)
            {
                var actions = new HorizontalStackLayout { Spacing = 6, VerticalOptions = LayoutOptions.Center };
                actions.Children.Add(PharmacyKit.SmallButton("Log contact", "phone", true, () => LogRequested?.Invoke(this, item), "Log contact with " + item.OwnerName));
                var book = PageKit.IconButton("calendar-plus", "Book appointment", () => BookRequested?.Invoke(this, item));
                ToolTipProperties.SetText(book, "Book appointment");
                actions.Children.Add(book);
                if (item.Reason == ContactReasons.VaccineDue)
                {
                    Border more = null;
                    more = PageKit.IconButton("ellipsis-vertical", "More", () => MenuRequested?.Invoke(this, (more, item)));
                    actions.Children.Add(more);
                }
                row.Add(actions, col, 0);
            }
            var selected = item;
            table.AddRow(row, item.OwnerId != null ? () => OwnerSelected?.Invoke(this, selected) : null, lastColumnIsActions: _canLog);
        }

        var pager = new Grid { Padding = new Thickness(20, 12), ColumnSpacing = 6, ColumnDefinitions = { new ColumnDefinition(GridLength.Star), new ColumnDefinition(GridLength.Auto), new ColumnDefinition(GridLength.Auto) } };
        int from = all.Count == 0 ? 0 : (page - 1) * PageSize + 1, to = Math.Min(all.Count, page * PageSize);
        pager.Add(new Label
        {
            Text = all.Count == 0 ? "Only care reminders, missed visits and balances. No marketing messages." : $"Showing {from}–{to} of {all.Count}",
            FontSize = 13.5,
            TextColor = ThemeResources.Color("BodyText"),
            VerticalOptions = LayoutOptions.Center
        }, 0, 0);
        if (pages > 1)
        {
            var prev = PageKit.IconButton("chevron-left", "Previous page", () => { if (page > 1) PageRequested?.Invoke(this, page - 1); });
            var next = PageKit.IconButton("chevron-right", "Next page", () => { if (page < pages) PageRequested?.Invoke(this, page + 1); });
            prev.Opacity = page > 1 ? 1 : 0.4;
            next.Opacity = page < pages ? 1 : 0.4;
            pager.Add(prev, 1, 0);
            pager.Add(next, 2, 0);
        }
        _body.Content = ClinicsPage.Card(new VerticalStackLayout { Children = { table, pager } }, new Thickness(0));
    }

    /// <summary>"Nov 25" plus an outcome chip, or a gray "Never".</summary>
    private static View LastContacted(FollowUpItem item)
    {
        if (item.LastContactedAt == null) return PageKit.Cell("Never", muted: true);
        var (bg, fg) = ContactOutcomes.ColorsFor(item.LastOutcome);
        var chip = Badges.Pill(item.LastOutcome, fg, bg);
        if (chip is Border b && b.Content is Label l) { l.FontSize = 11; b.Padding = new Thickness(7, 1); }
        return new VerticalStackLayout
        {
            Spacing = 3,
            VerticalOptions = LayoutOptions.Center,
            Children = { new Label { Text = item.LastContactedAt.Value.ToString("MMM dd", CultureInfo.InvariantCulture), FontSize = 13.5, TextColor = ThemeResources.Color("Navy") }, chip }
        };
    }

    private async Task DelayedAsync()
    {
        _searchDelay?.Cancel();
        var cts = _searchDelay = new CancellationTokenSource();
        try { await Task.Delay(300, cts.Token); }
        catch (TaskCanceledException) { return; }
        FiltersChanged?.Invoke(this, EventArgs.Empty);
    }
}
