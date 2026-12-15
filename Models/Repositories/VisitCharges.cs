using Microsoft.Data.SqlClient;

namespace VetCare.Models.Repositories;

internal enum VaccineUseResult { Ok, OutOfStock, Expired }

/// <summary>
/// Stock and billing for what a visit uses, run inside the caller's transaction:
/// <list type="bullet">
/// <item>completing a visit lowers <c>Medicine.StockQty</c> by 1 per vaccine (only if in stock and not expired) and
/// logs 'Vaccine Used' with the Vaccination ID;</item>
/// <item>bills are created by the cashier (Billing module) from the completed Vaccination records. If the visit
/// already has an open bill (Unpaid or Partial), a dispensed medicine is added to it right away (Billing rule 7).</item>
/// </list>
/// </summary>
internal static class VisitCharges
{
    /// <summary>
    /// Uses one dose of the vaccine for a completed visit: stock −1 and a 'Vaccine Used' row that names the Vaccination.
    /// Only one such row can exist per Vaccination (unique index), so a repeated call never lowers the stock twice.
    /// </summary>
    public static async Task<VaccineUseResult> GiveVaccineAsync(SqlConnection connection, SqlTransaction tx, int clinicId,
        int recordId, int medicineId, int vaccinationId, int userId)
    {
        await using (var c = new SqlCommand("SELECT COUNT(*) FROM InventoryTransaction WHERE VaccinationID = @V AND TransactionType = 'Vaccine Used';", connection, tx))
        {
            c.Parameters.AddWithValue("@V", vaccinationId);
            if ((int)await c.ExecuteScalarAsync() > 0) return VaccineUseResult.Ok;   // already deducted
        }

        // Vaccination rule 4 and pharmacy rule 10: at least 1 in stock and not expired — checked and lowered in one statement.
        await using (var c = new SqlCommand(@"
UPDATE Medicine SET StockQty = StockQty - 1, UpdatedAt = GETDATE()
WHERE MedicineID = @M AND ClinicID = @C AND IsDeleted = 0 AND StockQty >= 1
  AND (ExpiryDate IS NULL OR ExpiryDate >= CAST(GETDATE() AS date));", connection, tx))
        {
            c.Parameters.AddWithValue("@M", medicineId);
            c.Parameters.AddWithValue("@C", clinicId);
            if (await c.ExecuteNonQueryAsync() == 0)
            {
                await using var check = new SqlCommand("SELECT CASE WHEN ExpiryDate IS NOT NULL AND ExpiryDate < CAST(GETDATE() AS date) THEN 1 ELSE 0 END FROM Medicine WHERE MedicineID = @M;", connection, tx);
                check.Parameters.AddWithValue("@M", medicineId);
                return await check.ExecuteScalarAsync() is int expired && expired == 1 ? VaccineUseResult.Expired : VaccineUseResult.OutOfStock;
            }
        }

        // The stock log ("Vaccine Used", −1) with the Vaccination ID.
        await using (var c = new SqlCommand(@"
INSERT INTO InventoryTransaction (ClinicID, MedicineID, TransactionType, Quantity, RecordID, VaccinationID, Notes, CreatedBy)
VALUES (@C, @M, 'Vaccine Used', -1, @R, @V, @Notes, @U);", connection, tx))
        {
            c.Parameters.AddWithValue("@C", clinicId);
            c.Parameters.AddWithValue("@M", medicineId);
            c.Parameters.AddWithValue("@R", recordId);
            c.Parameters.AddWithValue("@V", vaccinationId);
            c.Parameters.AddWithValue("@Notes", "Vaccination #" + vaccinationId);
            c.Parameters.AddWithValue("@U", userId);
            await c.ExecuteNonQueryAsync();
        }
        return VaccineUseResult.Ok;
    }

    /// <summary>Adds a dispensed medicine to the visit's open bill (Billing rule 7). No open bill: nothing to do yet.</summary>
    public static async Task AddItemAsync(SqlConnection connection, SqlTransaction tx, int clinicId, int appointmentId,
        int? medicineId, string itemType, string description, int quantity, decimal unitPrice, bool isTaxable = true)
    {
        int? billId = await OpenBillAsync(connection, tx, appointmentId);
        if (billId == null) return;
        await using (var c = new SqlCommand(@"
INSERT INTO BillItem (BillID, MedicineID, ItemType, Description, Quantity, UnitPrice, Subtotal, IsTaxable)
VALUES (@B, @M, @Type, @Description, @Q, @Price, @Subtotal, @Taxable);", connection, tx))
        {
            c.Parameters.AddWithValue("@Taxable", isTaxable);
            c.Parameters.AddWithValue("@B", billId.Value);
            c.Parameters.AddWithValue("@M", (object)medicineId ?? DBNull.Value);
            c.Parameters.AddWithValue("@Type", itemType);
            c.Parameters.AddWithValue("@Description", description.Length > 100 ? description.Substring(0, 100) : description);
            c.Parameters.AddWithValue("@Q", quantity);
            c.Parameters.Add(new SqlParameter("@Price", System.Data.SqlDbType.Decimal) { Precision = 10, Scale = 2, Value = unitPrice });
            c.Parameters.Add(new SqlParameter("@Subtotal", System.Data.SqlDbType.Decimal) { Precision = 10, Scale = 2, Value = unitPrice * quantity });
            await c.ExecuteNonQueryAsync();
        }
        await RecomputeAsync(connection, tx, billId.Value);
    }

    /// <summary>The visit's open bill (Unpaid or Partial; only Unpaid with <paramref name="unpaidOnly"/>), locked for the update.</summary>
    private static async Task<int?> OpenBillAsync(SqlConnection connection, SqlTransaction tx, int appointmentId, bool unpaidOnly = false)
    {
        await using var c = new SqlCommand(@"
SELECT TOP 1 BillID FROM Bill WITH (UPDLOCK)
WHERE AppointmentID = @A AND IsDeleted = 0 AND Status IN ('Unpaid', @Partial) ORDER BY BillID;", connection, tx);
        c.Parameters.AddWithValue("@A", appointmentId);
        c.Parameters.AddWithValue("@Partial", unpaidOnly ? "Unpaid" : "Partial");
        return await c.ExecuteScalarAsync() as int?;
    }

    /// <summary>
    /// Billing rules 4 and 11 and the Tax feature: subtotal, tax and total from the items, using the bill's own
    /// TaxMode and TaxRate (copied when it was created, Tax rules 2–3); tax is rounded once per bill, the same formula
    /// as <see cref="Helpers.TaxHelper"/>. The status follows the payments (Unpaid = none, Partial = some, Paid =
    /// nothing left). A Void bill is left alone.
    /// </summary>
    internal static async Task RecomputeAsync(SqlConnection connection, SqlTransaction tx, int billId)
    {
        await using var c = new SqlCommand(@"
DECLARE @Sum decimal(12,2), @Taxable decimal(12,2), @Mode varchar(10), @Rate decimal(5,2), @Tax decimal(12,2), @Total decimal(12,2);
SELECT @Sum = ISNULL(SUM(Subtotal), 0), @Taxable = ISNULL(SUM(CASE WHEN IsTaxable = 1 THEN Subtotal ELSE 0 END), 0)
FROM BillItem WHERE BillID = @B AND IsDeleted = 0;
SELECT @Mode = TaxMode, @Rate = TaxRate FROM Bill WHERE BillID = @B;
SET @Tax = CASE WHEN @Taxable <= 0 OR @Rate <= 0 THEN 0
                WHEN @Mode = 'Added' THEN ROUND(@Taxable * @Rate / 100, 2)
                WHEN @Mode = 'Included' THEN ROUND(@Taxable - @Taxable / (1 + @Rate / 100), 2)
                ELSE 0 END;
SET @Total = CASE WHEN @Mode = 'Added' THEN @Sum + @Tax ELSE @Sum END;
DECLARE @Paid decimal(12,2) = (SELECT ISNULL(SUM(AmountPaid), 0) FROM Payment WHERE BillID = @B AND IsDeleted = 0);
UPDATE Bill SET TotalAmount = @Total, TaxAmount = @Tax,
       SubtotalAmount = CASE WHEN @Mode = 'Included' THEN @Sum - @Tax ELSE @Sum END,
       Status = CASE WHEN @Paid <= 0 THEN 'Unpaid' WHEN @Paid >= @Total THEN 'Paid' ELSE 'Partial' END,
       UpdatedAt = SYSDATETIME()
WHERE BillID = @B AND Status <> 'Void';", connection, tx);
        c.Parameters.AddWithValue("@B", billId);
        await c.ExecuteNonQueryAsync();
    }
}
