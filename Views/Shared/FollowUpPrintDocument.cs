using System.Globalization;
using System.Net;
using System.Text;
using VetCare.Helpers;
using VetCare.Models.Entities;

namespace VetCare.Views.Shared;

/// <summary>
/// Printable pages of the Follow-ups page, opened in the browser with the print dialog (black-and-white friendly):
/// tomorrow's reminder list (A4) and a vaccine reminder slip for the owner (A5).
/// </summary>
public static class FollowUpPrintDocument
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    private static string E(string s) => WebUtility.HtmlEncode(s ?? string.Empty);

    /// <summary>"Tomorrow's reminder list": who to call or text about tomorrow's appointments, with a box to tick.</summary>
    public static string BuildTomorrowList(IReadOnlyList<FollowUpItem> reminders, Clinic clinic, DateTime printedAt)
    {
        var tomorrow = printedAt.Date.AddDays(1);
        var html = new StringBuilder();
        html.Append(Head("Tomorrow's reminders – " + tomorrow.ToString("MMM d, yyyy", Inv), "A4", @"
  .head { display: flex; justify-content: space-between; align-items: flex-start; border-bottom: 2px solid #000; padding-bottom: 8px; }
  .logo { height: 46px; width: auto; display: block; } .logo-box { width: 140px; height: 44px; background: #000; }
  .clinic { text-align: right; font-size: 9pt; line-height: 1.35; } .clinic b { font-size: 11pt; }
  h1 { font-size: 16pt; margin: 12px 0 2px; } .sub { font-size: 9.5pt; margin-bottom: 10px; }
  table { width: 100%; border-collapse: collapse; font-size: 9.5pt; }
  th, td { border: 1px solid #000; padding: 5px 6px; text-align: left; vertical-align: top; } th { background: #eee; }
  td.tick { width: 9%; } td.notes { width: 22%; }
  .foot { margin-top: 10px; font-size: 8pt; display: flex; justify-content: space-between; }"));
        html.Append("<div class=\"head\">").Append(RecordPrintDocument.LogoHtml())
            .Append("<div class=\"clinic\"><b>").Append(E(clinic?.ClinicName ?? "VetCare Clinic")).Append("</b><br>")
            .Append(E(clinic?.Address)).Append("<br>").Append(E(clinic?.ContactNo)).Append("</div></div>")
            .Append("<h1>Tomorrow's reminders</h1><div class=\"sub\">Appointments on ").Append(tomorrow.ToString("dddd, MMM d, yyyy", Inv))
            .Append(" · ").Append(reminders.Count).Append(reminders.Count == 1 ? " owner to remind" : " owners to remind").Append("</div>");
        html.Append("<table><tr><th>Time</th><th>Owner</th><th>Contact no.</th><th>Pet</th><th>Visit</th><th>Done</th><th>Notes</th></tr>");
        if (reminders.Count == 0) html.Append("<tr><td colspan=\"7\">No appointments tomorrow.</td></tr>");
        foreach (var r in reminders.OrderBy(x => x.SortDate))
            html.Append("<tr><td>").Append(r.SortDate.ToString("h:mm tt", Inv)).Append("</td><td>").Append(E(r.OwnerName)).Append(r.IsGuest ? " (guest)" : "")
                .Append("</td><td>").Append(E(Validator.FormatPhMobile(r.ContactNo))).Append("</td><td>").Append(E(r.PetName))
                .Append("</td><td>").Append(E(r.DetailsStrong)).Append("</td><td class=\"tick\">☐</td><td class=\"notes\"></td></tr>");
        html.Append("</table><div class=\"foot\"><span>Care reminders only, not for marketing.</span><span>Printed ")
            .Append(printedAt.ToString("MMM d, yyyy h:mm tt", Inv)).Append("</span></div></body></html>");
        return html.ToString();
    }

    /// <summary>A reminder slip for the owner: which vaccine is due (or overdue) and when.</summary>
    public static string BuildVaccineReminder(FollowUpItem item, Clinic clinic, DateTime printedAt)
    {
        var html = new StringBuilder();
        html.Append(Head("Vaccine reminder – " + item.PetName, "A5", @"
  .head { display: flex; justify-content: space-between; align-items: flex-start; border-bottom: 2px solid #000; padding-bottom: 8px; }
  .logo { height: 46px; width: auto; display: block; } .logo-box { width: 140px; height: 44px; background: #000; }
  .clinic { text-align: right; font-size: 8.5pt; line-height: 1.35; } .clinic b { font-size: 11pt; }
  h1 { font-size: 16pt; margin: 14px 0 6px; } p { font-size: 10.5pt; line-height: 1.5; }
  .due { margin: 14px 0; font-size: 15pt; font-weight: bold; text-align: center; border: 2px solid #000; padding: 8px; }
  .foot { margin-top: 14px; font-size: 8pt; text-align: right; }"));
        string due = item.DueDate?.ToString("dddd, MMMM d, yyyy", Inv) ?? "soon";
        bool overdue = item.DueDate != null && item.DueDate.Value.Date < printedAt.Date;
        html.Append("<div class=\"head\">").Append(RecordPrintDocument.LogoHtml())
            .Append("<div class=\"clinic\"><b>").Append(E(clinic?.ClinicName ?? "VetCare Clinic")).Append("</b><br>")
            .Append(E(clinic?.Address)).Append("<br>").Append(E(clinic?.ContactNo)).Append("</div></div>")
            .Append("<h1>Vaccine reminder</h1><p>Dear ").Append(E(item.OwnerName)).Append(",</p><p>")
            .Append(E(item.PetName)).Append(overdue ? "'s " + E(item.VaccineName) + " vaccine was due on:" : "'s " + E(item.VaccineName) + " vaccine is due on:")
            .Append("</p><div class=\"due\">").Append(E(due)).Append("</div><p>")
            .Append(overdue ? "Please book a visit as soon as you can so the protection doesn't lapse." : "Please book a visit before this date so the protection stays up to date.")
            .Append(" Call or text us at ").Append(E(clinic?.ContactNo ?? "the clinic")).Append(" to book.</p>")
            .Append("<div class=\"foot\">Printed ").Append(printedAt.ToString("MMM d, yyyy", Inv)).Append("</div></body></html>");
        return html.ToString();
    }

    private static string Head(string title, string pageSize, string css) => @"<!doctype html>
<html lang=""en""><head><meta charset=""utf-8""><title>" + E(title) + @"</title>
<style>
  @page { size: " + pageSize + @"; margin: 12mm; }
  * { box-sizing: border-box; }
  body { font-family: 'Segoe UI', Arial, sans-serif; color: #000; margin: 0; font-size: 10pt; }
  @media screen { body { max-width: " + (pageSize == "A5" ? "148mm" : "210mm") + @"; margin: 20px auto; padding: 12mm; box-shadow: 0 0 12px rgba(0,0,0,.2); } }" + css + @"
</style></head><body onload=""window.print()"">";
}
