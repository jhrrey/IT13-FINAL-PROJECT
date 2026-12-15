using System.Data;
using System.Globalization;
using Microsoft.Data.SqlClient;
using VetCare.Helpers;
using VetCare.Models.Data;
using VetCare.Models.Entities;

namespace VetCare.Models.Repositories;

/// <summary>The settings the follow-up list follows (CRM features, section 2).</summary>
public sealed record FollowUpRules(int VaccineDueDays, int MissedWindowDays, int UnpaidAfterDays, int InactiveMonths, int SnoozeDays)
{
    public static FollowUpRules FromSettings() => new(
        VaccineScheduleHelper.DueSoonDays,
        SettingsCache.GetInt(SettingKeys.CrmMissedWindowDays),
        SettingsCache.GetInt(SettingKeys.CrmUnpaidAfterDays),
        SettingsCache.GetInt(SettingKeys.CrmInactiveMonths),
        SettingsCache.GetInt(SettingKeys.CrmSnoozeDays));
}

/// <summary>
/// All SQL for the CRM features: the <c>ContactLog</c> table (insert and read only, rule 6) and the follow-up list,
/// which is calculated from Vaccination, Appointment, Bill, Owner and Pet each time (rule 3: a row appears only while
/// its reason is still true). Every query is limited to one clinic (rule 2).
/// </summary>
public sealed class ContactLogRepository
{
    // Contact logs -------------------------------------------------------------------------------------------------

    /// <param name="audit">Saved in the same transaction as the log (Audit trail).</param>
    public async Task<int> InsertAsync(ContactLog log, AuditEntry audit = null)
    {
        const string sql = @"
INSERT INTO ContactLog (ClinicID, OwnerID, PetID, AppointmentID, VaccinationID, BillID, Reason, Method, Outcome, Notes, ContactedBy, ContactedAt, SyncStatus)
VALUES (@C, @O, @P, @A, @V, @B, @Reason, @Method, @Outcome, @Notes, @By, GETDATE(), 'Synced');
SELECT CAST(SCOPE_IDENTITY() AS int);";
        await using var connection = await Database.OpenAsync();
        await using var tx = (SqlTransaction)await connection.BeginTransactionAsync();
        try
        {
            int id;
            await using (var c = new SqlCommand(sql, connection, tx))
            {
                c.Parameters.AddWithValue("@C", log.ClinicId);
                c.Parameters.AddWithValue("@O", (object)log.OwnerId ?? DBNull.Value);
                c.Parameters.AddWithValue("@P", (object)log.PetId ?? DBNull.Value);
                c.Parameters.AddWithValue("@A", (object)log.AppointmentId ?? DBNull.Value);
                c.Parameters.AddWithValue("@V", (object)log.VaccinationId ?? DBNull.Value);
                c.Parameters.AddWithValue("@B", (object)log.BillId ?? DBNull.Value);
                c.Parameters.AddWithValue("@Reason", log.Reason);
                c.Parameters.AddWithValue("@Method", log.Method);
                c.Parameters.AddWithValue("@Outcome", log.Outcome);
                c.Parameters.AddWithValue("@Notes", string.IsNullOrWhiteSpace(log.Notes) ? DBNull.Value : log.Notes.Trim());
                c.Parameters.AddWithValue("@By", log.ContactedBy);
                id = (int)await c.ExecuteScalarAsync();
            }
            if (audit != null)
            {
                audit.EntityId = id;
                await AuditRepository.InsertAsync(audit, connection, tx);
            }
            await tx.CommitAsync();
            log.ContactId = id;
            return id;
        }
        catch
        {
            await tx.RollbackAsync();
            throw;
        }
    }

    /// <summary>The owner's contact history, newest first (Owner details → Contact history).</summary>
    public async Task<IReadOnlyList<ContactLog>> GetHistoryAsync(int clinicId, int ownerId)
    {
        const string sql = @"
SELECT l.ContactID, l.OwnerID, l.PetID, l.AppointmentID, l.VaccinationID, l.BillID, l.Reason, l.Method, l.Outcome, l.Notes,
       l.ContactedBy, l.ContactedAt, l.SyncStatus, u.FirstName, u.LastName, p.PetName
FROM ContactLog l
JOIN [User] u ON u.UserID = l.ContactedBy
LEFT JOIN Pet p ON p.PetID = l.PetID
WHERE l.ClinicID = @C AND l.OwnerID = @O AND l.IsDeleted = 0
ORDER BY l.ContactedAt DESC, l.ContactID DESC;";
        await using var connection = await Database.OpenAsync();
        await using var command = new SqlCommand(sql, connection);
        command.Parameters.AddWithValue("@C", clinicId);
        command.Parameters.AddWithValue("@O", ownerId);
        var list = new List<ContactLog>();
        await using var r = await command.ExecuteReaderAsync();
        while (await r.ReadAsync())
        {
            int? I(int i) => r.IsDBNull(i) ? null : r.GetInt32(i);
            list.Add(new ContactLog
            {
                ContactId = r.GetInt32(0),
                ClinicId = clinicId,
                OwnerId = I(1),
                PetId = I(2),
                AppointmentId = I(3),
                VaccinationId = I(4),
                BillId = I(5),
                Reason = r.GetString(6),
                Method = r.GetString(7),
                Outcome = r.GetString(8),
                Notes = r.IsDBNull(9) ? null : r.GetString(9),
                ContactedBy = r.GetInt32(10),
                ContactedAt = r.GetDateTime(11),
                SyncStatus = r.GetString(12),
                ContactedByName = PersonName.Join(r.GetString(13), r.GetString(14)),
                PetName = r.IsDBNull(15) ? null : r.GetString(15)
            });
        }
        return list;
    }

    // The follow-up list --------------------------------------------------------------------------------------------

    /// <summary>
    /// Every follow-up whose reason is still true today, with its latest contact and whether rule 4 hides it.
    /// Overdue vaccines first, then by date.
    /// </summary>
    public async Task<IReadOnlyList<FollowUpItem>> GetFollowUpsAsync(int clinicId, DateTime today, FollowUpRules rules)
    {
        var items = new List<FollowUpItem>();
        await using var connection = await Database.OpenAsync();
        items.AddRange(await VaccinesAsync(connection, clinicId, today, rules));
        items.AddRange(await RemindersAsync(connection, clinicId, today));
        items.AddRange(await MissedAsync(connection, clinicId, today, rules));
        items.AddRange(await UnpaidAsync(connection, clinicId, today, rules));
        items.AddRange(await InactiveAsync(connection, clinicId, today, rules));
        await ApplyContactsAsync(connection, clinicId, today, rules, items);
        return items;
    }

    private static readonly CultureInfo En = CultureInfo.InvariantCulture;

    private static string Plural(int n, string one) => n + " " + one + (n == 1 ? "" : "s");

    /// <summary>A vaccine due within the "Due soon" window or overdue (latest dose per vaccine), unless already booked.</summary>
    private static async Task<List<FollowUpItem>> VaccinesAsync(SqlConnection connection, int clinicId, DateTime today, FollowUpRules rules)
    {
        const string sql = @"
WITH Latest AS (
    SELECT v.*, ROW_NUMBER() OVER (PARTITION BY v.PetID, v.MedicineID ORDER BY v.DateGiven DESC, v.VaccinationID DESC) AS rn
    FROM Vaccination v WHERE v.IsDeleted = 0
)
SELECT v.VaccinationID, v.NextDueDate, m.MedicineName, p.PetID, p.PetName, p.Species, o.OwnerID, o.FirstName, o.LastName, o.ContactNo
FROM Latest v
JOIN Medicine m ON m.MedicineID = v.MedicineID
JOIN Pet p ON p.PetID = v.PetID AND p.IsDeleted = 0
JOIN Owner o ON o.OwnerID = p.OwnerID AND o.ClinicID = @C AND o.IsDeleted = 0
WHERE v.rn = 1 AND v.NextDueDate IS NOT NULL AND v.NextDueDate <= @DueBy
  AND NOT EXISTS (SELECT 1 FROM Appointment a WHERE a.PetID = p.PetID AND a.IsDeleted = 0
                  AND a.Status IN ('Scheduled', 'Checked In', 'In Consultation') AND a.AppointmentDate >= @Today);";
        await using var c = new SqlCommand(sql, connection);
        c.Parameters.AddWithValue("@C", clinicId);
        c.Parameters.Add(new SqlParameter("@Today", SqlDbType.Date) { Value = today.Date });
        c.Parameters.Add(new SqlParameter("@DueBy", SqlDbType.Date) { Value = today.Date.AddDays(rules.VaccineDueDays) });
        var list = new List<FollowUpItem>();
        await using var r = await c.ExecuteReaderAsync();
        while (await r.ReadAsync())
        {
            var due = r.GetDateTime(1).Date;
            int days = (due - today.Date).Days;
            string vaccine = r.GetString(2);
            list.Add(new FollowUpItem
            {
                Reason = ContactReasons.VaccineDue,
                VaccinationId = r.GetInt32(0),
                DueDate = due,
                VaccineName = vaccine,
                PetId = r.GetInt32(3),
                PetName = r.GetString(4),
                Species = r.GetString(5),
                OwnerId = r.GetInt32(6),
                OwnerName = PersonName.Join(r.GetString(7), r.GetString(8)),
                ContactNo = r.GetString(9),
                Urgent = days < 0,
                Details = days < 0 ? vaccine + " · " : vaccine + " due " + due.ToString("MMM dd", En) + " · ",
                DetailsStrong = days < 0 ? Plural(-days, "day") + " overdue" : days == 0 ? "due today" : Plural(days, "day") + " left",
                SortDate = due
            });
        }
        return list;
    }

    /// <summary>Scheduled appointments tomorrow (registered and guest bookings): a reminder call or text.</summary>
    private static async Task<List<FollowUpItem>> RemindersAsync(SqlConnection connection, int clinicId, DateTime today)
    {
        const string sql = @"
SELECT a.AppointmentID, a.AppointmentDate, a.AppointmentTime, a.Reason, v.FirstName, v.LastName,
       p.PetID, p.PetName, p.Species, o.OwnerID, o.FirstName, o.LastName, o.ContactNo,
       a.GuestOwnerName, a.GuestContactNo, a.GuestPetName, a.GuestSpecies
FROM Appointment a
JOIN [User] v ON v.UserID = a.VetID
LEFT JOIN Pet p ON p.PetID = a.PetID
LEFT JOIN Owner o ON o.OwnerID = p.OwnerID
WHERE a.ClinicID = @C AND a.IsDeleted = 0 AND a.Status = 'Scheduled' AND a.AppointmentDate = @Tomorrow
  AND (a.PetID IS NULL OR (p.IsDeleted = 0 AND o.IsDeleted = 0));";
        await using var c = new SqlCommand(sql, connection);
        c.Parameters.AddWithValue("@C", clinicId);
        c.Parameters.Add(new SqlParameter("@Tomorrow", SqlDbType.Date) { Value = today.Date.AddDays(1) });
        var list = new List<FollowUpItem>();
        await using var r = await c.ExecuteReaderAsync();
        while (await r.ReadAsync())
        {
            var item = AppointmentItem(r, ContactReasons.Reminder);
            if (item == null) continue;
            item.Details = "Tomorrow " + TimeSlotHelper.Format(r.GetTimeSpan(2)) + " · ";
            item.DetailsStrong = r.GetString(3) + " with Dr. " + PersonName.Join(r.GetString(4), r.GetString(5));
            list.Add(item);
        }
        return list;
    }

    /// <summary>No-shows within the missed window, unless the pet already has a new booking. Guests need their number still kept.</summary>
    private static async Task<List<FollowUpItem>> MissedAsync(SqlConnection connection, int clinicId, DateTime today, FollowUpRules rules)
    {
        const string sql = @"
SELECT a.AppointmentID, a.AppointmentDate, a.AppointmentTime, a.Reason, v.FirstName, v.LastName,
       p.PetID, p.PetName, p.Species, o.OwnerID, o.FirstName, o.LastName, o.ContactNo,
       a.GuestOwnerName, a.GuestContactNo, a.GuestPetName, a.GuestSpecies
FROM Appointment a
JOIN [User] v ON v.UserID = a.VetID
LEFT JOIN Pet p ON p.PetID = a.PetID
LEFT JOIN Owner o ON o.OwnerID = p.OwnerID
WHERE a.ClinicID = @C AND a.IsDeleted = 0 AND a.Status = 'No-show'
  AND a.AppointmentDate >= @From AND a.AppointmentDate <= @Today
  AND (a.PetID IS NULL OR (p.IsDeleted = 0 AND o.IsDeleted = 0
       AND NOT EXISTS (SELECT 1 FROM Appointment n WHERE n.PetID = a.PetID AND n.IsDeleted = 0
                       AND n.Status IN ('Scheduled', 'Checked In', 'In Consultation', 'Completed') AND n.AppointmentDate >= a.AppointmentDate
                       AND n.AppointmentID <> a.AppointmentID)));";
        await using var c = new SqlCommand(sql, connection);
        c.Parameters.AddWithValue("@C", clinicId);
        c.Parameters.Add(new SqlParameter("@Today", SqlDbType.Date) { Value = today.Date });
        c.Parameters.Add(new SqlParameter("@From", SqlDbType.Date) { Value = today.Date.AddDays(-rules.MissedWindowDays) });
        var list = new List<FollowUpItem>();
        await using var r = await c.ExecuteReaderAsync();
        while (await r.ReadAsync())
        {
            var item = AppointmentItem(r, ContactReasons.MissedAppointment);
            if (item == null) continue;
            var when = r.GetDateTime(1).Date + r.GetTimeSpan(2);
            item.Details = string.Empty;
            item.DetailsStrong = "Missed " + when.ToString("MMM dd", En) + ", " + TimeSlotHelper.Format(r.GetTimeSpan(2));
            list.Add(item);
        }
        return list;
    }

    /// <summary>A registered pet's appointment, or a guest's (name and number from the booking); null when a guest's number was cleared.</summary>
    private static FollowUpItem AppointmentItem(SqlDataReader r, string reason)
    {
        var when = r.GetDateTime(1).Date + r.GetTimeSpan(2);
        bool guest = r.IsDBNull(6);
        if (guest && r.IsDBNull(14)) return null;   // guest info already cleared (rule 5)
        return new FollowUpItem
        {
            Reason = reason,
            AppointmentId = r.GetInt32(0),
            SortDate = when,
            PetId = guest ? null : r.GetInt32(6),
            PetName = guest ? (r.IsDBNull(15) ? "Guest pet" : r.GetString(15)) : r.GetString(7),
            Species = guest ? (r.IsDBNull(16) ? null : r.GetString(16)) : r.GetString(8),
            OwnerId = guest ? null : r.GetInt32(9),
            OwnerName = guest ? (r.IsDBNull(13) ? "Guest" : r.GetString(13)) : PersonName.Join(r.GetString(10), r.GetString(11)),
            ContactNo = guest ? r.GetString(14) : r.GetString(12)
        };
    }

    /// <summary>Unpaid or partly paid bills older than the "unpaid after" days, with the balance left.</summary>
    private static async Task<List<FollowUpItem>> UnpaidAsync(SqlConnection connection, int clinicId, DateTime today, FollowUpRules rules)
    {
        const string sql = @"
SELECT b.BillID, b.BillNo, b.BillDate, b.TotalAmount - ISNULL((SELECT SUM(pm.AmountPaid) FROM Payment pm WHERE pm.BillID = b.BillID AND pm.IsDeleted = 0), 0),
       p.PetID, p.PetName, p.Species, o.OwnerID, o.FirstName, o.LastName, o.ContactNo
FROM Bill b
JOIN Owner o ON o.OwnerID = b.OwnerID AND o.IsDeleted = 0
JOIN Appointment a ON a.AppointmentID = b.AppointmentID
LEFT JOIN Pet p ON p.PetID = a.PetID
WHERE b.ClinicID = @C AND b.IsDeleted = 0 AND b.Status IN ('Unpaid', 'Partial') AND b.BillDate < @Before;";
        await using var c = new SqlCommand(sql, connection);
        c.Parameters.AddWithValue("@C", clinicId);
        c.Parameters.Add(new SqlParameter("@Before", SqlDbType.DateTime) { Value = today.Date.AddDays(-rules.UnpaidAfterDays + 1) });
        var list = new List<FollowUpItem>();
        await using var r = await c.ExecuteReaderAsync();
        while (await r.ReadAsync())
        {
            decimal balance = r.GetDecimal(3);
            if (balance <= 0) continue;
            var billed = r.GetDateTime(2);
            int days = (today.Date - billed.Date).Days;
            list.Add(new FollowUpItem
            {
                Reason = ContactReasons.UnpaidBalance,
                BillId = r.GetInt32(0),
                SortDate = billed,
                PetId = r.IsDBNull(4) ? null : r.GetInt32(4),
                PetName = r.IsDBNull(5) ? null : r.GetString(5),
                Species = r.IsDBNull(6) ? null : r.GetString(6),
                OwnerId = r.GetInt32(7),
                OwnerName = PersonName.Join(r.GetString(8), r.GetString(9)),
                ContactNo = r.GetString(10),
                Details = (r.IsDBNull(1) ? "Bill #" + r.GetInt32(0) : r.GetString(1)) + " · ",
                DetailsStrong = "Balance " + CurrencyHelper.Peso(balance) + " · " + Plural(days, "day")
            });
        }
        return list;
    }

    /// <summary>
    /// Owners with pets but no completed visit for the "Not seen" months (or never, if registered before that),
    /// and nothing booked.
    /// </summary>
    private static async Task<List<FollowUpItem>> InactiveAsync(SqlConnection connection, int clinicId, DateTime today, FollowUpRules rules)
    {
        const string sql = @"
SELECT o.OwnerID, o.FirstName, o.LastName, o.ContactNo, o.DateRegistered, x.LastVisit,
       (SELECT COUNT(*) FROM Pet p WHERE p.OwnerID = o.OwnerID AND p.IsDeleted = 0),
       (SELECT TOP 1 p.PetID FROM Pet p WHERE p.OwnerID = o.OwnerID AND p.IsDeleted = 0 ORDER BY p.PetID),
       (SELECT TOP 1 p.PetName FROM Pet p WHERE p.OwnerID = o.OwnerID AND p.IsDeleted = 0 ORDER BY p.PetID),
       (SELECT TOP 1 p.Species FROM Pet p WHERE p.OwnerID = o.OwnerID AND p.IsDeleted = 0 ORDER BY p.PetID)
FROM Owner o
OUTER APPLY (SELECT MAX(a.AppointmentDate) AS LastVisit FROM Appointment a JOIN Pet p ON p.PetID = a.PetID
             WHERE p.OwnerID = o.OwnerID AND a.IsDeleted = 0 AND a.Status = 'Completed') x
WHERE o.ClinicID = @C AND o.IsDeleted = 0
  AND EXISTS (SELECT 1 FROM Pet p WHERE p.OwnerID = o.OwnerID AND p.IsDeleted = 0)
  AND ISNULL(x.LastVisit, o.DateRegistered) < @Cutoff
  AND NOT EXISTS (SELECT 1 FROM Appointment a JOIN Pet p ON p.PetID = a.PetID WHERE p.OwnerID = o.OwnerID AND a.IsDeleted = 0
                  AND a.Status IN ('Scheduled', 'Checked In', 'In Consultation') AND a.AppointmentDate >= @Today);";
        await using var c = new SqlCommand(sql, connection);
        c.Parameters.AddWithValue("@C", clinicId);
        c.Parameters.Add(new SqlParameter("@Today", SqlDbType.Date) { Value = today.Date });
        c.Parameters.Add(new SqlParameter("@Cutoff", SqlDbType.DateTime) { Value = today.Date.AddMonths(-rules.InactiveMonths) });
        var list = new List<FollowUpItem>();
        await using var r = await c.ExecuteReaderAsync();
        while (await r.ReadAsync())
        {
            DateTime? last = r.IsDBNull(5) ? null : r.GetDateTime(5);
            int pets = r.GetInt32(6);
            list.Add(new FollowUpItem
            {
                Reason = ContactReasons.Inactive,
                OwnerId = r.GetInt32(0),
                OwnerName = PersonName.Join(r.GetString(1), r.GetString(2)),
                ContactNo = r.GetString(3),
                PetId = pets == 1 ? r.GetInt32(7) : null,
                PetName = pets == 1 ? r.GetString(8) : r.GetString(8) + " +" + (pets - 1),
                Species = pets == 1 ? r.GetString(9) : null,
                SortDate = last ?? r.GetDateTime(4),
                Details = string.Empty,
                DetailsStrong = last == null ? "No visit yet · client since " + r.GetDateTime(4).ToString("MMM yyyy", En) : "Last visit " + last.Value.ToString("MMM yyyy", En)
            });
        }
        return list;
    }

    /// <summary>
    /// Last contacted, and rule 4: hidden for the snooze days after any contact; "Wrong number" and "Reached - declined"
    /// hide the row while its reason lasts (a "Not seen" owner: for the Not seen months).
    /// </summary>
    private static async Task ApplyContactsAsync(SqlConnection connection, int clinicId, DateTime today, FollowUpRules rules, List<FollowUpItem> items)
    {
        if (items.Count == 0) return;
        const string sql = @"
SELECT Reason, OwnerID, AppointmentID, VaccinationID, BillID, Outcome, ContactedAt
FROM ContactLog WHERE ClinicID = @C AND IsDeleted = 0 AND ContactedAt >= @Since;";
        await using var c = new SqlCommand(sql, connection);
        c.Parameters.AddWithValue("@C", clinicId);
        c.Parameters.Add(new SqlParameter("@Since", SqlDbType.DateTime) { Value = today.Date.AddMonths(-Math.Max(rules.InactiveMonths, 12) - 1) });
        var logs = new List<(string Key, string Outcome, DateTime At)>();
        await using (var r = await c.ExecuteReaderAsync())
        {
            while (await r.ReadAsync())
            {
                string reason = r.GetString(0);
                string key = reason switch
                {
                    ContactReasons.VaccineDue when !r.IsDBNull(3) => "V" + r.GetInt32(3),
                    ContactReasons.UnpaidBalance when !r.IsDBNull(4) => "B" + r.GetInt32(4),
                    ContactReasons.Inactive when !r.IsDBNull(1) => "O" + r.GetInt32(1),
                    ContactReasons.Reminder or ContactReasons.MissedAppointment when !r.IsDBNull(2) => "A" + r.GetInt32(2),
                    _ => null
                };
                if (key != null) logs.Add((reason + ":" + key, r.GetString(5), r.GetDateTime(6)));
            }
        }
        var byKey = logs.GroupBy(l => l.Key).ToDictionary(g => g.Key, g => g.OrderByDescending(x => x.At).ToList());
        var snoozeFrom = today.Date.AddDays(-(rules.SnoozeDays - 1));
        var inactiveFrom = today.Date.AddMonths(-rules.InactiveMonths);
        foreach (var item in items)
        {
            if (!byKey.TryGetValue(item.Reason + ":" + item.Key, out var mine)) continue;
            item.LastContactedAt = mine[0].At;
            item.LastOutcome = mine[0].Outcome;
            bool recent = mine[0].At >= snoozeFrom;
            bool closed = mine.Any(l => ContactOutcomes.HidesForWholeReason(l.Outcome) && (item.Reason != ContactReasons.Inactive || l.At >= inactiveFrom));
            item.Snoozed = recent || closed;
        }
    }
}
