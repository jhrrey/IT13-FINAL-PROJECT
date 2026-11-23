using System.Text.Json;
using VetCare.Models;
using VetCare.Models.Entities;
using VetCare.Models.Repositories;

namespace VetCare.Helpers;

/// <summary>
/// The one way to write the audit trail (Audit Trail module, section 7). Fills in the user, role, computer, clinic and
/// time. <see cref="LogAsync"/> writes right after an action; <see cref="Build"/> makes an entry that a critical action's
/// repository saves inside its own transaction, so both are saved together or neither is (rule 2).
/// Never records passwords, and medical record changes list field names only (rule 6).
/// </summary>
public static class AuditLogger
{
    /// <summary>An entry for the signed-in user. <paramref name="clinicId"/> defaults to the session's clinic.</summary>
    public static AuditEntry Build(UserSession session, string module, string action, string summary, string severity = AuditSeverity.Info,
        string entityType = null, int? entityId = null, string label = null, string oldValues = null, string newValues = null,
        int? clinicId = null, bool platform = false)
    {
        bool superAdmin = session?.IsSuperAdmin == true;
        int? clinic = clinicId ?? session?.ClinicId;
        return new AuditEntry
        {
            ClinicId = clinic,
            // Super Admin actions and anything outside a clinic belong to the platform view.
            IsPlatform = platform || clinic == null || (superAdmin && module is AuditModules.Clinic or AuditModules.ClinicAdmin or AuditModules.Settings or AuditModules.Sync or AuditModules.Login),
            UserId = session == null || session.IsGuest ? null : session.UserId,
            UserName = session?.FullName,
            RoleName = session?.RoleName,
            DeviceId = DeviceIdentity.CurrentDeviceId,
            Module = module,
            Action = action,
            EntityType = entityType,
            EntityId = entityId,
            EntityLabel = label,
            Summary = summary,
            OldValues = oldValues,
            NewValues = newValues,
            Severity = severity,
            OccurredAt = DateTime.Now
        };
    }

    /// <summary>Writes an entry. A failed write never stops the action that already happened.</summary>
    public static async Task LogAsync(UserSession session, string module, string action, string summary, string severity = AuditSeverity.Info,
        string entityType = null, int? entityId = null, string label = null, string oldValues = null, string newValues = null,
        int? clinicId = null, bool platform = false)
    {
        await WriteAsync(Build(session, module, action, summary, severity, entityType, entityId, label, oldValues, newValues, clinicId, platform));
    }

    public static async Task WriteAsync(AuditEntry entry)
    {
        try { await new AuditRepository().InsertAsync(entry); }
        catch (Exception) { /* the action already happened; nothing to roll back */ }
    }

    /// <summary>
    /// The changed fields as Old / New JSON: (name, before, after) triples, only those that differ.
    /// Returns (null, null) when nothing changed.
    /// </summary>
    public static (string Old, string New) Changes(params (string Field, object Before, object After)[] fields)
    {
        var before = new Dictionary<string, string>();
        var after = new Dictionary<string, string>();
        foreach (var (field, b, a) in fields)
        {
            string sb = Text(b), sa = Text(a);
            if (sb == sa) continue;
            before[field] = sb;
            after[field] = sa;
        }
        return before.Count == 0 ? (null, null) : (JsonSerializer.Serialize(before), JsonSerializer.Serialize(after));
    }

    /// <summary>Rule 6: which fields changed, without their text (medical records).</summary>
    public static string FieldNamesOnly(IEnumerable<string> fields)
    {
        var list = fields.ToList();
        return list.Count == 0 ? null : JsonSerializer.Serialize(list.ToDictionary(f => f, _ => "(changed)"));
    }

    /// <summary>The changed field names from a <see cref="Changes"/> result ("diagnosis, treatment").</summary>
    public static string ChangedList(string json)
    {
        if (string.IsNullOrEmpty(json)) return null;
        try { return string.Join(", ", JsonSerializer.Deserialize<Dictionary<string, string>>(json).Keys); }
        catch (JsonException) { return null; }
    }

    private static string Text(object value) => value switch
    {
        null => null,
        DateTime d => d.ToString(d.TimeOfDay == TimeSpan.Zero ? "MMM d, yyyy" : "MMM d, yyyy h:mm tt"),
        decimal m => m.ToString("0.00"),
        bool f => f ? "Yes" : "No",
        _ => value.ToString()?.Trim()
    };
}
