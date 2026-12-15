using Microsoft.Data.SqlClient;
using VetCare.Helpers;
using VetCare.Models;
using VetCare.Models.Entities;
using VetCare.Models.Repositories;
using VetCare.Views.Controls;
using VetCare.Views.Shared;
using VetCare.Views.Staff;

namespace VetCare.Controllers;

/// <summary>
/// Follow-ups (Tasks/VetCare_CRM_Features.md, section 4):
///  1. only Cashier/Staff log contacts; the Administrator views the page and the contact history;
///  2. only the clinic's own data (Session.ClinicID);
///  3. a row shows only while its reason is still true (calculated each time, ContactLogRepository);
///  4. after a contact the row is hidden for Crm.SnoozeDays; "Wrong number" / "Reached - declined" for the whole reason;
///  5. missed appointments only for Crm.MissedWindowDays; guests' numbers are cleared after Retention.GuestInfoDays;
///  6. contact logs are never edited or deleted;  7. care reminders, missed visits and balances only, no marketing.
/// </summary>
public sealed class FollowUpController
{
    private const string DatabaseError = "Can’t reach the VetCare database. Check your connection and try again.";

    private readonly UserSession _session;
    private readonly ContactLogRepository _logs;
    private readonly OwnerRepository _owners;
    private readonly ClinicRepository _clinics;

    private ModuleHostView _host;
    private FollowUpsPage _page;
    private Toast _toast;
    private IReadOnlyList<FollowUpItem> _all = Array.Empty<FollowUpItem>();
    private int _pageNo = 1;

    public FollowUpController(UserSession session, ContactLogRepository logs, OwnerRepository owners, ClinicRepository clinics)
    {
        _session = session;
        _logs = logs;
        _owners = owners;
        _clinics = clinics;
    }

    /// <summary>Opens the booking panel (set by the workspace when the user may book).</summary>
    public AppointmentController Appointments { get; set; }

    /// <summary>Opens an owner's profile in the Owners module.</summary>
    public Action<int> OpenOwner { get; set; }

    // Rules -----------------------------------------------------------------------------------------------------

    public bool CanView => _session.ClinicId != null && (_session.RoleId == RoleIds.CashierStaff || _session.IsAdministrator);   // rule 1
    public bool CanLog => _session.ClinicId != null && _session.RoleId == RoleIds.CashierStaff;                                    // rule 1
    private int ClinicId => _session.ClinicId ?? 0;                                                                                 // rule 2

    // Data methods (section 6) --------------------------------------------------------------------------------------

    /// <summary>Every follow-up whose reason is still true (rule 3), with its last contact and whether rule 4 hides it.</summary>
    public Task<IReadOnlyList<FollowUpItem>> GetAllAsync() =>
        CanView ? _logs.GetFollowUpsAsync(ClinicId, DateTime.Today, FollowUpRules.FromSettings()) : Task.FromResult<IReadOnlyList<FollowUpItem>>(Array.Empty<FollowUpItem>());

    /// <summary>One tab, searched by owner, pet or contact no., optionally one species and without hidden rows.</summary>
    public static IReadOnlyList<FollowUpItem> Filter(IEnumerable<FollowUpItem> all, FollowUpTab tab, string search, bool hideContacted, string species = null)
    {
        var q = all.Where(i => !hideContacted || !i.Snoozed).Where(i => InTab(i, tab));
        if (!string.IsNullOrWhiteSpace(species)) q = q.Where(i => string.Equals(i.Species, species, StringComparison.OrdinalIgnoreCase));
        if (!string.IsNullOrWhiteSpace(search))
        {
            string s = search.Trim();
            string digits = Validator.Digits(s);
            q = q.Where(i => (i.OwnerName ?? "").Contains(s, StringComparison.OrdinalIgnoreCase)
                          || (i.PetName ?? "").Contains(s, StringComparison.OrdinalIgnoreCase)
                          || (digits.Length >= 3 && (i.ContactNo ?? "").Contains(digits)));
        }
        // Overdue vaccines first, then tomorrow's reminders, missed, unpaid and not seen, each by date.
        return q.OrderBy(i => Rank(i)).ThenBy(i => i.SortDate).ToList();
    }

    private static bool InTab(FollowUpItem i, FollowUpTab tab) => tab switch
    {
        FollowUpTab.Vaccines => i.Reason == ContactReasons.VaccineDue,
        FollowUpTab.Reminders => i.Reason == ContactReasons.Reminder,
        FollowUpTab.Missed => i.Reason == ContactReasons.MissedAppointment,
        FollowUpTab.Unpaid => i.Reason == ContactReasons.UnpaidBalance,
        FollowUpTab.NotSeen => i.Reason == ContactReasons.Inactive,
        _ => true
    };

    private static int Rank(FollowUpItem i) => i.Reason switch
    {
        ContactReasons.VaccineDue => i.Urgent ? 0 : 1,
        ContactReasons.Reminder => 2,
        ContactReasons.MissedAppointment => 3,
        ContactReasons.UnpaidBalance => 4,
        _ => 5
    };

    public async Task<IReadOnlyList<FollowUpItem>> GetFollowUpsAsync(FollowUpTab tab, string search, bool hideContacted, string species = null) =>
        Filter(await GetAllAsync(), tab, search, hideContacted, species);

    /// <summary>The four cards and the tab counts: rows not hidden by rule 4.</summary>
    public static FollowUpSummary Summarize(IEnumerable<FollowUpItem> all)
    {
        var open = all.Where(i => !i.Snoozed).ToList();
        int C(string reason) => open.Count(i => i.Reason == reason);
        return new FollowUpSummary(open.Count, C(ContactReasons.VaccineDue), C(ContactReasons.Reminder), C(ContactReasons.MissedAppointment),
            C(ContactReasons.UnpaidBalance), C(ContactReasons.Inactive));
    }

    public async Task<FollowUpSummary> GetFollowUpSummaryAsync() => Summarize(await GetAllAsync());

    /// <summary>Tomorrow's appointments to remind (the printable list), contacted or not.</summary>
    public async Task<IReadOnlyList<FollowUpItem>> GetTomorrowRemindersAsync() =>
        Filter(await GetAllAsync(), FollowUpTab.Reminders, null, hideContacted: false);

    public Task<IReadOnlyList<ContactLog>> GetContactHistoryAsync(int ownerId) => _logs.GetHistoryAsync(ClinicId, ownerId);

    /// <summary>Rules 1, 6 and 7: saves a new contact log (with its audit entry). Guests are linked by appointment only.</summary>
    public async Task<OperationResult> LogContactAsync(FollowUpItem item, string method, string outcome, string notes)
    {
        if (!CanLog) return OperationResult.Fail("Only Cashier/Staff can log contacts.");
        var errors = new Dictionary<string, string>();
        if (!ContactMethods.All.Contains(method)) errors[LogContactPanel.MethodField] = "Choose how you contacted them";
        if (!ContactOutcomes.All.Contains(outcome)) errors[LogContactPanel.OutcomeField] = "Required";
        if (notes?.Length > 255) errors[LogContactPanel.NotesField] = "Use 255 characters or fewer";
        if (errors.Count > 0) return OperationResult.Invalid(errors);

        var log = new ContactLog
        {
            ClinicId = ClinicId,
            OwnerId = item.OwnerId,                      // null for a guest: never the guest's name or number
            PetId = item.PetId,
            AppointmentId = item.AppointmentId,
            VaccinationId = item.VaccinationId,
            BillId = item.BillId,
            Reason = item.Reason ?? ContactReasons.Other,
            Method = method,
            Outcome = outcome,
            Notes = string.IsNullOrWhiteSpace(notes) ? null : notes.Trim(),
            ContactedBy = _session.UserId
        };
        string who = item.IsGuest ? "a guest booking" : item.OwnerName;
        var audit = AuditLogger.Build(_session, AuditModules.FollowUp, AuditActions.Create,
            "Logged a contact with " + who + " (" + ContactReasons.Label(log.Reason).ToLowerInvariant() + ", " + method.ToLowerInvariant() + "): " + outcome + ".",
            AuditSeverity.Info, "ContactLog", null, item.IsGuest ? "Guest booking" : item.OwnerName);
        await _logs.InsertAsync(log, audit);

        int snooze = SettingsCache.GetInt(SettingKeys.CrmSnoozeDays);
        return OperationResult.Success(ContactOutcomes.HidesForWholeReason(outcome) || outcome == ContactOutcomes.Booked
            ? "Contact logged."
            : "Contact logged. Hidden from the list for " + snooze + (snooze == 1 ? " day." : " days."));
    }

    // Panels used here and on the Owner details page ------------------------------------------------------------------

    /// <summary>Opens Log contact in <paramref name="host"/>'s side panel; <paramref name="afterSave"/> refreshes the caller.</summary>
    public async Task OpenLogContactAsync(ModuleHostView host, FollowUpItem item, Func<string, Task> afterSave)
    {
        if (!CanLog) return;
        var panel = new LogContactPanel(item) { BookAvailable = Appointments?.CanManage == true };
        panel.CancelRequested += async (s, e) => await host.Panel.HideAsync();
        async Task<bool> SaveAsync()
        {
            var (method, outcome, notes) = panel.Read();
            panel.SetBusy(true);
            try
            {
                var result = await LogContactAsync(item, method, outcome, notes);
                if (!result.Ok) { panel.ShowResult(result); return false; }
                await host.Panel.HideAsync();
                await afterSave(result.Message);
                return true;
            }
            catch (SqlException) { panel.ShowResult(OperationResult.Fail(DatabaseError)); return false; }
            finally { panel.SetBusy(false); }
        }
        panel.SaveRequested += async (s, e) => await SaveAsync();
        // "Book appointment now": the contact is saved first, then the booking panel opens with the owner and pet.
        panel.BookNowRequested += async (s, e) => { if (await SaveAsync()) await BookAsync(host, item, () => afterSave(null)); };
        await host.Panel.ShowAsync(panel, LogContactPanel.PanelWidth);
    }

    /// <summary>The Appointments booking panel with the owner and pet filled in (vaccines: "Vaccination" and the vaccine).</summary>
    public async Task BookAsync(ModuleHostView host, FollowUpItem item, Func<Task> afterBooked)
    {
        if (Appointments?.CanManage != true) return;
        Owner owner = null;
        try { if (item.OwnerId is int ownerId) owner = await _owners.GetByIdAsync(ClinicId, ownerId); }
        catch (SqlException) { /* the form lets them pick the owner */ }
        string chip = item.Reason switch
        {
            ContactReasons.VaccineDue => "Vaccination",
            ContactReasons.MissedAppointment => "Follow-up",
            ContactReasons.Inactive => "Check-up",
            _ => null
        };
        string details = item.Reason == ContactReasons.VaccineDue ? "Due: " + item.VaccineName : null;
        int max = AppointmentFormData.ReasonMaxLength - "Vaccination: ".Length;
        if (details?.Length > max) details = details.Substring(0, max);
        await Appointments.OpenBookFormAsync(host, owner, item.PetId ?? 0, async _ => await afterBooked(), reasonChip: chip, reasonDetails: details);
    }

    // View --------------------------------------------------------------------------------------------------------------

    public View CreateView()
    {
        if (!CanView)
            return new Label { Text = "Follow-ups are for Cashier/Staff and clinic Administrators.", FontSize = 16, TextColor = ThemeResources.Color("BodyText"), Margin = new Thickness(40) };

        _host = new ModuleHostView();
        _host.Panel.DismissRequested += async (s, e) => await _host.Panel.HideAsync();
        _page = new FollowUpsPage(CanLog);
        _page.FiltersChanged += (s, e) => { _pageNo = 1; ShowList(); };
        _page.TabChanged += (s, e) => { _pageNo = 1; ShowList(); };
        _page.PageRequested += (s, p) => { _pageNo = p; ShowList(); };
        _page.LogRequested += async (s, item) => await OpenLogContactAsync(_host, item, AfterChangeAsync);
        _page.BookRequested += async (s, item) => await BookAsync(_host, item, async () => { _toast.Show("Appointment booked."); await LoadAsync(); });
        _page.OwnerSelected += (s, item) => { if (item.OwnerId is int id) OpenOwner?.Invoke(id); };
        _page.MenuRequested += (s, e) => _host.Menu.Show(e.Anchor, new List<MenuEntry>
        {
            new("Print reminder", "printer", () => _ = PrintVaccineReminderAsync(e.Item))
        });
        _page.PrintTomorrowRequested += async (s, e) => await PrintTomorrowAsync();
        _host.ShowPage(_page);
        _toast = new Toast();
        _ = LoadAsync();
        return new Grid { Children = { _host, _toast } };
    }

    private async Task AfterChangeAsync(string message)
    {
        if (!string.IsNullOrEmpty(message)) _toast.Show(message);
        await LoadAsync();
    }

    private async Task LoadAsync()
    {
        _page.ShowLoading();
        try
        {
            _all = await GetAllAsync();
            _page.ShowSummary(Summarize(_all));
            _page.ShowUpdated(DateTime.Now);
            ShowList();
        }
        catch (SqlException)
        {
            _page.ShowError(DatabaseError);
        }
    }

    private void ShowList()
    {
        bool filtered = _page.SearchText != null || _page.Species != null;
        _page.ShowItems(Filter(_all, _page.CurrentTab, _page.SearchText, _page.HideContacted, _page.Species), _pageNo, filtered);
    }

    // Printing ----------------------------------------------------------------------------------------------------------

    private async Task PrintTomorrowAsync()
    {
        try
        {
            var reminders = await GetTomorrowRemindersAsync();
            var clinic = await _clinics.GetByIdAsync(ClinicId);
            await OpenHtmlAsync("VetCare-tomorrows-reminders.html", FollowUpPrintDocument.BuildTomorrowList(reminders, clinic, DateTime.Now));
            await AuditLogger.LogAsync(_session, AuditModules.FollowUp, AuditActions.Print,
                "Printed tomorrow's reminder list (" + reminders.Count + (reminders.Count == 1 ? " owner)." : " owners)."), AuditSeverity.Info);
        }
        catch (SqlException) { _toast.Show("Can’t print right now. Check the connection."); }
    }

    private async Task PrintVaccineReminderAsync(FollowUpItem item)
    {
        try
        {
            var clinic = await _clinics.GetByIdAsync(ClinicId);
            await OpenHtmlAsync("VetCare-vaccine-reminder-" + item.VaccinationId + ".html", FollowUpPrintDocument.BuildVaccineReminder(item, clinic, DateTime.Now));
            await AuditLogger.LogAsync(_session, AuditModules.FollowUp, AuditActions.Print,
                "Printed a vaccine reminder for " + item.PetName + " (" + item.VaccineName + ").", AuditSeverity.Info, "Pet", item.PetId, item.PetName);
        }
        catch (SqlException) { _toast.Show("Can’t print right now. Check the connection."); }
    }

    private static async Task OpenHtmlAsync(string fileName, string html)
    {
        string path = Path.Combine(FileSystem.CacheDirectory, fileName);
        await File.WriteAllTextAsync(path, html);
        await Launcher.Default.OpenAsync(new OpenFileRequest("Print", new ReadOnlyFile(path)));
    }
}
