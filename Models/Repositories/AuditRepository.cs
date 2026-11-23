using Microsoft.Data.SqlClient;
using VetCare.Models.Data;
using VetCare.Models.Entities;

namespace VetCare.Models.Repositories;

/// <summary>
/// SQL for the <c>AuditLog</c> table. Insert and read only (Audit Trail rule 1): there is no update or delete of entries,
/// except the retention cleanup of entries older than the retention period.
/// </summary>
public sealed class AuditRepository
{
    private const string Columns = @"
a.AuditID, a.AuditKey, a.ClinicID, c.ClinicName, a.IsPlatform, a.UserID, a.UserName, a.RoleName, a.DeviceID, d.DeviceName,
a.Module, a.Action, a.EntityType, a.EntityID, a.EntityLabel, a.Summary, a.OldValues, a.NewValues, a.Severity,
a.OccurredAt, a.CreatedAt, a.SyncStatus";

    private const string From = @"
FROM AuditLog a
LEFT JOIN Clinic c ON c.ClinicID = a.ClinicID
LEFT JOIN Device d ON d.DeviceID = a.DeviceID";

    // Writes ----------------------------------------------------------------------------------------------------

    public async Task InsertAsync(AuditEntry entry)
    {
        await using var connection = await Database.OpenAsync();
        await InsertAsync(entry, connection, null);
    }

    /// <summary>Inserts inside the caller's transaction, so the action and its entry are saved together (rule 2).</summary>
    internal static async Task InsertAsync(AuditEntry e, SqlConnection connection, SqlTransaction transaction)
    {
        const string sql = @"
IF NOT EXISTS (SELECT 1 FROM AuditLog WHERE AuditKey = @Key)
INSERT INTO AuditLog (AuditKey, ClinicID, IsPlatform, UserID, UserName, RoleName, DeviceID, Module, Action, EntityType, EntityID,
                      EntityLabel, Summary, OldValues, NewValues, Severity, OccurredAt, SyncStatus)
VALUES (@Key, @C, @P, @U, @UName, @Role, @Dev, @Module, @Action, @Type, @Id, @Label, @Summary, @Old, @New, @Sev, @At, @Sync);";
        await using var command = new SqlCommand(sql, connection, transaction);
        object N(object v) => v ?? DBNull.Value;
        string Cut(string s, int max) => s == null ? null : s.Length <= max ? s : s.Substring(0, max - 1) + "…";
        command.Parameters.AddWithValue("@Key", e.AuditKey);
        command.Parameters.AddWithValue("@C", N(e.ClinicId));
        command.Parameters.AddWithValue("@P", e.IsPlatform);
        command.Parameters.AddWithValue("@U", N(e.UserId));
        command.Parameters.AddWithValue("@UName", N(Cut(e.UserName, 100)));
        command.Parameters.AddWithValue("@Role", N(Cut(e.RoleName, 30)));
        command.Parameters.AddWithValue("@Dev", N(e.DeviceId));
        command.Parameters.AddWithValue("@Module", e.Module);
        command.Parameters.AddWithValue("@Action", e.Action);
        command.Parameters.AddWithValue("@Type", N(Cut(e.EntityType, 40)));
        command.Parameters.AddWithValue("@Id", N(e.EntityId));
        command.Parameters.AddWithValue("@Label", N(Cut(e.EntityLabel, 150)));
        command.Parameters.AddWithValue("@Summary", Cut(e.Summary ?? e.Action, 255));
        command.Parameters.AddWithValue("@Old", N(e.OldValues));
        command.Parameters.AddWithValue("@New", N(e.NewValues));
        command.Parameters.AddWithValue("@Sev", e.Severity);
        command.Parameters.AddWithValue("@At", e.OccurredAt);
        command.Parameters.AddWithValue("@Sync", e.SyncStatus ?? "Synced");
        await command.ExecuteNonQueryAsync();
    }

    // Reads ------------------------------------------------------------------------------------------------------

    /// <summary>The WHERE clause for a scope (rules 3 and 4) and the query's filters.</summary>
    private static string Where(SqlCommand command, AuditScope scope, AuditQuery q)
    {
        var parts = new List<string> { "a.OccurredAt >= @From", "a.OccurredAt < @ToEnd" };
        command.Parameters.AddWithValue("@From", q.From.Date);
        command.Parameters.AddWithValue("@ToEnd", q.To.Date.AddDays(1));
        if (scope.Platform)
        {
            parts.Add("(a.IsPlatform = 1 OR a.ClinicID IS NULL)");
            if (q.ClinicId != null) { parts.Add("a.ClinicID = @Clinic"); command.Parameters.AddWithValue("@Clinic", q.ClinicId); }
        }
        else
        {
            parts.Add("a.ClinicID = @Scope");
            command.Parameters.AddWithValue("@Scope", scope.ClinicId ?? -1);
        }
        if (q.UserId != null) { parts.Add("a.UserID = @User"); command.Parameters.AddWithValue("@User", q.UserId); }
        if (!string.IsNullOrEmpty(q.Module)) { parts.Add("a.Module = @Module"); command.Parameters.AddWithValue("@Module", q.Module); }
        if (!string.IsNullOrEmpty(q.Action)) { parts.Add("a.Action = @Action"); command.Parameters.AddWithValue("@Action", q.Action); }
        if (!string.IsNullOrEmpty(q.Severity)) { parts.Add("a.Severity = @Sev"); command.Parameters.AddWithValue("@Sev", q.Severity); }
        if (!string.IsNullOrWhiteSpace(q.Search))
        {
            parts.Add("(a.Summary LIKE @Search OR a.EntityLabel LIKE @Search OR a.UserName LIKE @Search)");
            command.Parameters.AddWithValue("@Search", "%" + q.Search.Trim().Replace("[", "[[]").Replace("%", "[%]").Replace("_", "[_]") + "%");
        }
        if (q.Tab == "security") parts.Add("a.Module = 'Login'");
        if (q.Tab == "critical") parts.Add("a.Severity = 'Critical'");
        return string.Join(" AND ", parts);
    }

    public async Task<PagedResult<AuditEntry>> SearchAsync(AuditScope scope, AuditQuery q)
    {
        var list = new List<AuditEntry>();
        int total;
        await using var connection = await Database.OpenAsync();
        await using var command = new SqlCommand { Connection = connection };
        string where = Where(command, scope, q);
        command.CommandText = @"
WITH Rows AS (SELECT " + Columns + ", ROW_NUMBER() OVER (ORDER BY a.OccurredAt DESC, a.AuditID DESC) AS RowNum " + From + " WHERE " + where + @")
SELECT * FROM Rows WHERE RowNum BETWEEN @First AND @Last ORDER BY RowNum;
SELECT COUNT(*) " + From + " WHERE " + where + ";";
        command.Parameters.AddWithValue("@First", (q.Page - 1) * q.PageSize + 1);
        command.Parameters.AddWithValue("@Last", q.Page * q.PageSize);
        await using (var reader = await command.ExecuteReaderAsync())
        {
            while (await reader.ReadAsync()) list.Add(Read(reader));
            await reader.NextResultAsync();
            await reader.ReadAsync();
            total = reader.GetInt32(0);
        }
        return new PagedResult<AuditEntry>(list, total, q.Page, q.PageSize);
    }

    public async Task<AuditEntry> GetByIdAsync(long auditId)
    {
        await using var connection = await Database.OpenAsync();
        await using var command = new SqlCommand("SELECT " + Columns + From + " WHERE a.AuditID = @ID;", connection);
        command.Parameters.AddWithValue("@ID", auditId);
        await using var reader = await command.ExecuteReaderAsync();
        return await reader.ReadAsync() ? Read(reader) : null;
    }

    /// <summary>Events today, Critical (7 days), failed logins (7 days) and the most active user today.</summary>
    public async Task<AuditSummary> GetSummaryAsync(AuditScope scope, DateTime today)
    {
        await using var connection = await Database.OpenAsync();
        await using var command = new SqlCommand { Connection = connection };
        string where = Where(command, scope, new AuditQuery { From = today.AddDays(-6), To = today });
        command.CommandText = @"
SELECT SUM(CASE WHEN a.OccurredAt >= @Today THEN 1 ELSE 0 END),
       SUM(CASE WHEN a.Severity = 'Critical' THEN 1 ELSE 0 END),
       SUM(CASE WHEN a.Action = 'LoginFailed' THEN 1 ELSE 0 END)
" + From + " WHERE " + where + @";
SELECT TOP 1 a.UserName, COUNT(*) " + From + " WHERE " + where + @" AND a.OccurredAt >= @Today AND a.UserID IS NOT NULL
GROUP BY a.UserName ORDER BY COUNT(*) DESC;";
        command.Parameters.AddWithValue("@Today", today.Date);
        await using var reader = await command.ExecuteReaderAsync();
        await reader.ReadAsync();
        int At(int i) => reader.IsDBNull(i) ? 0 : reader.GetInt32(i);
        var (events, critical, failed) = (At(0), At(1), At(2));
        await reader.NextResultAsync();
        string user = null;
        int count = 0;
        if (await reader.ReadAsync()) { user = reader.IsDBNull(0) ? null : reader.GetString(0); count = reader.GetInt32(1); }
        return new AuditSummary(events, critical, failed, user, count);
    }

    /// <summary>The people who appear in the log (the User filter).</summary>
    public async Task<IReadOnlyList<(int Id, string Name)>> GetUsersAsync(AuditScope scope)
    {
        var list = new List<(int, string)>();
        await using var connection = await Database.OpenAsync();
        await using var command = new SqlCommand { Connection = connection };
        string where = Where(command, scope, new AuditQuery { From = DateTime.Today.AddYears(-5), To = DateTime.Today });
        command.CommandText = "SELECT a.UserID, MAX(a.UserName) " + From + " WHERE " + where + " AND a.UserID IS NOT NULL GROUP BY a.UserID ORDER BY MAX(a.UserName);";
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync()) list.Add((reader.GetInt32(0), reader.IsDBNull(1) ? "User " + reader.GetInt32(0) : reader.GetString(1)));
        return list;
    }

    // Bell --------------------------------------------------------------------------------------------------------

    /// <summary>Critical events in the scope after the user last opened the bell (rule 7).</summary>
    public async Task<IReadOnlyList<AuditEntry>> GetUnreadCriticalAsync(AuditScope scope, int userId, int top)
    {
        var list = new List<AuditEntry>();
        await using var connection = await Database.OpenAsync();
        await using var command = new SqlCommand { Connection = connection };
        string where = Where(command, scope, new AuditQuery { From = DateTime.Today.AddDays(-30), To = DateTime.Today, Tab = "critical" });
        command.CommandText = "SELECT TOP (@Top) " + Columns + From + " WHERE " + where + @"
  AND a.OccurredAt > ISNULL((SELECT AuditSeenAt FROM [User] WHERE UserID = @Me), '19000101') AND ISNULL(a.UserID, 0) <> @Me
ORDER BY a.OccurredAt DESC;";
        command.Parameters.AddWithValue("@Top", top);
        command.Parameters.AddWithValue("@Me", userId);
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync()) list.Add(Read(reader));
        return list;
    }

    public async Task MarkSeenAsync(int userId)
    {
        await using var connection = await Database.OpenAsync();
        await using var command = new SqlCommand("UPDATE [User] SET AuditSeenAt = GETDATE() WHERE UserID = @U;", connection);
        command.Parameters.AddWithValue("@U", userId);
        await command.ExecuteNonQueryAsync();
    }

    // Retention ----------------------------------------------------------------------------------------------------

    /// <summary>Rule 9: removes entries older than <paramref name="days"/>; Critical entries are kept twice as long.</summary>
    public async Task<int> CleanupAsync(int days)
    {
        const string sql = @"
DELETE FROM AuditLog
WHERE (Severity <> 'Critical' AND OccurredAt < DATEADD(day, -@Days, GETDATE()))
   OR (Severity = 'Critical' AND OccurredAt < DATEADD(day, -2 * @Days, GETDATE()));
SELECT @@ROWCOUNT;";
        await using var connection = await Database.OpenAsync();
        await using var command = new SqlCommand(sql, connection);
        command.Parameters.AddWithValue("@Days", days);
        return Convert.ToInt32(await command.ExecuteScalarAsync());
    }

    private static AuditEntry Read(SqlDataReader r)
    {
        string S(int i) => r.IsDBNull(i) ? null : r.GetString(i);
        int? I(int i) => r.IsDBNull(i) ? null : r.GetInt32(i);
        return new AuditEntry
        {
            AuditId = r.GetInt64(0),
            AuditKey = r.GetGuid(1),
            ClinicId = I(2),
            ClinicName = S(3),
            IsPlatform = r.GetBoolean(4),
            UserId = I(5),
            UserName = S(6),
            RoleName = S(7),
            DeviceId = I(8),
            DeviceName = S(9),
            Module = r.GetString(10),
            Action = r.GetString(11),
            EntityType = S(12),
            EntityId = I(13),
            EntityLabel = S(14),
            Summary = r.GetString(15),
            OldValues = S(16),
            NewValues = S(17),
            Severity = r.GetString(18),
            OccurredAt = r.GetDateTime(19),
            CreatedAt = r.GetDateTime(20),
            SyncStatus = S(21)
        };
    }
}
