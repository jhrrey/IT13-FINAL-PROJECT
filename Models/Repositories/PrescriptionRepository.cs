using System.Data;
using Microsoft.Data.SqlClient;
using VetCare.Models.Data;
using VetCare.Models.Entities;

namespace VetCare.Models.Repositories;

/// <summary>A prescription with what the Prescriptions page, the dispense dialog and the label show.</summary>
public sealed class PharmacyPrescription
{
    public int PrescriptionId { get; set; }
    public int RecordId { get; set; }
    public int AppointmentId { get; set; }
    public DateTime RecordDate { get; set; }
    public int PetId { get; set; }
    public string PetName { get; set; }
    public string Species { get; set; }
    public int OwnerId { get; set; }
    public string OwnerName { get; set; }
    public string OwnerContactNo { get; set; }
    public int VetId { get; set; }
    public string VetName { get; set; }
    public int MedicineId { get; set; }
    public string MedicineName { get; set; }
    public string Unit { get; set; }
    public int StockQty { get; set; }
    public int ReorderLevel { get; set; }
    public decimal UnitPrice { get; set; }
    public DateTime? ExpiryDate { get; set; }
    public int Quantity { get; set; }
    public string Dosage { get; set; }
    public string Instructions { get; set; }
    /// <summary>Pending, Dispensed or NotDispensed (<see cref="DispenseStatuses"/>).</summary>
    public string DispenseStatus { get; set; } = DispenseStatuses.Pending;
    /// <summary>Why it wasn't dispensed ("Owner declined", "Other: …"); only for NotDispensed.</summary>
    public string NotDispensedReason { get; set; }
    /// <summary>When it was dispensed or marked not dispensed.</summary>
    public DateTime? ResolvedAt { get; set; }
    public string ResolvedByName { get; set; }
    /// <summary>When the vet completed the visit (the "Waiting" time starts here).</summary>
    public DateTime? CompletedAt { get; set; }
    /// <summary>The visit has a bill (not Void). Undo is only allowed without one (rule 6).</summary>
    public bool HasBill { get; set; }
    public string SyncStatus { get; set; }

    public bool IsPending => DispenseStatus == DispenseStatuses.Pending;
    public bool IsDispensed => DispenseStatus == DispenseStatuses.Dispensed;
    public bool IsNotDispensed => DispenseStatus == DispenseStatuses.NotDispensed;

    /// <summary>"Dr. Grace Lim".</summary>
    public string VetDisplay => "Dr. " + VetName;

    public decimal Amount => UnitPrice * Quantity;

    /// <summary>Rule 10.</summary>
    public bool IsExpired => ExpiryDate != null && ExpiryDate.Value.Date < DateTime.Today;

    /// <summary>Rule 6: enough stock for the whole quantity.</summary>
    public bool EnoughStock => StockQty >= Quantity;

    public bool CanDispense => IsPending && EnoughStock && !IsExpired;

    /// <summary>Whole minutes since the visit was completed, by the database clock (null if unknown).</summary>
    public int? WaitMinutes { get; set; }

    /// <summary>"14 Capsule" (the unit name as stored).</summary>
    public string QuantityText => Quantity + " " + Unit;

    /// <summary>Medicine as a stock item, for the status helper.</summary>
    public Medicine AsMedicine() => new()
    {
        MedicineId = MedicineId,
        MedicineName = MedicineName,
        Unit = Unit,
        StockQty = StockQty,
        ReorderLevel = ReorderLevel,
        UnitPrice = UnitPrice,
        ExpiryDate = ExpiryDate
    };
}

public sealed class PrescriptionSummary
{
    public int ToDispense { get; set; }
    public int DispensedToday { get; set; }
    public int WaitingForStock { get; set; }
}

public enum DispenseResult
{
    Saved,
    NotFound,
    /// <summary>Already dispensed or marked not dispensed.</summary>
    AlreadyDispensed,
    NotEnoughStock,
    Expired,
    /// <summary>Rule 7: the visit's bill is Paid or Void.</summary>
    BillClosed
}

public enum UndoResult { Saved, NotFound, BillCreated }

/// <summary>A completed visit that still has Pending prescriptions (the bell, the popup and the badge).</summary>
public sealed class PendingVisit
{
    public int AppointmentId { get; set; }
    public string PetName { get; set; }
    public string OwnerName { get; set; }
    public string VetName { get; set; }
    public int Count { get; set; }
    public DateTime? CompletedAt { get; set; }

    /// <summary>Minutes since the visit was completed, by the database clock (null if unknown).</summary>
    public int? WaitMinutes { get; set; }

    /// <summary>"2 prescriptions to dispense".</summary>
    public string CountText => Count + (Count == 1 ? " prescription" : " prescriptions") + " to dispense";

    /// <summary>"18 min", "2 h 5 min", "3 days" (shared by the page, the bell and the popup).</summary>
    public static string WaitText(int minutes) =>
        minutes < 60 ? minutes + " min"
        : minutes < 24 * 60 ? (minutes / 60) + " h" + (minutes % 60 > 0 ? " " + (minutes % 60) + " min" : string.Empty)
        : (minutes / (24 * 60)) + (minutes / (24 * 60) == 1 ? " day" : " days");
}

/// <summary>
/// Prescriptions for the pharmacy: the "To dispense" list (completed visits only, so the vet is no longer
/// editing them), the dispensed history, and dispensing in one SQL transaction (rule 7).
/// Prescriptions have no ClinicID; the clinic comes from the visit (Appointment.ClinicID).
/// </summary>
public sealed class PrescriptionRepository
{
    private const string Select = @"
SELECT x.PrescriptionID, x.RecordID, a.AppointmentID, r.RecordDate, p.PetID, p.PetName, p.Species,
       o.OwnerID, o.FirstName AS OwnerFirst, o.LastName AS OwnerLast, o.ContactNo,
       v.UserID AS VetID, v.FirstName AS VetFirst, v.LastName AS VetLast,
       m.MedicineID, m.MedicineName, m.Unit, m.StockQty, m.ReorderLevel, m.UnitPrice, m.ExpiryDate,
       x.Quantity, x.Dosage, x.Instructions, x.DispenseStatus, x.NotDispensedReason, x.ResolvedAt, a.CompletedAt,
       CASE WHEN a.CompletedAt IS NULL THEN NULL WHEN a.CompletedAt > GETDATE() THEN 0 ELSE DATEDIFF(MINUTE, a.CompletedAt, GETDATE()) END AS WaitMinutes,
       CASE WHEN EXISTS (SELECT 1 FROM Bill b WHERE b.AppointmentID = a.AppointmentID AND b.IsDeleted = 0 AND b.Status <> 'Void') THEN 1 ELSE 0 END AS HasBill,
       d.FirstName AS ByFirst, d.LastName AS ByLast, x.SyncStatus";

    // Rule 8: only Completed visits; rule 9: own clinic only; rule 11: vaccines aren't prescriptions (own table).
    private const string From = @"
FROM Prescription x
JOIN MedicalRecord r ON r.RecordID = x.RecordID AND r.IsDeleted = 0
JOIN Appointment a ON a.AppointmentID = r.AppointmentID AND a.ClinicID = @ClinicID
JOIN Pet p ON p.PetID = r.PetID
JOIN Owner o ON o.OwnerID = p.OwnerID
JOIN [User] v ON v.UserID = r.VetID
JOIN Medicine m ON m.MedicineID = x.MedicineID
LEFT JOIN [User] d ON d.UserID = x.ResolvedBy
WHERE x.IsDeleted = 0 AND a.Status = 'Completed'";

    /// <summary>Pending prescriptions, oldest visit first, rows of one visit together. <paramref name="appointmentId"/> limits it to one visit.</summary>
    public async Task<IReadOnlyList<PharmacyPrescription>> GetToDispenseAsync(int clinicId, string search, int? vetId, DateTime? from, DateTime? to, int? appointmentId = null)
    {
        string sql = Select + From + " AND x.DispenseStatus = 'Pending'" + Filters(search, vetId, from, to, "r.RecordDate") +
                     (appointmentId == null ? string.Empty : " AND a.AppointmentID = @AppointmentID") +
                     " ORDER BY ISNULL(a.CompletedAt, r.RecordDate), a.AppointmentID, x.PrescriptionID;";
        await using var connection = await Database.OpenAsync();
        await using var command = new SqlCommand(sql, connection);
        AddFilters(command, clinicId, search, vetId, from, to);
        if (appointmentId != null) command.Parameters.AddWithValue("@AppointmentID", appointmentId.Value);
        return await ReadAllAsync(command);
    }

    /// <summary>One page of settled prescriptions (Dispensed and/or NotDispensed), newest first.</summary>
    /// <param name="status">Dispensed, NotDispensed, or null for both.</param>
    public async Task<PagedResult<PharmacyPrescription>> GetHistoryAsync(int clinicId, string search, int? vetId, DateTime? from, DateTime? to, string status, int page, int pageSize = 10)
    {
        page = Math.Max(1, page);
        string filters = (status == DispenseStatuses.Dispensed || status == DispenseStatuses.NotDispensed
                             ? " AND x.DispenseStatus = @Status"
                             : " AND x.DispenseStatus IN ('Dispensed', 'NotDispensed')") +
                         Filters(search, vetId, from, to, "x.ResolvedAt");
        string sql = @"
WITH Matches AS (" + Select + ", ROW_NUMBER() OVER (ORDER BY x.ResolvedAt DESC, x.PrescriptionID DESC) AS RowNum" + From + filters + @")
SELECT * FROM Matches WHERE RowNum BETWEEN @FirstRow AND @LastRow ORDER BY RowNum;
SELECT COUNT(*)" + From + filters + ";";

        await using var connection = await Database.OpenAsync();
        await using var command = new SqlCommand(sql, connection);
        AddFilters(command, clinicId, search, vetId, from, to);
        if (filters.Contains("@Status")) command.Parameters.AddWithValue("@Status", status);
        command.Parameters.AddWithValue("@FirstRow", (page - 1) * pageSize + 1);
        command.Parameters.AddWithValue("@LastRow", page * pageSize);

        var list = new List<PharmacyPrescription>();
        int total;
        await using (var r = await command.ExecuteReaderAsync())
        {
            while (await r.ReadAsync()) list.Add(Read(r));
            await r.NextResultAsync();
            await r.ReadAsync();
            total = r.GetInt32(0);
        }
        return new PagedResult<PharmacyPrescription>(list, total, page, pageSize);
    }

    public async Task<PharmacyPrescription> GetByIdAsync(int clinicId, int prescriptionId)
    {
        string sql = Select + From + " AND x.PrescriptionID = @ID;";
        await using var connection = await Database.OpenAsync();
        await using var command = new SqlCommand(sql, connection);
        command.Parameters.AddWithValue("@ClinicID", clinicId);
        command.Parameters.AddWithValue("@ID", prescriptionId);
        return (await ReadAllAsync(command)).FirstOrDefault();
    }

    public async Task<PrescriptionSummary> GetSummaryAsync(int clinicId, DateTime today)
    {
        const string sql = @"
SELECT SUM(CASE WHEN x.DispenseStatus = 'Pending' THEN 1 ELSE 0 END),
       SUM(CASE WHEN x.DispenseStatus = 'Dispensed' AND x.ResolvedAt >= @Today AND x.ResolvedAt < @Tomorrow THEN 1 ELSE 0 END),
       SUM(CASE WHEN x.DispenseStatus = 'Pending' AND (m.StockQty < x.Quantity OR m.ExpiryDate < @Today) THEN 1 ELSE 0 END)
FROM Prescription x
JOIN MedicalRecord r ON r.RecordID = x.RecordID AND r.IsDeleted = 0
JOIN Appointment a ON a.AppointmentID = r.AppointmentID AND a.ClinicID = @ClinicID
JOIN Medicine m ON m.MedicineID = x.MedicineID
WHERE x.IsDeleted = 0 AND a.Status = 'Completed';";
        await using var connection = await Database.OpenAsync();
        await using var command = new SqlCommand(sql, connection);
        command.Parameters.AddWithValue("@ClinicID", clinicId);
        command.Parameters.Add(new SqlParameter("@Today", SqlDbType.DateTime) { Value = today.Date });
        command.Parameters.Add(new SqlParameter("@Tomorrow", SqlDbType.DateTime) { Value = today.Date.AddDays(1) });
        await using var r = await command.ExecuteReaderAsync();
        await r.ReadAsync();
        int Value(int i) => r.IsDBNull(i) ? 0 : r.GetInt32(i);
        return new PrescriptionSummary { ToDispense = Value(0), DispensedToday = Value(1), WaitingForStock = Value(2) };
    }

    // Alerts (badge, bell, popup, billing block) ---------------------------------------------------------------

    private const string PendingFrom = @"
FROM Prescription x
JOIN MedicalRecord r ON r.RecordID = x.RecordID AND r.IsDeleted = 0
JOIN Appointment a ON a.AppointmentID = r.AppointmentID AND a.ClinicID = @ClinicID AND a.IsDeleted = 0 AND a.Status = 'Completed'
WHERE x.IsDeleted = 0 AND x.DispenseStatus = 'Pending'";

    /// <summary>The sidebar badge: Pending prescriptions of Completed visits.</summary>
    public async Task<int> GetPendingCountAsync(int clinicId)
    {
        await using var connection = await Database.OpenAsync();
        await using var command = new SqlCommand("SELECT COUNT(*)" + PendingFrom + ";", connection);
        command.Parameters.AddWithValue("@ClinicID", clinicId);
        return (int)await command.ExecuteScalarAsync();
    }

    /// <summary>Pending prescriptions of one visit (rule 1: no bill while this is above 0).</summary>
    public async Task<int> GetPendingCountForVisitAsync(int clinicId, int appointmentId)
    {
        await using var connection = await Database.OpenAsync();
        await using var command = new SqlCommand("SELECT COUNT(*)" + PendingFrom + " AND a.AppointmentID = @A;", connection);
        command.Parameters.AddWithValue("@ClinicID", clinicId);
        command.Parameters.AddWithValue("@A", appointmentId);
        return (int)await command.ExecuteScalarAsync();
    }

    /// <summary>Visits with Pending prescriptions, longest waiting first. <paramref name="completedAfter"/> keeps only newer visits (the popup).</summary>
    public async Task<IReadOnlyList<PendingVisit>> GetPendingByVisitAsync(int clinicId, DateTime? completedAfter = null)
    {
        string sql = @"
SELECT a.AppointmentID, p.PetName, o.FirstName, o.LastName, v.FirstName, v.LastName, a.CompletedAt, COUNT(*),
       CASE WHEN a.CompletedAt IS NULL THEN NULL WHEN a.CompletedAt > GETDATE() THEN 0 ELSE DATEDIFF(MINUTE, a.CompletedAt, GETDATE()) END" + PendingFrom.Replace("WHERE x.IsDeleted", @"
JOIN Pet p ON p.PetID = a.PetID
JOIN Owner o ON o.OwnerID = p.OwnerID
JOIN [User] v ON v.UserID = a.VetID
WHERE x.IsDeleted") + (completedAfter == null ? string.Empty : " AND a.CompletedAt > @After") + @"
GROUP BY a.AppointmentID, p.PetName, o.FirstName, o.LastName, v.FirstName, v.LastName, a.CompletedAt
ORDER BY a.CompletedAt, a.AppointmentID;";
        await using var connection = await Database.OpenAsync();
        await using var command = new SqlCommand(sql, connection);
        command.Parameters.AddWithValue("@ClinicID", clinicId);
        if (completedAfter != null) command.Parameters.Add(new SqlParameter("@After", SqlDbType.DateTime) { Value = completedAfter.Value });
        var list = new List<PendingVisit>();
        await using var r = await command.ExecuteReaderAsync();
        while (await r.ReadAsync())
            list.Add(new PendingVisit
            {
                AppointmentId = r.GetInt32(0),
                PetName = r.GetString(1),
                OwnerName = Helpers.PersonName.Join(r.GetString(2), r.GetString(3)),
                VetName = "Dr. " + Helpers.PersonName.Join(r.GetString(4), r.GetString(5)),
                CompletedAt = r.IsDBNull(6) ? null : r.GetDateTime(6),
                Count = r.GetInt32(7),
                WaitMinutes = r.IsDBNull(8) ? null : r.GetInt32(8)
            });
        return list;
    }

    /// <summary>
    /// Rules 3, 4, 8 and 9: marks Pending prescriptions of completed visits as NotDispensed with the reason.
    /// No stock change and no bill item. Returns the IDs actually changed (others were already settled).
    /// </summary>
    public async Task<IReadOnlyList<int>> MarkNotDispensedAsync(int clinicId, IReadOnlyList<int> prescriptionIds, string reason, int userId)
    {
        var changed = new List<int>();
        if (prescriptionIds.Count == 0) return changed;
        await using var connection = await Database.OpenAsync();
        await using var tx = (SqlTransaction)await connection.BeginTransactionAsync();
        try
        {
            foreach (int id in prescriptionIds.Distinct())
            {
                await using var c = new SqlCommand(@"
UPDATE x SET DispenseStatus = 'NotDispensed', NotDispensedReason = @Reason, ResolvedBy = @U, ResolvedAt = GETDATE(),
       UpdatedAt = GETDATE(), SyncStatus = 'Synced'
FROM Prescription x
JOIN MedicalRecord r ON r.RecordID = x.RecordID AND r.IsDeleted = 0
JOIN Appointment a ON a.AppointmentID = r.AppointmentID AND a.ClinicID = @C AND a.Status = 'Completed'
WHERE x.PrescriptionID = @P AND x.IsDeleted = 0 AND x.DispenseStatus = 'Pending';", connection, tx);
                c.Parameters.AddWithValue("@Reason", reason);
                c.Parameters.AddWithValue("@U", userId);
                c.Parameters.AddWithValue("@C", clinicId);
                c.Parameters.AddWithValue("@P", id);
                if (await c.ExecuteNonQueryAsync() > 0) changed.Add(id);
            }
            await tx.CommitAsync();
            return changed;
        }
        catch
        {
            await tx.RollbackAsync();
            throw;
        }
    }

    /// <summary>Rule 6: NotDispensed → Pending, only while the visit has no bill (checked under lock).</summary>
    public async Task<UndoResult> UndoNotDispensedAsync(int clinicId, int prescriptionId)
    {
        await using var connection = await Database.OpenAsync();
        await using var tx = (SqlTransaction)await connection.BeginTransactionAsync();
        try
        {
            int appointmentId;
            await using (var c = new SqlCommand(@"
SELECT a.AppointmentID FROM Prescription x WITH (UPDLOCK)
JOIN MedicalRecord r ON r.RecordID = x.RecordID AND r.IsDeleted = 0
JOIN Appointment a ON a.AppointmentID = r.AppointmentID AND a.ClinicID = @C AND a.Status = 'Completed'
WHERE x.PrescriptionID = @P AND x.IsDeleted = 0 AND x.DispenseStatus = 'NotDispensed';", connection, tx))
            {
                c.Parameters.AddWithValue("@C", clinicId);
                c.Parameters.AddWithValue("@P", prescriptionId);
                if (await c.ExecuteScalarAsync() is not int a) { await tx.RollbackAsync(); return UndoResult.NotFound; }
                appointmentId = a;
            }
            await using (var c = new SqlCommand("SELECT COUNT(*) FROM Bill WITH (UPDLOCK, HOLDLOCK) WHERE AppointmentID = @A AND IsDeleted = 0 AND Status <> 'Void';", connection, tx))
            {
                c.Parameters.AddWithValue("@A", appointmentId);
                if ((int)await c.ExecuteScalarAsync() > 0) { await tx.RollbackAsync(); return UndoResult.BillCreated; }
            }
            await using (var c = new SqlCommand(@"
UPDATE Prescription SET DispenseStatus = 'Pending', NotDispensedReason = NULL, ResolvedBy = NULL, ResolvedAt = NULL,
       UpdatedAt = GETDATE(), SyncStatus = 'Synced'
WHERE PrescriptionID = @P AND DispenseStatus = 'NotDispensed';", connection, tx))
            {
                c.Parameters.AddWithValue("@P", prescriptionId);
                await c.ExecuteNonQueryAsync();
            }
            await tx.CommitAsync();
            return UndoResult.Saved;
        }
        catch
        {
            await tx.RollbackAsync();
            throw;
        }
    }

    /// <summary>
    /// Rules 6 and 7, in one transaction: checks (not dispensed, enough stock, not expired) under update locks,
    /// marks it dispensed, lowers the stock, logs "Dispensed" (−qty) and adds a Medicine item to the visit's bill.
    /// </summary>
    public async Task<DispenseResult> DispenseAsync(int clinicId, int prescriptionId, int userId)
    {
        await using var connection = await Database.OpenAsync();
        await using var tx = (SqlTransaction)await connection.BeginTransactionAsync();
        try
        {
            int medicineId, quantity, appointmentId, recordId, stock;
            bool dispensed, billClosed;
            DateTime? expiry;
            decimal price;
            string name, unit;
            bool taxable;
            await using (var c = new SqlCommand(@"
SELECT x.MedicineID, x.Quantity, CASE WHEN x.DispenseStatus = 'Pending' THEN 0 ELSE 1 END, a.AppointmentID, x.RecordID,
       m.StockQty, m.ExpiryDate, m.UnitPrice, m.MedicineName, m.Unit, m.IsTaxable,
       CASE WHEN (SELECT TOP 1 b.Status FROM Bill b WHERE b.AppointmentID = a.AppointmentID AND b.IsDeleted = 0 ORDER BY b.BillID DESC)
                 IN ('Paid', 'Void') THEN 1 ELSE 0 END
FROM Prescription x WITH (UPDLOCK)
JOIN MedicalRecord r ON r.RecordID = x.RecordID AND r.IsDeleted = 0
JOIN Appointment a ON a.AppointmentID = r.AppointmentID AND a.ClinicID = @C AND a.Status = 'Completed'
JOIN Medicine m WITH (UPDLOCK) ON m.MedicineID = x.MedicineID AND m.ClinicID = @C
WHERE x.PrescriptionID = @P AND x.IsDeleted = 0;", connection, tx))
            {
                c.Parameters.AddWithValue("@P", prescriptionId);
                c.Parameters.AddWithValue("@C", clinicId);
                await using var r = await c.ExecuteReaderAsync();
                if (!await r.ReadAsync()) { await r.CloseAsync(); await tx.RollbackAsync(); return DispenseResult.NotFound; }
                medicineId = r.GetInt32(0);
                quantity = r.GetInt32(1);
                dispensed = r.GetInt32(2) == 1;
                appointmentId = r.GetInt32(3);
                recordId = r.GetInt32(4);
                stock = r.GetInt32(5);
                expiry = r.IsDBNull(6) ? null : r.GetDateTime(6);
                price = r.GetDecimal(7);
                name = r.GetString(8);
                unit = r.GetString(9);
                taxable = r.GetBoolean(10);
                billClosed = r.GetInt32(11) == 1;
            }

            DispenseResult? refused = dispensed ? DispenseResult.AlreadyDispensed
                : billClosed ? DispenseResult.BillClosed
                : expiry != null && expiry.Value.Date < DateTime.Today ? DispenseResult.Expired
                : stock < quantity ? DispenseResult.NotEnoughStock
                : null;
            if (refused != null) { await tx.RollbackAsync(); return refused.Value; }

            await using (var c = new SqlCommand(@"
UPDATE Prescription SET DispenseStatus = 'Dispensed', NotDispensedReason = NULL, ResolvedAt = GETDATE(), ResolvedBy = @U,
       UpdatedAt = GETDATE(), SyncStatus = 'Synced'
WHERE PrescriptionID = @P AND DispenseStatus = 'Pending';
UPDATE Medicine SET StockQty = StockQty - @Q, UpdatedAt = GETDATE(), SyncStatus = 'Synced' WHERE MedicineID = @M;", connection, tx))
            {
                c.Parameters.AddWithValue("@U", userId);
                c.Parameters.AddWithValue("@P", prescriptionId);
                c.Parameters.AddWithValue("@Q", quantity);
                c.Parameters.AddWithValue("@M", medicineId);
                await c.ExecuteNonQueryAsync();
            }
            await MedicineRepository.LogAsync(connection, tx, clinicId, medicineId, "Dispensed", -quantity,
                "Prescription #" + prescriptionId, userId, recordId);
            await VisitCharges.AddItemAsync(connection, tx, clinicId, appointmentId, medicineId, "Medicine",
                name + " × " + quantity + " " + unit, quantity, price, taxable);

            await tx.CommitAsync();
            return DispenseResult.Saved;
        }
        catch
        {
            await tx.RollbackAsync();
            throw;
        }
    }

    private static string Filters(string search, int? vetId, DateTime? from, DateTime? to, string dateColumn)
    {
        string sql = string.Empty;
        if (!string.IsNullOrWhiteSpace(search))
            sql += @" AND (p.PetName LIKE @Search OR m.MedicineName LIKE @Search
                      OR o.FirstName + ' ' + o.LastName LIKE @Search OR o.LastName + ' ' + o.FirstName LIKE @Search)";
        if (vetId != null) sql += " AND r.VetID = @VetID";
        if (from != null) sql += " AND " + dateColumn + " >= @From";
        if (to != null) sql += " AND " + dateColumn + " < @To";
        return sql;
    }

    private static void AddFilters(SqlCommand command, int clinicId, string search, int? vetId, DateTime? from, DateTime? to)
    {
        command.Parameters.AddWithValue("@ClinicID", clinicId);
        if (!string.IsNullOrWhiteSpace(search))
            command.Parameters.AddWithValue("@Search", "%" + search.Trim().Replace("[", "[[]").Replace("%", "[%]").Replace("_", "[_]") + "%");
        if (vetId != null) command.Parameters.AddWithValue("@VetID", vetId.Value);
        if (from != null) command.Parameters.Add(new SqlParameter("@From", SqlDbType.DateTime) { Value = from.Value.Date });
        if (to != null) command.Parameters.Add(new SqlParameter("@To", SqlDbType.DateTime) { Value = to.Value.Date.AddDays(1) });
    }

    private static async Task<IReadOnlyList<PharmacyPrescription>> ReadAllAsync(SqlCommand command)
    {
        var list = new List<PharmacyPrescription>();
        await using var r = await command.ExecuteReaderAsync();
        while (await r.ReadAsync()) list.Add(Read(r));
        return list;
    }

    private static PharmacyPrescription Read(SqlDataReader r)
    {
        string Text(string column) { int i = r.GetOrdinal(column); return r.IsDBNull(i) ? null : r.GetString(i); }
        DateTime? Date(string column) { int i = r.GetOrdinal(column); return r.IsDBNull(i) ? null : r.GetDateTime(i); }
        string byFirst = Text("ByFirst");
        return new PharmacyPrescription
        {
            PrescriptionId = r.GetInt32(r.GetOrdinal("PrescriptionID")),
            RecordId = r.GetInt32(r.GetOrdinal("RecordID")),
            AppointmentId = r.GetInt32(r.GetOrdinal("AppointmentID")),
            RecordDate = r.GetDateTime(r.GetOrdinal("RecordDate")),
            PetId = r.GetInt32(r.GetOrdinal("PetID")),
            PetName = Text("PetName"),
            Species = Text("Species"),
            OwnerId = r.GetInt32(r.GetOrdinal("OwnerID")),
            OwnerName = Helpers.PersonName.Join(Text("OwnerFirst"), Text("OwnerLast")),
            OwnerContactNo = Text("ContactNo"),
            VetId = r.GetInt32(r.GetOrdinal("VetID")),
            VetName = Helpers.PersonName.Join(Text("VetFirst"), Text("VetLast")),
            MedicineId = r.GetInt32(r.GetOrdinal("MedicineID")),
            MedicineName = Text("MedicineName"),
            Unit = Text("Unit"),
            StockQty = r.GetInt32(r.GetOrdinal("StockQty")),
            ReorderLevel = r.GetInt32(r.GetOrdinal("ReorderLevel")),
            UnitPrice = r.GetDecimal(r.GetOrdinal("UnitPrice")),
            ExpiryDate = Date("ExpiryDate"),
            Quantity = r.GetInt32(r.GetOrdinal("Quantity")),
            Dosage = Text("Dosage"),
            Instructions = Text("Instructions"),
            DispenseStatus = Text("DispenseStatus"),
            NotDispensedReason = Text("NotDispensedReason"),
            ResolvedAt = Date("ResolvedAt"),
            CompletedAt = Date("CompletedAt"),
            WaitMinutes = r.IsDBNull(r.GetOrdinal("WaitMinutes")) ? null : r.GetInt32(r.GetOrdinal("WaitMinutes")),
            HasBill = r.GetInt32(r.GetOrdinal("HasBill")) == 1,
            ResolvedByName = byFirst == null ? null : Helpers.PersonName.Join(byFirst, Text("ByLast")),
            SyncStatus = Text("SyncStatus")
        };
    }
}
