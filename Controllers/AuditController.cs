using System.Globalization;
using System.Text;
using Microsoft.Data.SqlClient;
using QuestPDF.Fluent;
using QuestPDF.Helpers;
using VetCare.Helpers;
using VetCare.Models;
using VetCare.Models.Entities;
using VetCare.Models.Repositories;
using VetCare.Views.Controls;
using VetCare.Views.Shared;
using PdfColors = QuestPDF.Helpers.Colors;

namespace VetCare.Controllers;

/// <summary>
/// Audit trail (Tasks/VetCare_Audit_Trail_Module.md). Read-only: entries are written by <see cref="AuditLogger"/>.
///  1. nothing here edits or deletes an entry (only the retention cleanup removes old ones, rule 9);
///  3. the Administrator sees only their clinic;
///  4. the Super Admin sees platform events only (no owner, pet, medical or money details);
///  5. other roles have no access;
///  8. exports are logged; 10. viewing is not.
/// </summary>
public sealed class AuditController
{
    private const string DatabaseError = "Can’t reach the VetCare database. Check your connection and try again.";
    private const string CleanupDayKey = "audit-cleanup-day";

    private readonly UserSession _session;
    private readonly AuditRepository _audit;
    private readonly ClinicRepository _clinics;

    private ModuleHostView _host;
    private AuditTrailPage _page;
    private Toast _toast;
    private int _pageNo = 1;

    public AuditController(UserSession session, AuditRepository audit, ClinicRepository clinics)
    {
        _session = session;
        _audit = audit;
        _clinics = clinics;
    }

    /// <summary>"user:{id}" (View activity), "critical" (the bell).</summary>
    public string StartIntent { get; set; }

    // Rules -----------------------------------------------------------------------------------------------------

    public bool Allowed => !_session.IsGuest && (_session.IsSuperAdmin || (_session.IsAdministrator && _session.ClinicId != null));

    private AuditScope Scope => _session.IsSuperAdmin ? new AuditScope(null, true) : new AuditScope(_session.ClinicId, false);

    // Data methods (section 7) ------------------------------------------------------------------------------------

    public Task<PagedResult<AuditEntry>> GetAuditLogsAsync(AuditQuery query) =>
        Allowed ? _audit.SearchAsync(Scope, query) : Task.FromResult(new PagedResult<AuditEntry>(Array.Empty<AuditEntry>(), 0, 1, query.PageSize));

    /// <summary>The entry, or null when it is outside the signed-in user's scope.</summary>
    public async Task<AuditEntry> GetAuditDetailAsync(long auditId)
    {
        if (!Allowed) return null;
        var e = await _audit.GetByIdAsync(auditId);
        if (e == null) return null;
        bool visible = Scope.Platform ? e.IsPlatform || e.ClinicId == null : e.ClinicId == _session.ClinicId;
        return visible ? e : null;
    }

    public Task<AuditSummary> GetSummaryAsync() => _audit.GetSummaryAsync(Scope, DateTime.Today);

    public Task<PagedResult<AuditEntry>> GetUserActivityAsync(int userId, DateTime from, DateTime to) =>
        GetAuditLogsAsync(new AuditQuery { UserId = userId, From = from, To = to });

    /// <summary>Critical events since the user last opened the bell (rule 7).</summary>
    public Task<IReadOnlyList<AuditEntry>> GetUnreadCriticalAsync(int top = 50) =>
        Allowed ? _audit.GetUnreadCriticalAsync(Scope, _session.UserId, top) : Task.FromResult<IReadOnlyList<AuditEntry>>(Array.Empty<AuditEntry>());

    public Task MarkSeenAsync() => _audit.MarkSeenAsync(_session.UserId);

    /// <summary>Rule 9: once a day, removes entries past Retention.AuditLogDays (Critical: twice as long). Logged.</summary>
    public async Task CleanupOldLogsAsync()
    {
        string today = DateTime.Today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        if (Preferences.Default.Get(CleanupDayKey, string.Empty) == today) return;
        try
        {
            int days = Math.Max(90, SettingsCache.GetInt(SettingKeys.AuditLogDays));
            int removed = await _audit.CleanupAsync(days);
            Preferences.Default.Set(CleanupDayKey, today);
            if (removed > 0)
                await AuditLogger.LogAsync(_session, AuditModules.Audit, AuditActions.Cleanup,
                    "Removed " + removed + (removed == 1 ? " audit entry" : " audit entries") + " older than " + days + " days (Critical: " + days * 2 + " days).",
                    AuditSeverity.Info, platform: true);
        }
        catch (SqlException) { /* tried again next time */ }
    }

    /// <summary>Saves the filtered events (up to 10,000) as CSV or PDF under Documents\VetCare Reports. Logged (rule 8).</summary>
    public async Task<string> ExportAuditLogsAsync(AuditQuery query, string format)
    {
        if (!Allowed) return null;
        var all = new List<AuditEntry>();
        var q = Copy(query);
        q.PageSize = 500;
        for (q.Page = 1; all.Count < 10000; q.Page++)
        {
            var page = await _audit.SearchAsync(Scope, q);
            all.AddRange(page.Items);
            if (page.Items.Count < q.PageSize) break;
        }

        string name = "Audit-trail_" + query.From.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + "_" + query.To.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        string path = Path.Combine(ExportHelper.ExportFolder(), name + (format == "pdf" ? ".pdf" : ".csv"));
        string scopeName = Scope.Platform ? "VetCare platform" : _session.ClinicName ?? "Clinic";
        await Task.Run(() =>
        {
            if (format == "pdf") WritePdf(path, all, query, scopeName, Scope.Platform);
            else File.WriteAllText(path, Csv(all, Scope.Platform), new UTF8Encoding(true));
        });

        await AuditLogger.LogAsync(_session, AuditModules.Audit, AuditActions.Export,
            "Exported " + all.Count + " audit " + (all.Count == 1 ? "entry" : "entries") + " (" + DateRangeHelper.Label(query.From, query.To) + ") as " + (format == "pdf" ? "PDF." : "CSV."),
            AuditSeverity.Important, platform: Scope.Platform);
        return path;
    }

    private static AuditQuery Copy(AuditQuery q) => new()
    {
        From = q.From, To = q.To, UserId = q.UserId, ClinicId = q.ClinicId, Module = q.Module, Action = q.Action,
        Severity = q.Severity, Search = q.Search, Tab = q.Tab, Page = 1, PageSize = q.PageSize
    };

    private static string Csv(IReadOnlyList<AuditEntry> rows, bool platform)
    {
        static string F(string v) => v == null ? string.Empty : v.IndexOfAny(new[] { ',', '"', '\n', '\r' }) >= 0 ? "\"" + v.Replace("\"", "\"\"") + "\"" : v;
        var sb = new StringBuilder();
        sb.AppendLine(string.Join(",", new[] { "Date & time", "User", "Role" }.Concat(platform ? new[] { "Clinic" } : Array.Empty<string>())
            .Concat(new[] { "Module", "Action", "Record", "Record ID", "Summary", "Severity", "Device", "Changed fields" })));
        foreach (var e in rows)
        {
            var cells = new List<string> { e.OccurredAt.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture), e.UserName, e.RoleName };
            if (platform) cells.Add(e.ClinicName);
            cells.AddRange(new[]
            {
                AuditModules.Label(e.Module), AuditActions.Label(e.Action), e.EntityLabel, e.EntityId?.ToString(CultureInfo.InvariantCulture),
                e.Summary, e.Severity, e.DeviceName, AuditLogger.ChangedList(e.NewValues ?? e.OldValues)
            });
            sb.AppendLine(string.Join(",", cells.Select(F)));
        }
        return sb.ToString();
    }

    private static void WritePdf(string path, IReadOnlyList<AuditEntry> rows, AuditQuery q, string scopeName, bool platform)
    {
        Document.Create(document => document.Page(page =>
        {
            page.Size(PageSizes.A4.Landscape());
            page.Margin(28);
            page.DefaultTextStyle(t => t.FontSize(8).FontColor(PdfColors.Black));
            page.Header().PaddingBottom(8).BorderBottom(1).BorderColor(PdfColors.Grey.Medium).Row(row =>
            {
                row.RelativeItem().Column(c =>
                {
                    c.Item().Text("Audit trail").Bold().FontSize(14);
                    c.Item().Text(scopeName);
                });
                row.RelativeItem().AlignRight().Column(c =>
                {
                    c.Item().AlignRight().Text(DateRangeHelper.Label(q.From, q.To));
                    c.Item().AlignRight().Text(rows.Count + (rows.Count == 1 ? " entry" : " entries") + " · Generated " + DateTime.Now.ToString("MMM d, yyyy h:mm tt", CultureInfo.InvariantCulture))
                        .FontSize(7.5f).FontColor(PdfColors.Grey.Darken2);
                });
            });
            page.Content().PaddingTop(10).Table(table =>
            {
                table.ColumnsDefinition(c =>
                {
                    c.ConstantColumn(78); c.RelativeColumn(1.3f);
                    if (platform) c.RelativeColumn(1.1f);
                    c.ConstantColumn(62); c.ConstantColumn(62); c.RelativeColumn(1.3f); c.RelativeColumn(3); c.ConstantColumn(52);
                });
                var titles = new List<string> { "Date & time", "User" };
                if (platform) titles.Add("Clinic");
                titles.AddRange(new[] { "Module", "Action", "Record", "Summary", "Severity" });
                table.Header(h =>
                {
                    foreach (var t in titles)
                        h.Cell().Background(PdfColors.Grey.Lighten3).BorderBottom(1).BorderColor(PdfColors.Grey.Medium).Padding(3).Text(t).Bold();
                });
                foreach (var e in rows)
                {
                    bool critical = e.Severity == AuditSeverity.Critical;
                    void Cell(string text, bool bold = false)
                    {
                        var cell = table.Cell().BorderBottom(0.5f).BorderColor(PdfColors.Grey.Lighten2).Padding(3);
                        if (critical) cell = cell.Background("#FDECEC");
                        var t = cell.Text(text ?? "—");
                        if (bold) t.Bold();
                    }
                    Cell(e.OccurredAt.ToString("MMM d, yyyy h:mm tt", CultureInfo.InvariantCulture));
                    Cell((e.UserName ?? "Unknown") + (e.RoleName == null ? "" : "\n" + e.RoleName));
                    if (platform) Cell(e.ClinicName ?? "Platform");
                    Cell(AuditModules.Label(e.Module));
                    Cell(AuditActions.Label(e.Action));
                    Cell(e.EntityLabel);
                    Cell(e.Summary);
                    Cell(e.Severity, bold: critical);
                }
            });
            page.Footer().Row(row =>
            {
                row.RelativeItem().Text("VetCare – audit entries can't be edited or deleted.").FontSize(7.5f).FontColor(PdfColors.Grey.Darken2);
                row.RelativeItem().AlignRight().Text(t =>
                {
                    t.DefaultTextStyle(s => s.FontSize(7.5f).FontColor(PdfColors.Grey.Darken2));
                    t.Span("Page ");
                    t.CurrentPageNumber();
                    t.Span(" of ");
                    t.TotalPages();
                });
            });
        })).GeneratePdf(path);
    }

    // View --------------------------------------------------------------------------------------------------------

    public View CreateView()
    {
        _page = new AuditTrailPage(_session.IsSuperAdmin);
        if (!Allowed)
        {
            _page.ShowNoAccess();
            return _page;
        }

        _host = new ModuleHostView();
        _host.Panel.DismissRequested += async (s, e) => await _host.Panel.HideAsync();
        _page.FiltersChanged += async (s, e) => { _pageNo = 1; await LoadAsync(); };
        _page.TabChanged += async (s, e) => { _pageNo = 1; await LoadAsync(); };
        _page.PageRequested += async (s, p) => { _pageNo = p; await LoadAsync(); };
        _page.EntrySelected += async (s, e) => await OpenDetailAsync(e.AuditId);
        _page.ExportRequested += (s, anchor) => _host.Menu.Show(anchor, new List<MenuEntry>
        {
            new("Export as CSV", "file-spreadsheet", () => _ = ExportAsync("csv")),
            new("Export as PDF", "file-down", () => _ = ExportAsync("pdf"))
        });
        _host.ShowPage(_page);
        _toast = new Toast();
        _ = StartAsync();
        return new Grid { Children = { _host, _toast } };
    }

    private async Task StartAsync()
    {
        await CleanupOldLogsAsync();
        (int, string)? keepUser = null;
        string intent = StartIntent ?? string.Empty;
        if (intent.StartsWith("user:", StringComparison.Ordinal) && int.TryParse(intent[5..], out int userId))
        {
            string name = null;
            try { name = (await new UserRepository().GetByIdAsync(userId))?.FullName; } catch (SqlException) { }
            keepUser = (userId, name ?? "User " + userId);
            await RefreshPickersAsync(keepUser);
            _page.Preset(userId: userId, days: 30);
        }
        else
        {
            await RefreshPickersAsync(null);
            if (intent == "critical")
            {
                _page.Preset(tab: AuditTrailPage.CriticalTab);
                try { await MarkSeenAsync(); } catch (SqlException) { }
            }
        }
        await RefreshSummaryAsync();
        await LoadAsync();
    }

    private async Task RefreshPickersAsync((int Id, string Name)? keepUser)
    {
        try
        {
            var users = await _audit.GetUsersAsync(Scope);
            var clinics = _session.IsSuperAdmin ? (await _clinics.GetAllAsync()).ToList() : new List<Clinic>();
            _page.SetPickers(users, clinics, keepUser);
        }
        catch (SqlException) { /* the filters stay at "All" */ }
    }

    private async Task RefreshSummaryAsync()
    {
        try { _page.ShowSummary(await GetSummaryAsync()); }
        catch (SqlException) { _page.ShowSummary(null); }
    }

    private async Task LoadAsync()
    {
        _page.ShowLoading();
        try
        {
            _page.ShowEntries(await GetAuditLogsAsync(_page.ReadQuery(_pageNo)), Math.Max(90, SettingsCache.GetInt(SettingKeys.AuditLogDays)));
        }
        catch (SqlException)
        {
            _page.ShowError(DatabaseError);
        }
    }

    private async Task OpenDetailAsync(long auditId)
    {
        AuditEntry entry;
        try { entry = await GetAuditDetailAsync(auditId); }
        catch (SqlException) { _page.ShowError(DatabaseError); return; }
        if (entry == null) return;
        var drawer = new AuditDetailDrawer(entry, _session.IsSuperAdmin);
        drawer.CloseRequested += async (s, e) => await _host.Panel.HideAsync();
        await _host.Panel.ShowAsync(drawer, AuditDetailDrawer.PanelWidth);
    }

    private async Task ExportAsync(string format)
    {
        try
        {
            string path = await ExportAuditLogsAsync(_page.ReadQuery(1), format);
            if (path == null) return;
            _toast.Show("Saved to Documents\\VetCare Reports\\" + Path.GetFileName(path));
            await Launcher.Default.OpenAsync(new OpenFileRequest("Open", new ReadOnlyFile(path)));
        }
        catch (SqlException)
        {
            await _host.Dialog.ShowConfirmAsync("Can’t export right now", DatabaseError, "OK", danger: false, icon: "circle-alert", showCancel: false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            await _host.Dialog.ShowConfirmAsync("Can’t save the file", "Close the file if it's open in another program, then try again. (" + ex.Message + ")",
                "OK", danger: false, icon: "circle-alert", showCancel: false);
        }
    }
}
