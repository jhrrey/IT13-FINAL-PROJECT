using System.Globalization;
using Microsoft.Maui.Controls.Shapes;
using VetCare.Models;
using VetCare.Models.Entities;
using VetCare.Models.Repositories;
using VetCare.Views.Controls;
using VetCare.Views.Shared;

namespace VetCare.Views.Staff;

/// <summary>Everything the owner profile shows, gathered by the controller.</summary>
public sealed class OwnerProfile
{
    public Owner Owner { get; init; }
    public OwnerStats Stats { get; init; }
    public IReadOnlyList<OwnerPet> Pets { get; init; } = Array.Empty<OwnerPet>();
    public IReadOnlyList<OwnerAppointment> Appointments { get; init; } = Array.Empty<OwnerAppointment>();
    public IReadOnlyList<OwnerBill> Bills { get; init; } = Array.Empty<OwnerBill>();

    /// <summary>False until the Billing module exists (changes the empty-state wording).</summary>
    public bool LinksAvailable { get; init; }

    /// <summary>True: the Appointments module exists.</summary>
    public bool AppointmentsAvailable { get; init; }

    /// <summary>True: the Pets module exists, so the Pets tab shows real pets.</summary>
    public bool PetsAvailable { get; init; }

    /// <summary>Cashier/Staff: true. Administrator (view only): false.</summary>
    public bool CanEdit { get; init; }

    // CRM features ------------------------------------------------------------------------------------------------

    /// <summary>The Owner history summary card.</summary>
    public OwnerHistory History { get; init; }

    /// <summary>Past visits, newest first (Visit timeline tab).</summary>
    public IReadOnlyList<OwnerVisit> Visits { get; init; } = Array.Empty<OwnerVisit>();

    /// <summary>Contact logs, newest first (Contact history tab).</summary>
    public IReadOnlyList<ContactLog> Contacts { get; init; } = Array.Empty<ContactLog>();

    /// <summary>Rule 8: money values (summary blocks, Billing history) for Cashier/Staff and the Administrator, not Veterinarians.</summary>
    public bool ShowMoney { get; init; } = true;

    /// <summary>The Contact history tab (Cashier/Staff and the Administrator).</summary>
    public bool ShowContacts { get; init; } = true;

    /// <summary>"Log contact" on the Contact history tab (Cashier/Staff).</summary>
    public bool CanLogContact { get; init; }
}

/// <summary>The owner profile page: header, quick stats, and Pets / Appointments / Billing history tabs.</summary>
public partial class OwnerDetailsPage : ContentView
{

    private const string PetsKey = "pets", TimelineKey = "timeline", AppointmentsKey = "appointments", BillingKey = "billing", ContactsKey = "contacts";

    private readonly List<(string Key, Label Label, BoxView Line)> _tabs = new();
    private OwnerProfile _profile;
    private string _activeTab = PetsKey;
    private bool _wide = true;

    public OwnerDetailsPage()
    {
        InitializeComponent();

        BackText.Clicked += (s, e) => BackRequested?.Invoke(this, EventArgs.Empty);
        var backTap = new TapGestureRecognizer();
        backTap.Tapped += (s, e) => BackRequested?.Invoke(this, EventArgs.Empty);
        BackLink.GestureRecognizers.Add(backTap);

        EditButton.Clicked += (s, e) => EditRequested?.Invoke(this, EventArgs.Empty);
        AddPetButton.Clicked += (s, e) => AddPetRequested?.Invoke(this, EventArgs.Empty);
        BookButton.Clicked += (s, e) => BookRequested?.Invoke(this, EventArgs.Empty);

        SizeChanged += (s, e) => ApplyWidth(Width);
    }

    public event EventHandler BackRequested;
    public event EventHandler EditRequested;
    public event EventHandler AddPetRequested;
    public event EventHandler BookRequested;

    /// <summary>A pet card was clicked (argument: the PetID).</summary>
    public event EventHandler<int> PetSelected;

    /// <summary>"View receipt" on a bill (argument: BillID); only shown when someone handles it.</summary>
    public event EventHandler<int> BillRequested;

    /// <summary>"Log contact" on the Contact history tab.</summary>
    public event EventHandler LogContactRequested;

    /// <summary>Opens a tab after the page is shown (e.g. Contact history after logging a contact).</summary>
    public void OpenContactHistory() { if (_tabs.Any(t => t.Key == ContactsKey)) SelectTab(ContactsKey); }

    public void Show(OwnerProfile profile)
    {
        _profile = profile;
        var owner = profile.Owner;

        AvatarLabel.Text = owner.Initials;
        NameLabel.Text = owner.FullName;
        SyncHost.Content = OwnersPage.SyncBadge(owner);

        InfoRows.Children.Clear();
        InfoRows.Children.Add(InfoRow("phone", owner.ContactDisplay));
        if (!string.IsNullOrWhiteSpace(owner.Email)) InfoRows.Children.Add(InfoRow("mail", owner.Email));
        if (!string.IsNullOrWhiteSpace(owner.Address)) InfoRows.Children.Add(InfoRow("map-pin", owner.Address));
        InfoRows.Children.Add(InfoRow("calendar", "Registered " + owner.DateRegistered.ToString("MMM d, yyyy")));

        ButtonsRow.IsVisible = profile.CanEdit;

        SummaryHost.Content = profile.History == null ? null : new OwnerSummaryCard(profile.History, profile.ShowMoney);

        // Tabs: Pets, Visit timeline, Appointments, Billing history (money), Contact history (Staff and Administrator).
        _tabs.Clear();
        TabsRow.Children.Clear();
        AddTab("Pets", PetsKey);
        AddTab("Visit timeline", TimelineKey);
        AddTab("Appointments", AppointmentsKey);
        if (profile.ShowMoney) AddTab("Billing history", BillingKey);
        if (profile.ShowContacts) AddTab("Contact history", ContactsKey);
        SelectTab(_tabs.Any(t => t.Key == _activeTab) ? _activeTab : PetsKey);
    }

    // Header and stats ----------------------------------------------------------------------

    private static View InfoRow(string icon, string text) => new HorizontalStackLayout
    {
        Spacing = 8,
        Children =
        {
            new LucideIcon { Icon = icon, StrokeColor = ThemeResources.Color("Muted"), WidthRequest = 16, HeightRequest = 16, VerticalOptions = LayoutOptions.Center },
            new Label { Text = text, FontSize = 14, TextColor = ThemeResources.Color("BodyText"), VerticalOptions = LayoutOptions.Center, LineBreakMode = LineBreakMode.TailTruncation, MaximumWidthRequest = 520 }
        }
    };

    private static string Money(decimal amount) => Helpers.CurrencyHelper.Peso(amount);

    // Tabs -----------------------------------------------------------------------------------

    private void AddTab(string text, string key)
    {
        var label = new Label { Text = text, FontSize = 15, VerticalOptions = LayoutOptions.Center };
        var line = new BoxView { HeightRequest = 2, CornerRadius = 1, VerticalOptions = LayoutOptions.End };
        var tab = new Grid { HeightRequest = 40, Children = { label, line } };

        var tap = new TapGestureRecognizer();
        tap.Tapped += (s, e) => SelectTab(key);
        tab.GestureRecognizers.Add(tap);
        HandCursor.Apply(tab);

        _tabs.Add((key, label, line));
        TabsRow.Children.Add(tab);
    }

    private void SelectTab(string key)
    {
        _activeTab = key;
        foreach (var (k, label, line) in _tabs)
        {
            bool active = k == key;
            label.FontFamily = active ? "DMSansBold" : "DMSansMedium";
            label.TextColor = ThemeResources.Color(active ? "Orange" : "BodyText");
            line.Color = active ? ThemeResources.Color("Orange") : Colors.Transparent;
        }

        if (_profile == null) return;
        TabContent.Content = key switch
        {
            TimelineKey => TimelineTab(),
            AppointmentsKey => AppointmentsTab(),
            BillingKey => BillingTab(),
            ContactsKey => ContactsTab(),
            _ => PetsTab()
        };
    }

    // CRM features: Visit timeline and Contact history ------------------------------------------------------------

    /// <summary>Completed visits, newest first: a dot and line, the date, the pet, a reason pill and the vet.</summary>
    private View TimelineTab()
    {
        if (_profile.Visits.Count == 0)
            return Card(PageKit.EmptyState("history", "No visits yet", "Completed visits appear here."));

        var stack = new VerticalStackLayout { Spacing = 0, Padding = new Thickness(20, 16) };
        for (int i = 0; i < _profile.Visits.Count; i++)
        {
            var v = _profile.Visits[i];
            bool last = i == _profile.Visits.Count - 1;
            var rail = new Grid { WidthRequest = 20 };
            if (!last) rail.Add(new BoxView { WidthRequest = 2, Color = ThemeResources.Color("BorderColor"), HorizontalOptions = LayoutOptions.Center, Margin = new Thickness(0, 14, 0, 0) });
            rail.Add(new Ellipse { WidthRequest = 12, HeightRequest = 12, Fill = ThemeResources.Color(i == 0 ? "Orange" : "Cyan"), Stroke = ThemeResources.Color("Navy"), StrokeThickness = i == 0 ? 0 : 1, HorizontalOptions = LayoutOptions.Center, VerticalOptions = LayoutOptions.Start, Margin = new Thickness(0, 4, 0, 0) });

            var (chip, _) = AppointmentFormData.SplitReason(v.Reason);
            var body = new VerticalStackLayout
            {
                Spacing = 4,
                Padding = new Thickness(0, 0, 0, last ? 0 : 18),
                Children =
                {
                    new Label { Text = v.When.ToString("MMM dd, yyyy · h:mm tt", CultureInfo.InvariantCulture), FontFamily = "DMSansBold", FontSize = 14, TextColor = ThemeResources.Color("Navy") },
                    new HorizontalStackLayout
                    {
                        Spacing = 8,
                        Children =
                        {
                            PetsPage.SpeciesAvatar(v.Species, 24),
                            new Label { Text = v.PetName, FontSize = 14, FontFamily = "DMSansMedium", TextColor = ThemeResources.Color("Navy"), VerticalOptions = LayoutOptions.Center },
                            Badges.Pill(string.IsNullOrEmpty(chip) ? "Visit" : chip, "Navy", "PaleBlue"),
                            new Label { Text = v.VetName, FontSize = 13.5, TextColor = ThemeResources.Color("BodyText"), VerticalOptions = LayoutOptions.Center }
                        }
                    }
                }
            };
            var row = new Grid { ColumnSpacing = 14, ColumnDefinitions = { new ColumnDefinition(GridLength.Auto), new ColumnDefinition(GridLength.Star) } };
            row.Add(rail, 0, 0);
            row.Add(body, 1, 0);
            stack.Children.Add(row);
        }
        return Card(stack, padding: 0);
    }

    /// <summary>Date, reason, method, outcome, notes and staff name; "Log contact" for Cashier/Staff.</summary>
    private View ContactsTab()
    {
        var head = new Grid { Padding = new Thickness(20, 14), ColumnDefinitions = { new ColumnDefinition(GridLength.Star), new ColumnDefinition(GridLength.Auto) } };
        head.Add(new Label { Text = "Contact history", FontFamily = "DMSansBold", FontSize = 16, TextColor = ThemeResources.Color("Navy"), VerticalOptions = LayoutOptions.Center }, 0, 0);
        if (_profile.CanLogContact)
            head.Add(PharmacyKit.SmallButton("Log contact", "phone", true, () => LogContactRequested?.Invoke(this, EventArgs.Empty), "Log contact"), 1, 0);

        var table = new FlexTable(new("Date", 130), new("Reason", 110), new("Method", 130), new("Outcome", 170), new("Notes", 220, true), new("Staff", 150));
        if (_profile.Contacts.Count == 0)
            table.AddMessage(new Label { Text = "No contact logged yet.", FontSize = 14, TextColor = ThemeResources.Color("Muted"), Margin = new Thickness(20, 16) });
        foreach (var c in _profile.Contacts)
        {
            var row = table.NewRow(58);
            row.Add(new VerticalStackLayout
            {
                VerticalOptions = LayoutOptions.Center,
                Children =
                {
                    new Label { Text = c.ContactedAt.ToString("MMM dd, yyyy", CultureInfo.InvariantCulture), FontSize = 14, TextColor = ThemeResources.Color("Navy") },
                    new Label { Text = c.ContactedAt.ToString("h:mm tt", CultureInfo.InvariantCulture), FontSize = 12.5, TextColor = ThemeResources.Color("Muted") }
                }
            }, 0, 0);
            var (rb, rf) = ContactReasons.ColorsFor(c.Reason);
            row.Add(Badges.Pill(ContactReasons.Label(c.Reason), rf, rb), 1, 0);
            row.Add(new HorizontalStackLayout
            {
                Spacing = 6,
                VerticalOptions = LayoutOptions.Center,
                Children =
                {
                    new LucideIcon { Icon = ContactMethods.IconFor(c.Method), StrokeColor = ThemeResources.Color("BodyText"), WidthRequest = 15, HeightRequest = 15, VerticalOptions = LayoutOptions.Center },
                    PageKit.Cell(c.Method)
                }
            }, 2, 0);
            var (ob, of) = ContactOutcomes.ColorsFor(c.Outcome);
            row.Add(Badges.Pill(c.Outcome, of, ob), 3, 0);
            var notes = PageKit.Cell(string.IsNullOrEmpty(c.Notes) ? "—" : c.Notes, muted: string.IsNullOrEmpty(c.Notes));
            notes.LineBreakMode = LineBreakMode.TailTruncation;
            notes.Margin = new Thickness(0, 0, 12, 0);
            if (!string.IsNullOrEmpty(c.Notes)) ToolTipProperties.SetText(notes, c.Notes);
            row.Add(notes, 4, 0);
            row.Add(PageKit.Cell(c.ContactedByName), 5, 0);
            table.AddRow(row);
        }
        return Card(new VerticalStackLayout { Children = { head, table } }, padding: 0);
    }

    private View PetsTab()
    {
        var cards = _profile.Pets.Select(PetCard).ToList();
        if (_profile.CanEdit) cards.Add(AddPetCard());

        if (cards.Count == 0)
            return Card(PageKit.EmptyState("paw-print", "No pets yet",
                _profile.PetsAvailable ? null : "Pets will appear here once the Pets module is added."));

        var grid = new Grid { ColumnSpacing = 16, RowSpacing = 16 };
        PageKit.PlaceInGrid(grid, cards, _wide ? 3 : 1);

        if (_profile.Pets.Count == 0)
        {
            var stack = new VerticalStackLayout { Spacing = 12 };
            stack.Children.Add(new Label
            {
                Text = _profile.PetsAvailable ? "No pets yet." : "No pets yet. Pets will appear here once the Pets module is added.",
                FontSize = 14,
                TextColor = ThemeResources.Color("BodyText")
            });
            stack.Children.Add(grid);
            return stack;
        }

        return grid;
    }

    private View PetCard(OwnerPet pet)
    {
        var details = new VerticalStackLayout
        {
            Spacing = 4,
            Children =
            {
                new Label { Text = pet.Name, FontFamily = "DMSansBold", FontSize = 17, TextColor = ThemeResources.Color("Navy") },
                new Label { Text = string.Join(" · ", new[] { pet.Species, pet.Breed }.Where(s => !string.IsNullOrWhiteSpace(s))), FontSize = 14, TextColor = ThemeResources.Color("BodyText") },
                new Label { Text = pet.Age ?? string.Empty, FontSize = 13, TextColor = ThemeResources.Color("Muted"), IsVisible = !string.IsNullOrEmpty(pet.Age) }
            }
        };
        if (pet.NextVaccineDue != null)
            details.Children.Add(Badges.Pill("Next vaccine: " + pet.NextVaccineDue.Value.ToString("MMM dd, yyyy"), "Navy", "Mint"));

        var card = new Border
        {
            Style = ThemeResources.Get<Style>("WorkspaceCard"),
            Padding = new Thickness(18),
            Content = new HorizontalStackLayout
            {
                Spacing = 14,
                Children =
                {
                    new IconBadge
                    {
                        Icon = PetSpecies.IconFor(pet.Species),
                        Size = 48,
                        IconSize = 22,
                        CircleColor = ThemeResources.Color(PetSpecies.CircleFor(pet.Species)),
                        IconColor = ThemeResources.Color("Navy"),
                        VerticalOptions = LayoutOptions.Start
                    },
                    details
                }
            }
        };

        // Clicking a pet opens its profile in the Pets module.
        var tap = new TapGestureRecognizer();
        tap.Tapped += (s, e) => PetSelected?.Invoke(this, pet.PetId);
        card.GestureRecognizers.Add(tap);
        var hover = new PointerGestureRecognizer();
        hover.PointerEntered += (s, e) => card.Stroke = ThemeResources.Color("CardHoverBorder");
        hover.PointerExited += (s, e) => card.Stroke = ThemeResources.Color("BorderColor");
        card.GestureRecognizers.Add(hover);
        HandCursor.Apply(card);
        return card;
    }

    private View AddPetCard()
    {
        var card = new Border
        {
            Padding = new Thickness(18),
            MinimumHeightRequest = 90,
            BackgroundColor = Colors.Transparent,
            Stroke = ThemeResources.Color("BorderColor"),
            StrokeThickness = 1.5,
            StrokeDashArray = new DoubleCollection { 4, 3 },
            StrokeShape = new RoundRectangle { CornerRadius = 12 },
            Content = new HorizontalStackLayout
            {
                Spacing = 8,
                HorizontalOptions = LayoutOptions.Center,
                VerticalOptions = LayoutOptions.Center,
                Children =
                {
                    new LucideIcon { Icon = "plus", StrokeColor = ThemeResources.Color("Orange"), WidthRequest = 18, HeightRequest = 18, VerticalOptions = LayoutOptions.Center },
                    new Label { Text = "Add pet", FontFamily = "DMSansBold", FontSize = 15, TextColor = ThemeResources.Color("Orange"), VerticalOptions = LayoutOptions.Center }
                }
            }
        };
        var tap = new TapGestureRecognizer();
        tap.Tapped += (s, e) => AddPetRequested?.Invoke(this, EventArgs.Empty);
        card.GestureRecognizers.Add(tap);
        HandCursor.Apply(card);
        return card;
    }

    private View AppointmentsTab()
    {
        if (_profile.Appointments.Count == 0)
            return Card(PageKit.EmptyState("calendar-days", "No appointments yet",
                _profile.AppointmentsAvailable ? null : "Visits will appear here once the Appointments module is added."));

        var columns = new[] { new TableColumn("Date", 140), new TableColumn("Time", 100), new TableColumn("Pet", 150), new TableColumn("Vet", 180), new TableColumn("Reason", 240), new TableColumn("Status", 140) };
        var stack = new VerticalStackLayout { Children = { PageKit.HeaderRow(columns) } };
        foreach (var a in _profile.Appointments)
        {
            var row = PageKit.RowGrid(columns, 56);
            row.Add(PageKit.Cell(a.When.ToString("MMM d, yyyy")), 0, 0);
            row.Add(PageKit.Cell(a.When.ToString("h:mm tt", System.Globalization.CultureInfo.InvariantCulture)), 1, 0);
            row.Add(PageKit.Cell(a.PetName), 2, 0);
            row.Add(PageKit.Cell(a.VetName), 3, 0);
            row.Add(PageKit.Cell(a.Reason), 4, 0);
            row.Add(AppointmentStatus(a.Status), 5, 0);
            stack.Children.Add(PageKit.WithBottomLine(row));
        }
        return Card(new ScrollView { Orientation = ScrollOrientation.Horizontal, Content = stack }, padding: 0);
    }

    private View BillingTab()
    {
        if (_profile.Bills.Count == 0)
            return Card(PageKit.EmptyState("circle-dollar-sign", "No bills yet",
                _profile.LinksAvailable ? null : "Bills will appear here once the Billing module is added."));

        var columns = new[] { new TableColumn("Bill no.", 140), new TableColumn("Bill date", 130), new TableColumn("Pet", 140), new TableColumn("Amount", 120), new TableColumn("Payable", 120), new TableColumn("Status", 110), new TableColumn("", 120) };
        var stack = new VerticalStackLayout { Children = { PageKit.HeaderRow(columns) } };
        foreach (var b in _profile.Bills)
        {
            var row = PageKit.RowGrid(columns, 56);
            row.Add(new Label { Text = b.BillNo, FontFamily = "DMSansBold", FontSize = 14, TextColor = ThemeResources.Color("Navy"), VerticalOptions = LayoutOptions.Center }, 0, 0);
            row.Add(PageKit.Cell(b.BillDate.ToString("MMM d, yyyy")), 1, 0);
            row.Add(PageKit.Cell(b.PetName), 2, 0);
            row.Add(PageKit.Cell(Money(b.Amount)), 3, 0);
            row.Add(new Label { Text = b.Balance > 0 ? Money(b.Balance) : "—", FontFamily = b.Balance > 0 ? "DMSansBold" : "DMSans", FontSize = 14, TextColor = ThemeResources.Color(b.Balance > 0 ? "Orange" : "Muted"), VerticalOptions = LayoutOptions.Center }, 4, 0);
            row.Add(Badges.BillStatus(b.Status), 5, 0);
            if (BillRequested != null)
            {
                var receipt = new TextLink { Text = "View receipt", VerticalOptions = LayoutOptions.Center };
                receipt.StyleClass = new[] { "link-accent" };
                int billId = b.BillId;
                receipt.Clicked += (s, e) => BillRequested?.Invoke(this, billId);
                row.Add(receipt, 6, 0);
            }
            stack.Children.Add(PageKit.WithBottomLine(row));
        }
        return Card(new ScrollView { Orientation = ScrollOrientation.Horizontal, Content = stack }, padding: 0);
    }

    /// <summary>Scheduled = pale blue, Checked In = cyan, Completed = mint, Cancelled = gray, No-show = light orange.</summary>
    private static View AppointmentStatus(string status) => Badges.AppointmentStatus(status);

    private static View Card(View content, double padding = 8) => new Border
    {
        Style = ThemeResources.Get<Style>("WorkspaceCard"),
        Padding = new Thickness(padding),
        Content = content
    };

    /// <summary>Pet cards go 3 per row on wide windows, 1 on narrow; header buttons move under the details.</summary>
    private void ApplyWidth(double width)
    {
        if (width <= 0) return;
        bool wide = width >= 980;
        if (wide == _wide) return;
        _wide = wide;

        Grid.SetColumn(ButtonsRow, wide ? 2 : 1);
        Grid.SetRow(ButtonsRow, wide ? 0 : 1);
        if (_profile != null) SelectTab(_activeTab);
    }
}
