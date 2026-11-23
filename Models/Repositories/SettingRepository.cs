using System.Text.Json;
using Microsoft.Data.SqlClient;
using VetCare.Helpers;
using VetCare.Models.Data;
using VetCare.Models.Entities;

namespace VetCare.Models.Repositories;

/// <summary>SQL for the <c>SystemSetting</c> and <c>SettingChangeLog</c> tables. Settings are never deleted (rule 4).</summary>
public sealed class SettingRepository
{
    private const string Columns = @"
s.SettingID, s.ClinicID, c.ClinicName, s.SettingKey, s.SettingValue, s.DefaultValue, s.DataType, s.Category, s.AllowClinicOverride,
u.FirstName + ' ' + u.LastName AS UpdatedByName, s.UpdatedAt
FROM SystemSetting s
LEFT JOIN Clinic c ON c.ClinicID = s.ClinicID
LEFT JOIN [User] u ON u.UserID = s.UpdatedBy";

    /// <summary>The global values (ClinicID null).</summary>
    public Task<IReadOnlyList<SystemSetting>> GetGlobalAsync() =>
        ReadAsync("SELECT " + Columns + " WHERE s.ClinicID IS NULL AND s.IsDeleted = 0 ORDER BY s.SettingKey;", _ => { });

    /// <summary>One clinic's overrides.</summary>
    public Task<IReadOnlyList<SystemSetting>> GetOverridesForClinicAsync(int clinicId) =>
        ReadAsync("SELECT " + Columns + " WHERE s.ClinicID = @C AND s.IsDeleted = 0 ORDER BY s.SettingKey;", p => p.AddWithValue("@C", clinicId));

    /// <summary>Every clinic's override of one key (not of deleted clinics).</summary>
    public Task<IReadOnlyList<SystemSetting>> GetOverridesAsync(string key) =>
        ReadAsync("SELECT " + Columns + " WHERE s.SettingKey = @K AND s.ClinicID IS NOT NULL AND s.IsDeleted = 0 AND c.IsDeleted = 0 ORDER BY c.ClinicName;",
            p => p.AddWithValue("@K", key));

    /// <summary>How many clinics override each key.</summary>
    public async Task<Dictionary<string, int>> GetOverrideCountsAsync()
    {
        const string sql = @"
SELECT s.SettingKey, COUNT(*) FROM SystemSetting s JOIN Clinic c ON c.ClinicID = s.ClinicID
WHERE s.ClinicID IS NOT NULL AND s.IsDeleted = 0 AND c.IsDeleted = 0 GROUP BY s.SettingKey;";
        var counts = new Dictionary<string, int>();
        await using var connection = await Database.OpenAsync();
        await using var command = new SqlCommand(sql, connection);
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync()) counts[reader.GetString(0)] = reader.GetInt32(1);
        return counts;
    }

    /// <summary>
    /// Saves global values (clinicId null) or one clinic's overrides in one transaction. Each change is written to the
    /// audit trail in the same transaction (Module = Settings, old and new value; Audit Trail rule 2). A clinic override
    /// row is created the first time.
    /// </summary>
    public async Task SaveAsync(IReadOnlyDictionary<string, string> values, UserSession session, int? clinicId)
    {
        await using var connection = await Database.OpenAsync();
        await using var transaction = (SqlTransaction)await connection.BeginTransactionAsync();
        try
        {
            foreach (var (key, value) in values)
            {
                string old;
                await using (var read = new SqlCommand(@"
SELECT ISNULL((SELECT SettingValue FROM SystemSetting WHERE SettingKey = @K AND ((@C IS NULL AND ClinicID IS NULL) OR ClinicID = @C)),
              (SELECT SettingValue FROM SystemSetting WHERE SettingKey = @K AND ClinicID IS NULL));", connection, transaction))
                {
                    read.Parameters.AddWithValue("@K", key);
                    read.Parameters.AddWithValue("@C", (object)clinicId ?? DBNull.Value);
                    old = await read.ExecuteScalarAsync() as string;
                }

                await using (var command = new SqlCommand(@"
DECLARE @Own varchar(255) = (SELECT SettingValue FROM SystemSetting WHERE SettingKey = @K AND ((@C IS NULL AND ClinicID IS NULL) OR ClinicID = @C));
IF @C IS NULL
    UPDATE SystemSetting SET SettingValue = @V, UpdatedBy = @U, UpdatedAt = GETDATE(), IsDeleted = 0 WHERE SettingKey = @K AND ClinicID IS NULL;
ELSE IF @Own IS NULL
    INSERT INTO SystemSetting (ClinicID, SettingKey, SettingValue, DefaultValue, DataType, Category, AllowClinicOverride, UpdatedBy, UpdatedAt)
    SELECT @C, SettingKey, @V, DefaultValue, DataType, Category, AllowClinicOverride, @U, GETDATE()
    FROM SystemSetting WHERE SettingKey = @K AND ClinicID IS NULL;
ELSE
    UPDATE SystemSetting SET SettingValue = @V, UpdatedBy = @U, UpdatedAt = GETDATE(), IsDeleted = 0 WHERE SettingKey = @K AND ClinicID = @C;",
                    connection, transaction))
                {
                    command.Parameters.AddWithValue("@K", key);
                    command.Parameters.AddWithValue("@V", value ?? string.Empty);
                    command.Parameters.AddWithValue("@U", session.UserId);
                    command.Parameters.AddWithValue("@C", (object)clinicId ?? DBNull.Value);
                    await command.ExecuteNonQueryAsync();
                }

                await AuditRepository.InsertAsync(SettingAudit(session, key, old, value, clinicId, removed: false), connection, transaction);
            }
            await transaction.CommitAsync();
        }
        catch
        {
            await transaction.RollbackAsync();
            throw;
        }
    }

    /// <summary>Removes a clinic's override: that clinic uses the global value again (rule 5). Logged in the audit trail.</summary>
    public async Task RemoveOverrideAsync(string key, int clinicId, UserSession session)
    {
        await using var connection = await Database.OpenAsync();
        await using var transaction = (SqlTransaction)await connection.BeginTransactionAsync();
        try
        {
            string old, global;
            await using (var read = new SqlCommand(@"
SELECT (SELECT SettingValue FROM SystemSetting WHERE SettingKey = @K AND ClinicID = @C AND IsDeleted = 0),
       (SELECT SettingValue FROM SystemSetting WHERE SettingKey = @K AND ClinicID IS NULL);", connection, transaction))
            {
                read.Parameters.AddWithValue("@K", key);
                read.Parameters.AddWithValue("@C", clinicId);
                await using var r = await read.ExecuteReaderAsync();
                await r.ReadAsync();
                old = r.IsDBNull(0) ? null : r.GetString(0);
                global = r.IsDBNull(1) ? null : r.GetString(1);
            }
            if (old != null)
            {
                await using (var delete = new SqlCommand("DELETE FROM SystemSetting WHERE SettingKey = @K AND ClinicID = @C;", connection, transaction))
                {
                    delete.Parameters.AddWithValue("@K", key);
                    delete.Parameters.AddWithValue("@C", clinicId);
                    await delete.ExecuteNonQueryAsync();
                }
                await AuditRepository.InsertAsync(SettingAudit(session, key, old, global, clinicId, removed: true), connection, transaction);
            }
            await transaction.CommitAsync();
        }
        catch
        {
            await transaction.RollbackAsync();
            throw;
        }
    }

    /// <summary>A Settings audit entry: "Changed Session timeout from 30 minutes to 45 minutes." (Critical).</summary>
    private static AuditEntry SettingAudit(UserSession session, string key, string old, string value, int? clinicId, bool removed)
    {
        var def = SettingCatalog.Get(key);
        string label = def?.Label ?? key;
        string summary = removed
            ? "Removed the clinic's own value for " + label + "; it uses the default (" + SettingCatalog.Display(key, value) + ") again."
            : "Changed " + label + " from " + SettingCatalog.Display(key, old) + " to " + SettingCatalog.Display(key, value) + ".";
        var entry = AuditLogger.Build(session, AuditModules.Settings, removed ? AuditActions.Reset : AuditActions.Update, summary,
            AuditSeverity.Critical, "Setting", null, key,
            JsonSerializer.Serialize(new Dictionary<string, string> { [key] = old }),
            JsonSerializer.Serialize(new Dictionary<string, string> { [key] = value }),
            clinicId: clinicId, platform: clinicId == null);
        entry.ClinicId = clinicId;
        return entry;
    }

    /// <summary>Settings changes from the audit trail (Change history tab, dashboard card).</summary>
    public async Task<IReadOnlyList<SettingChange>> GetHistoryAsync(DateTime? from, DateTime? to, string key, string scope, int top = 300)
    {
        // scope: null = all, "global", or a clinic id as text.
        const string sql = @"
SELECT TOP (@Top) a.EntityLabel, a.ClinicID, c.ClinicName, a.OldValues, a.NewValues, a.UserName, a.OccurredAt
FROM AuditLog a
LEFT JOIN Clinic c ON c.ClinicID = a.ClinicID
WHERE a.Module = 'Settings' AND a.EntityLabel IS NOT NULL
  AND (@From IS NULL OR a.OccurredAt >= @From) AND (@ToEnd IS NULL OR a.OccurredAt < @ToEnd)
  AND (@K IS NULL OR a.EntityLabel = @K)
  AND (@Scope IS NULL OR (@Scope = 'global' AND a.ClinicID IS NULL) OR (@Scope <> 'global' AND CAST(a.ClinicID AS varchar(20)) = @Scope))
ORDER BY a.OccurredAt DESC, a.AuditID DESC;";
        var list = new List<SettingChange>();
        await using var connection = await Database.OpenAsync();
        await using var command = new SqlCommand(sql, connection);
        command.Parameters.AddWithValue("@Top", top);
        command.Parameters.AddWithValue("@From", (object)from?.Date ?? DBNull.Value);
        command.Parameters.AddWithValue("@ToEnd", (object)to?.Date.AddDays(1) ?? DBNull.Value);
        command.Parameters.AddWithValue("@K", (object)key ?? DBNull.Value);
        command.Parameters.AddWithValue("@Scope", (object)scope ?? DBNull.Value);
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            string k = reader.GetString(0);
            list.Add(new SettingChange
            {
                SettingKey = k,
                ClinicId = reader.IsDBNull(1) ? null : reader.GetInt32(1),
                ClinicName = reader.IsDBNull(2) ? null : reader.GetString(2),
                OldValue = JsonValue(reader.IsDBNull(3) ? null : reader.GetString(3), k),
                NewValue = JsonValue(reader.IsDBNull(4) ? null : reader.GetString(4), k),
                ChangedByName = reader.IsDBNull(5) ? null : reader.GetString(5),
                ChangedAt = reader.GetDateTime(6)
            });
        }
        return list;
    }

    private static string JsonValue(string json, string key)
    {
        if (string.IsNullOrEmpty(json)) return null;
        try { return JsonSerializer.Deserialize<Dictionary<string, string>>(json).TryGetValue(key, out var v) ? v : null; }
        catch (JsonException) { return null; }
    }

    public Task<IReadOnlyList<SettingChange>> GetRecentChangesAsync(int count) => GetHistoryAsync(null, null, null, null, count);

    private static async Task<IReadOnlyList<SystemSetting>> ReadAsync(string sql, Action<SqlParameterCollection> parameters)
    {
        var list = new List<SystemSetting>();
        await using var connection = await Database.OpenAsync();
        await using var command = new SqlCommand(sql, connection);
        parameters(command.Parameters);
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            list.Add(new SystemSetting
            {
                SettingId = reader.GetInt32(0),
                ClinicId = reader.IsDBNull(1) ? null : reader.GetInt32(1),
                ClinicName = reader.IsDBNull(2) ? null : reader.GetString(2),
                SettingKey = reader.GetString(3),
                SettingValue = reader.GetString(4),
                DefaultValue = reader.GetString(5),
                DataType = reader.GetString(6),
                Category = reader.GetString(7),
                AllowClinicOverride = reader.GetBoolean(8),
                UpdatedByName = reader.IsDBNull(9) ? null : reader.GetString(9),
                UpdatedAt = reader.IsDBNull(10) ? null : reader.GetDateTime(10)
            });
        }
        return list;
    }
}
