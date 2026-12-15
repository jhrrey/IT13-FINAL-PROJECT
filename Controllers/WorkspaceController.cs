using Microsoft.Data.SqlClient;
using VetCare.Models;
using VetCare.Models.Navigation;
using VetCare.Models.Repositories;
using VetCare.Views.Workspace;

namespace VetCare.Controllers;

/// <summary>
/// The signed-in workspace: decides which menu items the user's role may see,
/// opens modules, and lets a Super Admin switch the clinic they are working in.
/// </summary>
public sealed class WorkspaceController
{
    private readonly UserSession _session;
    private readonly ClinicRepository _clinics;
    private IReadOnlyList<VisibleSection> _sections;
    private WorkspacePage _view;
    private string _activeKey;

    public WorkspaceController(UserSession session, ClinicRepository clinics)
    {
        _session = session;
        _clinics = clinics;
    }

    /// <summary>The user clicked sign out; the app returns to the landing page.</summary>
    public event EventHandler SignOutRequested;

    public Page CreateView()
    {
        _view = new WorkspacePage();
        var sidebar = _view.Sidebar;

        _sections = MenuCatalog.VisibleFor(_session.RoleName);
        sidebar.ShowMenu(_sections);
        sidebar.ItemSelected += (s, key) => Open(key);

        if (_session.IsGuest) sidebar.ShowUser("Guest access", "Not signed in", canSignOut: false);
        else sidebar.ShowUser(_session.FullName, _session.RoleName, canSignOut: true);
        sidebar.SignOutRequested += (s, e) => SignOut();

        sidebar.ShowClinic(ClinicTitle(), canSwitch: _session.IsSuperAdmin);
        sidebar.ClinicSwitcherRequested += async (s, e) => await ShowClinicListAsync();
        sidebar.ClinicSelected += (s, clinic) =>
        {
            // Multi-tenant rule: from now on, module data is filtered by this ClinicID.
            _session.ClinicId = clinic.ClinicId;
            _session.ClinicName = clinic.ClinicName;
            _ = Helpers.SettingsCache.LoadAsync(clinic.ClinicId);   // that clinic's settings (System settings)
            sidebar.HideClinicList();
            sidebar.ShowClinic(ClinicTitle(), canSwitch: true);
            if (_activeKey != null) Open(_activeKey);
        };

        // Top bar: greeting, connection status, and the profile chip's account menu.
        var topBar = _view.TopBar;
        topBar.ShowUser(_session);
        topBar.ProfileMenuRequested += (s, chip) => _view.AccountMenu.Show(chip, new[]
        {
            new Views.Shared.MenuEntry("Sign out", "log-out", () => SignOut())
        });
        // Audit trail rule 7: the bell shows Critical events to the Administrator and the Super Admin.
        if (CanOpen(MenuCatalog.AuditTrail))
        {
            _bellAudit = new AuditController(_session, new AuditRepository(), _clinics);
            topBar.ShowBell(_bellAudit.Allowed);
            topBar.BellRequested += async (s, bell) => await ShowBellAsync(bell);
        }
        // Dispensing alerts: Cashier/Staff get the bell (visits waiting at the pharmacy) and the popup;
        // everyone who sees Prescriptions gets the red sidebar count. Checked every 60 seconds.
        else if (_session.RoleId == RoleIds.CashierStaff && CanOpen(MenuCatalog.Prescriptions))
        {
            _dispenseBell = true;
            topBar.ShowBell(true);
            topBar.BellRequested += async (s, bell) => await ShowDispenseBellAsync(bell);
            _view.DispenseToast.ViewRequested += (s, visit) => OpenPrescriptionsForVisit(visit.AppointmentId);
        }
        StartDispenseChecks();
        StartConnectionChecks();
        StartSyncChecks();

        // Appointments rule 15: clear old guest details (cancelled / no-show guests) once per sign-in.
        if (_session.ClinicId != null && !_session.IsGuest)
            _ = Task.Run(async () =>
            {
                try { await new AppointmentRepository().ClearOldGuestInfoAsync(_session.ClinicId.Value); }
                catch (SqlException) { /* runs again at the next sign-in */ }
            });

        Open(DefaultItemKey());
        return _view;
    }

    /// <summary>Logs the sign-out (Audit trail) and returns to the landing page.</summary>
    private void SignOut(string forcedReason = null)
    {
        if (!_session.IsGuest)
            _ = Helpers.AuditLogger.LogAsync(_session, Models.Entities.AuditModules.Login, Models.Entities.AuditActions.Logout,
                forcedReason ?? "Signed out.", forcedReason == null ? Models.Entities.AuditSeverity.Info : Models.Entities.AuditSeverity.Important,
                "User", _session.UserId, _session.FullName);
        SignOutRequested?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// Shows "All synced" while the central database answers and "Offline" when it doesn't.
    /// Checked when the workspace opens and every 30 seconds until it closes.
    /// </summary>
    private void StartConnectionChecks()
    {
        var timer = _view.Dispatcher.CreateTimer();
        timer.Interval = TimeSpan.FromSeconds(30);
        timer.Tick += async (s, e) => await CheckConnectionAsync();
        _view.Loaded += async (s, e) =>
        {
            await CheckConnectionAsync();
            timer.Start();
        };
        _view.Unloaded += (s, e) => timer.Stop();
    }

    /// <summary>
    /// Devices & Sync: this computer checks in at sign-in and every Sync.AutoSyncMinutes (clinic users on a registered
    /// computer only). If the server turns the computer away, the user is signed out with the reason.
    /// </summary>
    private void StartSyncChecks()
    {
        if (_session.IsGuest || _session.ClinicId == null || Helpers.DeviceIdentity.CurrentDeviceId == null) return;
        var agent = new SyncAgent(_session);
        agent.Refused += (s, message) =>
        {
            // Back to the sign-in page, which shows why in its warning box.
            AuthController.PendingWarning = ("You were signed out by your administrator", message);
            SignOut("Signed out by the server: " + message);
        };
        var timer = _view.Dispatcher.CreateTimer();
        timer.Interval = TimeSpan.FromMinutes(Math.Max(1, Helpers.SettingsCache.GetInt(Models.Entities.SettingKeys.AutoSyncMinutes)));
        timer.Tick += async (s, e) =>
        {
            await agent.RunAsync();
            timer.Interval = TimeSpan.FromMinutes(Math.Max(1, Helpers.SettingsCache.GetInt(Models.Entities.SettingKeys.AutoSyncMinutes)));
        };
        _view.Loaded += async (s, e) =>
        {
            await agent.RunAsync();
            timer.Start();
        };
        _view.Unloaded += (s, e) => timer.Stop();
    }

    private async Task CheckConnectionAsync()
    {
        bool online;
        try
        {
            await using var connection = await Models.Data.Database.OpenAsync();
            online = true;
        }
        catch (SqlException)
        {
            online = false;
        }

        _view.TopBar.ShowSync(online);
        if (online) await RefreshBellAsync();
    }


    // Notification bell --------------------------------------------------------------------------------------------

    private AuditController _bellAudit;

    private async Task RefreshBellAsync()
    {
        if (_bellAudit?.Allowed != true) return;
        try { _view.TopBar.SetBellCount((await _bellAudit.GetUnreadCriticalAsync()).Count); }
        catch (SqlException) { /* checked again in 30 seconds */ }
    }

    /// <summary>The latest 5 unread Critical events and "View all"; opening it marks them as seen.</summary>
    private async Task ShowBellAsync(View bell)
    {
        IReadOnlyList<Models.Entities.AuditEntry> unread;
        try { unread = await _bellAudit.GetUnreadCriticalAsync(); }
        catch (SqlException) { unread = Array.Empty<Models.Entities.AuditEntry>(); }

        var list = new VerticalStackLayout { Spacing = 0, Padding = new Thickness(6, 4) };
        var title = new Grid { Padding = new Thickness(4, 4, 4, 10), ColumnDefinitions = { new ColumnDefinition(GridLength.Star), new ColumnDefinition(GridLength.Auto) } };
        title.Add(new Label { Text = "Critical activity", FontFamily = "DMSansBold", FontSize = 15.5, TextColor = Views.Controls.ThemeResources.Color("Navy"), VerticalOptions = LayoutOptions.Center }, 0, 0);
        if (unread.Count > 0)
            title.Add(Views.Shared.Badges.Pill(unread.Count + " new", "Danger", "DangerSoft"), 1, 0);
        list.Children.Add(title);

        if (unread.Count == 0)
            list.Children.Add(new Label { Text = "Nothing new. Critical events (voids, stock adjustments, password resets, lockouts) appear here.", FontSize = 13.5, TextColor = Views.Controls.ThemeResources.Color("BodyText"), LineBreakMode = LineBreakMode.WordWrap, Margin = new Thickness(4, 0, 4, 10) });
        var now = DateTime.Now;
        foreach (var e in unread.Take(5))
        {
            var item = new Grid { Padding = new Thickness(4, 9), ColumnSpacing = 10, ColumnDefinitions = { new ColumnDefinition(GridLength.Auto), new ColumnDefinition(GridLength.Star) } };
            item.Add(new Views.Controls.LucideIcon { Icon = "triangle-alert", StrokeColor = Views.Controls.ThemeResources.Color("Danger"), WidthRequest = 16, HeightRequest = 16, VerticalOptions = LayoutOptions.Start, Margin = new Thickness(0, 2, 0, 0) }, 0, 0);
            item.Add(new VerticalStackLayout
            {
                Spacing = 2,
                Children =
                {
                    new Label { Text = e.Summary, FontSize = 13.5, FontFamily = "DMSansMedium", TextColor = Views.Controls.ThemeResources.Color("Navy"), LineBreakMode = LineBreakMode.TailTruncation, MaxLines = 2 },
                    new Label { Text = (e.UserName ?? "Unknown") + (_session.IsSuperAdmin && e.ClinicName != null ? " · " + e.ClinicName : "") + " · " + Helpers.GreetingHelper.Relative(e.OccurredAt, now), FontSize = 12, TextColor = Views.Controls.ThemeResources.Color("Muted") }
                }
            }, 1, 0);
            list.Children.Add(new BoxView { HeightRequest = 1, Color = Views.Controls.ThemeResources.Color("BorderColor") });
            list.Children.Add(item);
        }

        var viewAll = new Views.Controls.TextLink { Text = "View all in Audit trail", FontSize = 13.5, FontFamily = "DMSansBold", TextColor = Views.Controls.ThemeResources.Color("Orange"), Margin = new Thickness(4, 10, 4, 4) };
        viewAll.Clicked += (s, e) =>
        {
            _view.AccountMenu.Hide();
            Open(MenuCatalog.AuditTrail, intent: "critical");
        };
        list.Children.Add(new BoxView { HeightRequest = 1, Color = Views.Controls.ThemeResources.Color("BorderColor") });
        list.Children.Add(viewAll);

        _view.AccountMenu.ShowContent(bell, list, 380);
        if (unread.Count > 0)
        {
            try { await _bellAudit.MarkSeenAsync(); } catch (SqlException) { }
            _view.TopBar.SetBellCount(0);
        }
    }

    // Dispensing alerts -----------------------------------------------------------------------------------------

    private readonly PrescriptionRepository _dispenseAlerts = new();
    private bool _dispenseBell;
    /// <summary>Visits already announced (or waiting at sign-in), so each popup shows once.</summary>
    private HashSet<int> _announcedVisits;
    private IReadOnlyList<PendingVisit> _pendingVisits = Array.Empty<PendingVisit>();
    private bool _checkingDispense;
    /// <summary>The Prescriptions page's controller while it is open (to filter it without reopening).</summary>
    private PharmacyController _openPrescriptions;

    private void StartDispenseChecks()
    {
        if (_session.ClinicId == null || _session.IsGuest || !CanOpen(MenuCatalog.Prescriptions)) return;
        var timer = _view.Dispatcher.CreateTimer();
        timer.Interval = TimeSpan.FromSeconds(60);
        timer.Tick += async (s, e) => await CheckDispensingAsync();
        _view.Loaded += async (s, e) =>
        {
            await CheckDispensingAsync();
            timer.Start();
        };
        _view.Unloaded += (s, e) => timer.Stop();
    }

    /// <summary>
    /// The sidebar count, the bell count (visits) and, for Cashier/Staff, a popup for each visit that newly has
    /// pending prescriptions (completed since the last check). Visits already waiting at sign-in don't pop up.
    /// </summary>
    private async Task CheckDispensingAsync()
    {
        if (_checkingDispense || _session.ClinicId is not int clinicId) return;
        _checkingDispense = true;
        try
        {
            var visits = await _dispenseAlerts.GetPendingByVisitAsync(clinicId);
            _pendingVisits = visits;
            int prescriptions = visits.Sum(v => v.Count);
            _view.Sidebar.SetBadge(MenuCatalog.Prescriptions, prescriptions, prescriptions + " to dispense");
            if (!_dispenseBell) return;
            _view.TopBar.SetBellCount(visits.Count, visits.Count == 1 ? "visit with prescriptions to dispense" : "visits with prescriptions to dispense");

            var fresh = visits.Where(v => _announcedVisits != null && !_announcedVisits.Contains(v.AppointmentId)).ToList();
            _announcedVisits ??= new HashSet<int>();
            foreach (var v in visits) _announcedVisits.Add(v.AppointmentId);
            // A visit stays announced, so an Undo (the pharmacist's own action) doesn't pop it up again.
            if (fresh.Count > 0) _view.DispenseToast.Show(fresh[^1]);   // the newest; the bell lists the rest
        }
        catch (SqlException) { /* checked again in 60 seconds */ }
        finally { _checkingDispense = false; }
    }

    /// <summary>Staff bell: visits with pending prescriptions, longest waiting first, with the wait time.</summary>
    private async Task ShowDispenseBellAsync(View bell)
    {
        await CheckDispensingAsync();
        var visits = _pendingVisits;
        var C = (Func<string, Color>)Views.Controls.ThemeResources.Color;
        int warn = Helpers.SettingsCache.GetInt(Models.Entities.SettingKeys.DispenseWarnMinutes);

        var list = new VerticalStackLayout { Spacing = 0, Padding = new Thickness(6, 4) };
        var title = new Grid { Padding = new Thickness(4, 4, 4, 10), ColumnDefinitions = { new ColumnDefinition(GridLength.Star), new ColumnDefinition(GridLength.Auto) } };
        title.Add(new Label { Text = "To dispense", FontFamily = "DMSansBold", FontSize = 15.5, TextColor = C("Navy"), VerticalOptions = LayoutOptions.Center }, 0, 0);
        if (visits.Count > 0) title.Add(Views.Shared.Badges.Pill(visits.Count + (visits.Count == 1 ? " visit" : " visits"), "ConsultText", "WarningSoft"), 1, 0);
        list.Children.Add(title);
        if (visits.Count == 0)
            list.Children.Add(new Label { Text = "Nothing waiting. Prescriptions show up here when a vet completes a visit.", FontSize = 13.5, TextColor = C("BodyText"), LineBreakMode = LineBreakMode.WordWrap, Margin = new Thickness(4, 0, 4, 10) });

        foreach (var v in visits.Take(6))
        {
            bool late = v.WaitMinutes > warn;
            var item = new Grid { Padding = new Thickness(4, 9), ColumnSpacing = 10, ColumnDefinitions = { new ColumnDefinition(GridLength.Auto), new ColumnDefinition(GridLength.Star), new ColumnDefinition(GridLength.Auto) } };
            item.Add(new Views.Controls.LucideIcon { Icon = "pill", StrokeColor = C("ConsultText"), WidthRequest = 16, HeightRequest = 16, VerticalOptions = LayoutOptions.Start, Margin = new Thickness(0, 2, 0, 0) }, 0, 0);
            item.Add(new VerticalStackLayout
            {
                Spacing = 2,
                Children =
                {
                    new Label { Text = v.PetName + " (" + v.OwnerName + ")", FontSize = 13.5, FontFamily = "DMSansBold", TextColor = C("Navy"), LineBreakMode = LineBreakMode.TailTruncation },
                    new Label { Text = v.CountText + " · " + v.VetName, FontSize = 12, TextColor = C("Muted"), LineBreakMode = LineBreakMode.TailTruncation }
                }
            }, 1, 0);
            if (v.WaitMinutes is int minutes)
                item.Add(new Label { Text = PendingVisit.WaitText(minutes), FontSize = 12.5, FontFamily = late ? "DMSansBold" : "DMSans", TextColor = C(late ? "ConsultText" : "Muted"), VerticalOptions = LayoutOptions.Center }, 2, 0);
            var tap = new TapGestureRecognizer();
            int id = v.AppointmentId;
            tap.Tapped += (s, e) => { _view.AccountMenu.Hide(); OpenPrescriptionsForVisit(id); };
            item.GestureRecognizers.Add(tap);
            Views.Controls.HandCursor.Apply(item);
            list.Children.Add(new BoxView { HeightRequest = 1, Color = C("BorderColor") });
            list.Children.Add(item);
        }

        var viewAll = new Views.Controls.TextLink { Text = "Open Prescriptions", FontSize = 13.5, FontFamily = "DMSansBold", TextColor = C("Orange"), Margin = new Thickness(4, 10, 4, 4) };
        viewAll.Clicked += (s, e) => { _view.AccountMenu.Hide(); Open(MenuCatalog.Prescriptions); };
        list.Children.Add(new BoxView { HeightRequest = 1, Color = C("BorderColor") });
        list.Children.Add(viewAll);
        _view.AccountMenu.ShowContent(bell, list, 380);
    }

    /// <summary>Prescriptions → To dispense for one visit (reuses the open page when it is showing).</summary>
    private void OpenPrescriptionsForVisit(int appointmentId)
    {
        if (!CanOpen(MenuCatalog.Prescriptions)) return;
        if (_activeKey == MenuCatalog.Prescriptions && _openPrescriptions != null) { _ = _openPrescriptions.ShowVisitAsync(appointmentId); return; }
        Open(MenuCatalog.Prescriptions, intent: "visit:" + appointmentId);
    }

    private string ClinicTitle()
    {
        if (_session.IsGuest) return "VetCare Clinic";
        if (!string.IsNullOrEmpty(_session.ClinicName)) return _session.ClinicName;
        return _session.IsSuperAdmin ? "All clinics" : "VetCare Clinic";
    }

    /// <summary>"Appointments" if the role can see it, otherwise the first visible item.</summary>
    private string DefaultItemKey()
    {
        var all = _sections.SelectMany(s => s.Items).Select(i => i.Item.Key).ToList();
        string preferred = MenuCatalog.DefaultItemFor(_session.RoleName);
        return all.Contains(preferred) ? preferred : all.FirstOrDefault();
    }

    /// <param name="recordId">Open this record's profile straight away (an owner or pet ID), or null for the list.</param>
    /// <param name="intent">A dashboard shortcut for the module (e.g. "add", "status:LowStock", "pay"); see each controller's StartIntent.</param>
    private void Open(string key, int? recordId = null, string intent = null)
    {
        _intent = intent;
        foreach (var section in _sections)
        {
            foreach (var (item, access) in section.Items)
            {
                if (item.Key != key) continue;

                _activeKey = key;
                _view.Sidebar.SetActive(key);
                _view.ShowModule(CreateModuleView(item, section.Title, access, recordId));
                return;
            }
        }
    }

    /// <summary>True if the signed-in role sees this module in the sidebar.</summary>
    private bool CanOpen(string key) => _sections.Any(s => s.Items.Any(i => i.Item.Key == key));

    /// <summary>A Pets controller that can also book appointments (pet profile, pet form, owner profile).</summary>
    private PetController NewPetController() =>
        new(_session, new PetRepository(), new PetLinksRepository(), new OwnerRepository())
        {
            Appointments = NewAppointmentController(),
            Vaccinations = CanOpen(MenuCatalog.Vaccinations) ? NewVaccinationController() : null
        };



    /// <summary>Follow-ups (CRM features): booking through Appointments, and a row opens the owner's profile.</summary>
    private FollowUpController NewFollowUpController()
    {
        var followUps = new FollowUpController(_session, new ContactLogRepository(), new OwnerRepository(), _clinics);
        if (CanOpen(MenuCatalog.Appointments)) followUps.Appointments = NewAppointmentController();
        if (CanOpen(MenuCatalog.Owners)) followUps.OpenOwner = ownerId => Open(MenuCatalog.Owners, ownerId);
        return followUps;
    }

    private VaccinationController NewVaccinationController()
    {
        var vaccinations = new VaccinationController(_session, new VaccinationRepository(), new MedicineRepository(),
            new PetRepository(), new UserRepository(), _clinics)
        {
            Appointments = NewAppointmentController()
        };
        if (CanOpen(MenuCatalog.Pets)) vaccinations.OpenPet = petId => Open(MenuCatalog.Pets, petId);
        if (CanOpen(MenuCatalog.MedicalRecords)) vaccinations.OpenRecord = recordId => Open(MenuCatalog.MedicalRecords, recordId);
        return vaccinations;
    }

    private AppointmentController NewAppointmentController()
    {
        var appointments = new AppointmentController(_session, new AppointmentRepository(), new UserRepository(),
            new PetRepository(), new OwnerRepository());
        if (CanOpen(MenuCatalog.Pets)) appointments.OpenPet = petId => Open(MenuCatalog.Pets, petId);
        appointments.OpenModule = key => { if (CanOpen(key)) Open(key); };
        if (CanOpen(MenuCatalog.Billing) && _session.RoleId == RoleIds.CashierStaff) appointments.OpenCreateBill = OpenCreateBill;
        if (CanOpen(MenuCatalog.MedicalRecords))
        {
            appointments.OpenRecord = recordId => Open(MenuCatalog.MedicalRecords, recordId);
            if (_session.RoleId == RoleIds.Veterinarian) appointments.OpenConsultation = OpenConsultation;
        }
        return appointments;
    }

    /// <summary>The appointment whose consultation page the Medical records module should open next.</summary>
    private int? _pendingConsultation;

    /// <summary>The visit the Billing module should open "Create bill" for next (Appointments → "Create bill").</summary>
    private int? _pendingCreateBill;



    private void OpenCreateBill(int appointmentId)
    {
        _pendingCreateBill = appointmentId;
        Open(MenuCatalog.Billing);
    }

    /// <summary>"Start consultation" in Appointments: the Medical records module opens on the consultation page.</summary>
    private void OpenConsultation(int appointmentId)
    {
        _pendingConsultation = appointmentId;
        Open(MenuCatalog.MedicalRecords);
    }

    private MedicalRecordController NewMedicalRecordController()
    {
        var records = new MedicalRecordController(_session, new MedicalRecordRepository(), new AppointmentRepository(),
            new PetRepository(), new MedicineRepository(), new VaccinationRepository(), new UserRepository(), _clinics)
        {
            Appointments = NewAppointmentController()
        };
        if (CanOpen(MenuCatalog.Appointments)) records.OpenAppointments = () => Open(MenuCatalog.Appointments);
        if (CanOpen(MenuCatalog.Pets)) records.OpenPet = petId => Open(MenuCatalog.Pets, petId);
        return records;
    }

    /// <summary>The page for a module: built modules get their controller, the rest a placeholder.</summary>
    /// <summary>The shortcut for the module being opened (consumed by CreateModuleView).</summary>
    private string _intent;

    private View CreateModuleView(ModuleItem item, string sectionTitle, ModuleAccess access, int? recordId)
    {
        string intent = _intent;
        _intent = null;
        switch (item.Key)
        {
            case MenuCatalog.DevicesSyncMonitoring: // Super Admin: every clinic's computers
            case MenuCatalog.DevicesSync:           // Administrator: their clinic's computers
                return new SyncMonitorController(_session, new DeviceRepository(), _clinics) { StartIntent = intent }.CreateView();

            case MenuCatalog.SystemSettings:        // Super Admin: global settings and clinic defaults
            case MenuCatalog.ClinicSettings:        // Administrator: the settings a clinic can override
                return new SettingController(_session, new SettingRepository(), _clinics) { StartIntent = intent }.CreateView();

            case MenuCatalog.Dashboard:            // Super Admin: the whole platform (counts and statuses only)
                return new DashboardController(_session, new DashboardRepository())
                {
                    OpenModule = (key, id, shortcut) => { if (CanOpen(key)) Open(key, id, shortcut); }
                }.CreateSuperAdminView();

            case MenuCatalog.ClinicDashboard:      // Administrator, Veterinarian and Cashier/Staff (each their own)
            {
                var dashboard = new DashboardController(_session, new DashboardRepository())
                {
                    OpenModule = (key, id, shortcut) => { if (CanOpen(key)) Open(key, id, shortcut); },
                    Appointments = CanOpen(MenuCatalog.Appointments) ? NewAppointmentController() : null
                };
                if (CanOpen(MenuCatalog.MedicalRecords) && _session.RoleId == RoleIds.Veterinarian) dashboard.OpenConsultation = OpenConsultation;
                if (CanOpen(MenuCatalog.Billing) && _session.RoleId == RoleIds.CashierStaff) dashboard.OpenCreateBill = OpenCreateBill;
                return dashboard.CreateView();
            }

            case MenuCatalog.UsersAndRoles:        // Administrator: Veterinarian and Cashier/Staff accounts
            case MenuCatalog.ClinicAdminAccounts:  // Super Admin: Administrator accounts
                return new UserController(_session, new UserRepository(), new RoleRepository(), _clinics)
                {
                    StartIntent = intent,
                    OpenActivity = CanOpen(MenuCatalog.AuditTrail) ? userId => Open(MenuCatalog.AuditTrail, intent: "user:" + userId) : null
                }.CreateView();

            case MenuCatalog.Owners:               // Cashier/Staff (full); Administrator and Veterinarian (view only)
            {
                var owners = new OwnerController(_session, new OwnerRepository(),
                    new OwnerLinksRepository(new PetRepository(), new PetLinksRepository()), NewPetController());
                if (CanOpen(MenuCatalog.Pets)) owners.OpenPet = petId => Open(MenuCatalog.Pets, petId);
                if (CanOpen(MenuCatalog.Billing)) owners.OpenBill = billId => Open(MenuCatalog.Billing, billId);
                if (CanOpen(MenuCatalog.FollowUps)) owners.FollowUps = NewFollowUpController();   // Contact history (not for vets)
                owners.StartIntent = intent;
                return owners.CreateView(recordId);
            }

            case MenuCatalog.FollowUps:            // Cashier/Staff (full) and Administrator (view only)
                return NewFollowUpController().CreateView();

            case MenuCatalog.Pets:                 // Cashier/Staff (full), Veterinarian and Administrator (view only)
            {
                var pets = NewPetController();
                if (CanOpen(MenuCatalog.Owners)) pets.OpenOwner = ownerId => Open(MenuCatalog.Owners, ownerId);
                if (CanOpen(MenuCatalog.MedicalRecords)) pets.OpenRecord = id => Open(MenuCatalog.MedicalRecords, id);
                return pets.CreateView(recordId);
            }

            case MenuCatalog.Appointments:         // Cashier/Staff (full), Veterinarian (own schedule), Administrator (view only)
                return NewAppointmentController().CreateView(recordId);

            case MenuCatalog.Vaccinations:         // Veterinarian (full), Cashier/Staff (view, print, book), Administrator (view only)
            {
                var vaccinations = NewVaccinationController();
                vaccinations.StartIntent = intent;
                if (CanOpen(MenuCatalog.FollowUps)) vaccinations.FollowUps = NewFollowUpController();   // "Log contact" on due rows
                return vaccinations.CreateView();
            }

            case MenuCatalog.MedicalRecords:       // Veterinarian (full), Cashier/Staff (view & print), Administrator (view only)
            {
                int? consultation = _pendingConsultation;
                _pendingConsultation = null;
                return NewMedicalRecordController().CreateView(consultation == null ? recordId : null, consultation);
            }

            case MenuCatalog.Billing:              // Cashier/Staff (full) and Administrator (view only)
            {
                int? createFor = _pendingCreateBill;
                _pendingCreateBill = null;
                var billing = new BillingController(_session, new BillingRepository(), _clinics) { StartIntent = intent };
                if (CanOpen(MenuCatalog.Prescriptions)) billing.OpenPrescriptions = OpenPrescriptionsForVisit;
                return billing.CreateView(createFor == null ? recordId : null, createFor);
            }

            case MenuCatalog.AuditTrail:           // Administrator (their clinic) and Super Admin (platform)
                return new AuditController(_session, new AuditRepository(), _clinics) { StartIntent = intent }.CreateView();

            case MenuCatalog.Reports:              // Administrator only (reports rule 1)
                return new ReportController(_session, new ReportRepository(), _clinics).CreateView();

            case MenuCatalog.ClinicManagement:     // Super Admin only (clinic management rule 1)
                return new ClinicController(_session, _clinics, new UserRepository(), new DeviceRepository()) { StartIntent = intent }.CreateView();

            case MenuCatalog.Medicines:            // Cashier/Staff (full), Veterinarian and Administrator (view only)
            case MenuCatalog.Prescriptions:        // Cashier/Staff (dispense), Veterinarian and Administrator (view only)
            {
                var pharmacy = new PharmacyController(_session, new MedicineRepository(), new InventoryRepository(),
                    new PrescriptionRepository(), new UserRepository(), _clinics);
                if (CanOpen(MenuCatalog.MedicalRecords)) pharmacy.OpenRecord = id => Open(MenuCatalog.MedicalRecords, id);
                pharmacy.StartIntent = intent;
                pharmacy.PendingChanged += () => _view.Dispatcher.Dispatch(async () => await CheckDispensingAsync());
                _openPrescriptions = item.Key == MenuCatalog.Prescriptions ? pharmacy : null;
                return pharmacy.CreateView(item.Key == MenuCatalog.Medicines ? PharmacyPage.Medicines : PharmacyPage.Prescriptions);
            }

            default:
                return new ModulePageView(item, sectionTitle, access, _session.ClinicName);
        }
    }

    private async Task ShowClinicListAsync()
    {
        if (!_session.IsSuperAdmin) return; // only the Super Admin may switch clinics

        try
        {
            var clinics = (await _clinics.GetAllAsync()).Where(c => c.Status == AccountStatus.Active).ToList();
            _view.Sidebar.ShowClinicList(clinics, _session.ClinicId);
        }
        catch (SqlException)
        {
            _view.Sidebar.ShowClinicList(Array.Empty<Models.Entities.Clinic>(), null,
                "Couldn’t load clinics. Check that SQL Server is running.");
        }
    }
}
