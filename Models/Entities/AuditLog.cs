namespace VetCare.Models.Entities;

/// <summary>A row of the <c>AuditLog</c> table: one action — who, what, when, where. Never edited or deleted.</summary>
public sealed class AuditEntry
{
    public long AuditId { get; set; }
    public Guid AuditKey { get; set; } = Guid.NewGuid();
    public int? ClinicId { get; set; }
    public string ClinicName { get; set; }

    /// <summary>Shown to the Super Admin (clinic approvals, clinic admins, global settings, devices, Super Admin logins).</summary>
    public bool IsPlatform { get; set; }

    public int? UserId { get; set; }
    public string UserName { get; set; }
    public string RoleName { get; set; }
    public int? DeviceId { get; set; }
    public string DeviceName { get; set; }
    public string Module { get; set; }
    public string Action { get; set; }
    public string EntityType { get; set; }
    public int? EntityId { get; set; }
    public string EntityLabel { get; set; }
    public string Summary { get; set; }

    /// <summary>Changed fields before / after, as JSON ({"Field":"value"}); for medical records only the field names.</summary>
    public string OldValues { get; set; }
    public string NewValues { get; set; }

    public string Severity { get; set; } = AuditSeverity.Info;
    public DateTime OccurredAt { get; set; } = DateTime.Now;
    public DateTime CreatedAt { get; set; }
    public string SyncStatus { get; set; } = "Synced";

    /// <summary>Made offline and received by the server later.</summary>
    public bool SyncedLater => CreatedAt - OccurredAt > TimeSpan.FromMinutes(5);
}

public static class AuditSeverity
{
    public const string Info = "Info";
    public const string Important = "Important";
    public const string Critical = "Critical";
    public static readonly string[] All = { Info, Important, Critical };
}

public static class AuditModules
{
    public const string Login = "Login";
    public const string Owner = "Owner";
    public const string FollowUp = "FollowUp";
    public const string Pet = "Pet";
    public const string Appointment = "Appointment";
    public const string MedicalRecord = "MedicalRecord";
    public const string Vaccination = "Vaccination";
    public const string Pharmacy = "Pharmacy";
    public const string Billing = "Billing";
    public const string User = "User";
    public const string Clinic = "Clinic";
    public const string ClinicAdmin = "ClinicAdmin";
    public const string Settings = "Settings";
    public const string Sync = "Sync";
    public const string Reports = "Reports";
    public const string Audit = "Audit";

    public static readonly string[] ClinicModules = { Login, Owner, FollowUp, Pet, Appointment, MedicalRecord, Vaccination, Pharmacy, Billing, User, Settings, Sync, Reports, Audit };
    public static readonly string[] PlatformModules = { Login, Clinic, ClinicAdmin, Settings, Sync, Audit };

    public static string Label(string module) => module switch
    {
        MedicalRecord => "Medical record",
        FollowUp => "Follow-up",
        ClinicAdmin => "Clinic admin",
        Audit => "Audit trail",
        _ => module
    };
}

public static class AuditActions
{
    public const string Create = "Create";
    public const string Update = "Update";
    public const string Archive = "Archive";
    public const string Restore = "Restore";
    public const string Void = "Void";
    public const string Login = "Login";
    public const string LoginFailed = "LoginFailed";
    public const string Locked = "Locked";
    public const string Logout = "Logout";
    public const string Approve = "Approve";
    public const string Reject = "Reject";
    public const string Activate = "Activate";
    public const string Deactivate = "Deactivate";
    public const string Reset = "Reset";
    public const string Adjust = "Adjust";
    public const string Print = "Print";
    public const string Export = "Export";
    public const string Cleanup = "Cleanup";
    public const string Dispense = "Dispense";
    public const string NotDispensed = "NotDispensed";
    public const string Undo = "Undo";

    public static readonly string[] All =
        { Create, Update, Archive, Restore, Void, Login, LoginFailed, Locked, Logout, Approve, Reject, Activate, Deactivate, Reset, Adjust, Print, Export, Cleanup, Dispense, NotDispensed, Undo };

    public static string Label(string action) => action switch
    {
        LoginFailed => "Login failed",
        Locked => "Account locked",
        NotDispensed => "Not dispensed",
        _ => action
    };
}

/// <summary>Audit trail filters (and the tab: "all", "security", "critical").</summary>
public sealed class AuditQuery
{
    public DateTime From { get; set; } = DateTime.Today.AddDays(-6);
    public DateTime To { get; set; } = DateTime.Today;
    public int? UserId { get; set; }
    public int? ClinicId { get; set; }
    public string Module { get; set; }
    public string Action { get; set; }
    public string Severity { get; set; }
    public string Search { get; set; }
    public string Tab { get; set; } = "all";
    public int Page { get; set; } = 1;
    public int PageSize { get; set; } = 25;
}

/// <summary>Who may see what: one clinic (Administrator) or platform events (Super Admin).</summary>
public sealed record AuditScope(int? ClinicId, bool Platform);

/// <summary>The four summary cards.</summary>
public sealed record AuditSummary(int EventsToday, int CriticalWeek, int FailedLoginsWeek, string MostActiveUser, int MostActiveCount);
