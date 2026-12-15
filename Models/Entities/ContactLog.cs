namespace VetCare.Models.Entities;

/// <summary>
/// A row of the <c>ContactLog</c> table (CRM features): one call, text or visit made to an owner about a follow-up.
/// Never edited or deleted (rule 6). For a guest booking, <see cref="OwnerId"/> is null and the row points to the
/// appointment only; it never stores the guest's name or number.
/// </summary>
public sealed class ContactLog
{
    public int ContactId { get; set; }
    public int ClinicId { get; set; }
    public int? OwnerId { get; set; }
    public int? PetId { get; set; }
    public int? AppointmentId { get; set; }
    public int? VaccinationId { get; set; }
    public int? BillId { get; set; }

    /// <summary>One of <see cref="ContactReasons"/>.</summary>
    public string Reason { get; set; }

    /// <summary>One of <see cref="ContactMethods"/>.</summary>
    public string Method { get; set; }

    /// <summary>One of <see cref="ContactOutcomes"/>.</summary>
    public string Outcome { get; set; }

    /// <summary>A short note (no medical details).</summary>
    public string Notes { get; set; }

    public int ContactedBy { get; set; }
    public DateTime ContactedAt { get; set; }
    public string SyncStatus { get; set; }

    // Display (joined) -----------------------------------------------------------------------------------
    public string ContactedByName { get; set; }
    public string PetName { get; set; }
}

public static class ContactReasons
{
    public const string VaccineDue = "VaccineDue";
    public const string Reminder = "Reminder";
    public const string MissedAppointment = "MissedAppointment";
    public const string UnpaidBalance = "UnpaidBalance";
    public const string Inactive = "Inactive";
    public const string Other = "Other";

    public static string Label(string reason) => reason switch
    {
        VaccineDue => "Vaccine",
        Reminder => "Reminder",
        MissedAppointment => "Missed",
        UnpaidBalance => "Unpaid",
        Inactive => "Not seen",
        _ => "Other"
    };

    /// <summary>Pill colours (background key, text key): Vaccine mint, Reminder pale blue, Missed light orange, Unpaid amber, Not seen light gray.</summary>
    public static (string Background, string Text) ColorsFor(string reason) => reason switch
    {
        VaccineDue => ("Mint", "CompletedText"),
        Reminder => ("PaleBlue", "Navy"),
        MissedAppointment => ("OrangeSoft", "Orange"),
        UnpaidBalance => ("WarningSoft", "Warning"),
        _ => ("NeutralSoft", "BodyText")
    };
}

public static class ContactMethods
{
    public const string Call = "Call";
    public const string Text = "Text";
    public const string MessagingApp = "Messaging app";
    public const string InPerson = "In person";

    public static readonly IReadOnlyList<string> All = new[] { Call, Text, MessagingApp, InPerson };

    public static string IconFor(string method) => method switch
    {
        Call => "phone",
        Text => "message-square",
        MessagingApp => "messages-square",
        _ => "user"
    };
}

public static class ContactOutcomes
{
    public const string WillBook = "Reached - will book";
    public const string Declined = "Reached - declined";
    public const string NoAnswer = "No answer";
    public const string WrongNumber = "Wrong number";
    public const string Booked = "Appointment booked";

    public static readonly IReadOnlyList<string> All = new[] { WillBook, Declined, NoAnswer, WrongNumber, Booked };

    /// <summary>Rule 4: these hide the row for the whole time its reason lasts, not just the snooze days.</summary>
    public static bool HidesForWholeReason(string outcome) => outcome is Declined or WrongNumber;

    /// <summary>Chip colours: booked / will book mint, no answer amber, declined / wrong number light red.</summary>
    public static (string Background, string Text) ColorsFor(string outcome) => outcome switch
    {
        WillBook or Booked => ("Mint", "CompletedText"),
        NoAnswer => ("WarningSoft", "Warning"),
        _ => ("DangerSoft", "DangerHover")
    };
}

/// <summary>The Follow-ups tabs.</summary>
public enum FollowUpTab { All, Vaccines, Reminders, Missed, Unpaid, NotSeen }

/// <summary>
/// One row of the Follow-ups list (calculated each time, never saved). <see cref="Key"/> identifies what it is about
/// (the vaccination, appointment, bill or owner) so its contact logs can be matched.
/// </summary>
public sealed class FollowUpItem
{
    public string Reason { get; set; }
    public int? OwnerId { get; set; }
    public string OwnerName { get; set; }
    public string ContactNo { get; set; }
    public int? PetId { get; set; }
    public string PetName { get; set; }
    public string Species { get; set; }

    public int? AppointmentId { get; set; }
    public int? VaccinationId { get; set; }
    public int? BillId { get; set; }

    /// <summary>"Anti-rabies due Dec 05 · 7 days left", "Missed Nov 20, 9:00 AM", "Balance ₱570.00 · 9 days" …</summary>
    public string Details { get; set; }

    /// <summary>The part of <see cref="Details"/> shown in bold (red when <see cref="Urgent"/>).</summary>
    public string DetailsStrong { get; set; }

    /// <summary>Overdue vaccine: the details are red.</summary>
    public bool Urgent { get; set; }

    /// <summary>For sorting: the due date, the appointment time, the bill date or the last visit.</summary>
    public DateTime SortDate { get; set; }

    /// <summary>A guest booking (never registered): no owner record, only the appointment.</summary>
    public bool IsGuest => OwnerId == null;

    public string VaccineName { get; set; }
    public DateTime? DueDate { get; set; }

    // The latest contact about this row (null = never contacted).
    public DateTime? LastContactedAt { get; set; }
    public string LastOutcome { get; set; }

    /// <summary>Hidden by rule 4 (contacted recently, or declined / wrong number for this reason).</summary>
    public bool Snoozed { get; set; }

    public string Key => Reason switch
    {
        ContactReasons.VaccineDue => "V" + VaccinationId,
        ContactReasons.UnpaidBalance => "B" + BillId,
        ContactReasons.Inactive => "O" + OwnerId,
        _ => "A" + AppointmentId
    };
}

/// <summary>The four summary cards and the tab counts (rows that are not hidden).</summary>
public sealed record FollowUpSummary(int ToContact, int Vaccines, int Reminders, int Missed, int Unpaid, int NotSeen);

/// <summary>The Owner history summary card (calculated, never saved).</summary>
public sealed class OwnerHistory
{
    public DateTime ClientSince { get; set; }
    public int Pets { get; set; }
    public int TotalVisits { get; set; }
    public DateTime? LastVisit { get; set; }
    public DateTime? NextAppointment { get; set; }
    public decimal TotalBilled { get; set; }
    public decimal TotalPaid { get; set; }
    public decimal Outstanding => Math.Max(0, TotalBilled - TotalPaid);
    public int NoShows { get; set; }
}

/// <summary>One past visit on the owner's visit timeline.</summary>
public sealed record OwnerVisit(DateTime When, string PetName, string Species, string Reason, string VetName);
