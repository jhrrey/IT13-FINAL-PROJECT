# VetCare – CRM Features ("Follow-ups" and "Owner history summary")

**Purpose:** Make the CRM side of VetCare stronger, so the clinic can keep in touch with owners and see each owner's history at a glance.
**Sidebar location:** PET CARE → **Follow-ups** (new page). The owner history summary appears inside the existing Owner details page.
**Used by:** Cashier/Staff (full access), Administrator (view + summary), Veterinarian (owner visit history only, no money)
**Tables:** **ContactLog (new)**. Everything else is calculated from existing tables (Appointment, Vaccination, Bill, Owner, Pet).

---

## 1. What these features do

### A. Follow-ups page
One page that shows **who the clinic should contact today and why**, and records the result. It pulls from data VetCare already has, so staff don't have to search in several modules.

| Reason | Who shows up | Source (already in the system) |
|---|---|---|
| **Vaccine due / overdue** | Pets whose next vaccine is due soon or already late | Vaccination.NextDueDate |
| **Tomorrow's appointments** | Owners with a Scheduled appointment tomorrow (reminder call or text) | Appointment |
| **Missed appointment** | Appointments marked No-show in the last 14 days | Appointment (Status = No-show) |
| **Unpaid balance** | Bills that are Unpaid or Partial for more than 7 days | Bill |
| **Not seen in a long time** | Owners with no visit in the last 12 months | Appointment (Completed) |

Each row has the owner's contact number and a **Log contact** button. The staff calls or texts the owner outside the system (no SMS service needed), then records what happened.

### B. Owner history summary
A summary card at the top of the Owner details page that shows the owner's full picture: how long they've been a client, how often they visit, how much they've spent, and any balance or no-shows.

---

## 2. Data used

### ContactLog table (new, add to the ERD)
| Field | Type | Notes |
|---|---|---|
| ContactID | UNIQUEIDENTIFIER (PK) | Created automatically |
| ClinicID | UNIQUEIDENTIFIER (FK) | Set automatically from `Session.ClinicID` |
| OwnerID | UNIQUEIDENTIFIER (FK, nullable) | The owner contacted. **NULL for guest bookings** that were never registered |
| PetID | UNIQUEIDENTIFIER (FK, nullable) | The pet the follow-up is about |
| AppointmentID | UNIQUEIDENTIFIER (FK, nullable) | Used for missed appointments and reminders |
| VaccinationID | UNIQUEIDENTIFIER (FK, nullable) | Used for vaccine follow-ups |
| BillID | UNIQUEIDENTIFIER (FK, nullable) | Used for unpaid balance follow-ups |
| Reason | VARCHAR(20) | VaccineDue, Reminder, MissedAppointment, UnpaidBalance, Inactive, Other |
| Method | VARCHAR(20) | Call, Text, Messaging app, In person |
| Outcome | VARCHAR(25) | Reached - will book, Reached - declined, No answer, Wrong number, Appointment booked |
| Notes | VARCHAR(255), nullable | Short note, e.g., "Will come Saturday" |
| ContactedBy | UNIQUEIDENTIFIER (FK → User) | The staff member |
| ContactedAt | DATETIME | Set automatically |
| CreatedAt, UpdatedAt, IsDeleted, SyncStatus | Sync fields | Handled automatically |

- **Guest privacy:** a ContactLog row never stores a guest's name or number. It points to the appointment only, so when the guest info is cleared after 30 days, nothing personal is left behind.
- Do **not** write medical details in Notes.

### Calculated values (not saved)
**Follow-up list:** built by queries each time the page opens. A row disappears from the list when its reason is solved (vaccine given, bill paid, appointment booked) or when it was contacted recently.

**Owner history summary:**
| Value | How it's calculated |
|---|---|
| Client since | Owner's CreatedAt |
| Pets | Number of active pets |
| Total visits | Completed appointments for the owner's pets |
| Last visit | Latest completed appointment date |
| Next appointment | Earliest Scheduled appointment, if any |
| Total billed | Sum of bill totals (excluding Void) |
| Total paid | Sum of payments |
| Outstanding balance | Total billed − total paid |
| No-shows | Number of No-show appointments (registered owners only) |

### New clinic settings (System Settings, rows only)
| Setting | Key | Default | Allowed values | Clinic override |
|---|---|---|---|---|
| Missed appointment follow-up window (days) | `Crm.MissedWindowDays` | 14 | 7–30 | Yes |
| Unpaid bill follow-up after (days) | `Crm.UnpaidAfterDays` | 7 | 1–60 | Yes |
| "Not seen" after (months) | `Crm.InactiveMonths` | 12 | 6–36 | Yes |
| Hide a contacted row for (days) | `Crm.SnoozeDays` | 3 | 1–14 | Yes |

---

## 3. Screens

### A. Follow-ups page
- **Summary cards:** To contact today, Vaccines due or overdue, Missed appointments, Unpaid balances.
- **Tabs:** All, Vaccines, Reminders (tomorrow), Missed, Unpaid, Not seen. Each tab has a count.
- **Toolbar:** search (owner, pet, contact no.), a "Hide contacted" switch (on by default), species filter.
- **Table columns:** Reason pill, Owner, Contact no. (with a copy button), Pet, Details (e.g., "Anti-rabies due Dec 05 · 7 days left", "Missed Nov 20, 9:00 AM", "Balance ₱570.00"), Last contacted (date + outcome), Actions.
- **Actions:** **Log contact**, **Book appointment** (opens the Appointments booking panel with the owner and pet filled in), and for vaccines **Print reminder**.
- **Print list:** "Tomorrow's reminder list" prints the contact list for tomorrow's appointments.

### B. Log contact panel (slide-in)
- Shows who and why (read only), then: **Method** chips, **Outcome** dropdown, optional **Notes**.
- Buttons: Cancel, **Save**. If the outcome is "Reached - will book", a shortcut button **Book appointment now** appears.

### C. Contact history
- Inside Owner details: a **Contact history** tab, listing date, reason, method, outcome, notes, and staff name.

### D. Owner history summary (Owner details page)
- A card row at the top: Client since, Pets, Total visits, Last visit, Next appointment, Total billed, Total paid, Outstanding balance, No-shows.
- Below it, a **visit timeline** of the owner's past visits (date, pet, reason, vet).
- **Veterinarians** see the visit timeline and counts only. The money values (Total billed, Total paid, Outstanding balance) are hidden for them.

### E. Dashboard link
- Staff dashboard gets a small card: **"Follow-ups today: 12"** that opens the Follow-ups page.

---

## 4. Rules (checked in FollowUpController)

1. Only **Cashier/Staff** can log contacts. The **Administrator** can view the page and the contact history.
2. Users only see their **own clinic's** data (`Session.ClinicID`).
3. A row appears in a tab only while its **reason is still true** (the vaccine is still due, the bill is still unpaid, and so on). It disappears automatically when solved.
4. After a contact is logged, the row is **hidden for 3 days** (`Crm.SnoozeDays`), unless "Hide contacted" is turned off. "Wrong number" and "Reached - declined" hide it for the full window of that reason.
5. **Missed appointments** only appear for **14 days**. For guests, contact info is also cleared after **30 days**, so it is never kept longer than needed.
6. **Contact logs can't be deleted.** A mistake is fixed by adding a new log entry.
7. **No marketing messages.** The list is only for care reminders, missed visits and balances.
8. Owner summary money values (billed, paid, balance) are visible only to **Cashier/Staff and Administrator**.
9. **Voided bills** are not counted in Total billed.
10. An owner with an unpaid balance still **can't be archived** (same rule as the Owner module).

---

## 5. Offline / online sync

- The Follow-ups page works **offline** using the data on the computer.
- A contact log saved offline is marked **Pending**, and sent on the next sync.
- Each log is a **new row**, so there are no conflicts between computers. If two staff members log a contact for the same row, both entries are kept.
- The list shows data **as of the last sync**. A small note says "Last synced 10:05 AM".

---

## 6. MVC files

| Layer | File |
|---|---|
| Model | `Models/Entities/ContactLog.cs` |
| Model | `Models/Repositories/ContactLogRepository.cs` |
| Model (used) | `AppointmentRepository.cs`, `VaccinationRepository.cs`, `BillingRepository.cs`, `OwnerRepository.cs` |
| Controller | `Controllers/FollowUpController.cs` |
| Controller | `Controllers/OwnerController.cs` (new `GetOwnerSummary`) |
| View | `Views/Staff/FollowUpsPage.xaml` |
| View | `Views/Shared/LogContactPanel.xaml` |
| View | `Views/Shared/OwnerSummaryCard.xaml` (used in the Owner details page) |
| View | `Views/Shared/ContactHistoryTab.xaml` |

**FollowUpController methods**
- `GetFollowUps(tab, search, hideContacted)`
- `GetFollowUpSummary()` (the four cards)
- `GetTomorrowReminders()` (printable list)
- `LogContact(contact)`
- `GetContactHistory(ownerId)`

**OwnerController (new method)**
- `GetOwnerSummary(ownerId)` (visits, totals, balance, no-shows, next appointment)

---

## 7. Other files to update

| File | Update |
|---|---|
| `VetCare_Owner_Module.md` | Add the Owner history summary card and the Contact history tab |
| `VetCare_Dashboard_Module.md` | Add the "Follow-ups today" card to the staff dashboard |
| `VetCare_Vaccination_Module.md` | Link the "follow up" action to the Log contact panel |
| `VetCare_System_Settings_Module.md` | Add the four `Crm.` settings |
| `VetCare_User_Management_Module.md` | Add "Follow-ups" to the permission table (Staff full, Admin view) |
| `VetCare_Project_Overview.md` | Add the Follow-ups page, ContactLog (19 tables), and the CRM description |
| `VetCare_MVC_Structure.md` | Add the new controller, repository and views |
| ERD (`gen_erd.py`) | Add the ContactLog table |

---

## 8. UI build prompt

```
Build the "Follow-ups" page for the VetCare veterinary clinic management system, plus an "Owner history summary" card for the existing Owner details page. The Follow-ups page sits to the right of the existing VetCare sidebar. Add the item "Follow-ups" (icon: phone-call) under PET CARE, and make it active (light cyan #B8F0F2 background, bold navy text). Keep the same clean, light, rounded style.

DESIGN TOKENS
- Page background: #F5FAFD
- Primary navy: #0A2E4F
- Accent orange (primary buttons): #D4421C, hover #B83715
- Body text gray: #5B6B7B
- Light cyan: #B8F0F2 / #D3EEF8
- Mint: #C4F1E1, Pale blue: #DCEBFB, Light orange: #FDE8E1, Amber: #FFF4E0, Light gray: #EEF1F4, Light red: #FDE2E2
- Borders: 1px #CFE3EC
- Cards: white, 12px radius, 1px border, very soft shadow
- Fonts: headings "Nunito" (800), body "DM Sans" (400/500); money uses tabular numbers
- Icons: Lucide outline, 20px, stroke 1.75
- Buttons: 6px radius, 44px tall

=== PAGE: FOLLOW-UPS ===

PAGE HEADER
- Eyebrow (13px, uppercase, orange): "PET CARE"
- Title (32px, Nunito 800, navy): "Follow-ups"
- Subtitle (gray): "Who to contact today, and why."
- Right side: outline button "Print tomorrow's reminders" (printer icon) and small gray text "Last synced 10:05 AM".

SUMMARY CARDS (4 in a row)
- "To contact today" (phone-call icon, light-cyan circle) — "12"
- "Vaccines due or overdue" (syringe icon, mint circle) — "7"
- "Missed appointments" (calendar-x icon, light-orange circle) — "3"
- "Unpaid balances" (receipt icon, amber circle) — "2"
Each card: 44px icon circle, big number (28px navy Nunito 800), gray label.

TABS
- "All" (active: orange text + 2px orange underline), "Vaccines", "Reminders (tomorrow)", "Missed", "Unpaid", "Not seen". Each with a small count pill.

TOOLBAR
- Search "Search owner, pet, or contact no.", "All species" dropdown, and a toggle "Hide contacted" (on by default).

TABLE (white card)
- Columns: Reason (pill), Owner (bold navy), Contact no. (with a small copy icon), Pet (species icon + name), Details, Last contacted, Actions.
- Reason pills: Vaccine = mint, Reminder = pale blue, Missed = light orange, Unpaid = amber, Not seen = light gray.
- Details: gray text, with the urgent part in bold, e.g., "Anti-rabies due Dec 05 · 7 days left", "Anti-rabies · 12 days overdue" (red), "Missed Nov 20, 9:00 AM", "Balance ₱570.00 · 9 days", "Last visit Oct 2025".
- Last contacted: date plus a small outcome chip, e.g., "Nov 25 · No answer" (amber), or a gray "Never".
- Actions: orange small button "Log contact" (phone icon) and a navy outline small button "Book" (calendar-plus icon). Vaccines also have a three-dot menu item "Print reminder".
- Row hover: #F2F8FB.
- Pagination: "Showing 1–10 of 12".
- Empty state: phone-call icon in a mint circle, "All caught up!", subtext "No one needs a follow-up right now."

SAMPLE DATA (today = Nov 28, 2026)
- Vaccine — Juan Dela Cruz — 0917 123 4567 — Bantay (Dog) — "Anti-rabies due Dec 05 · 7 days left" — Never
- Vaccine — Ana Villanueva — 0918 222 3344 — Snow (Cat) — "5-in-1 · 12 days overdue" (red) — Nov 25 · No answer
- Reminder — Maria Clara Santos — 0920 555 6677 — Choco (Dog) — "Tomorrow 9:30 AM · Check-up with Dr. Santos" — Never
- Missed — Carlo Mendoza — 0917 888 9900 — Rocky (Dog) — "Missed Nov 26, 10:00 AM" — Never
- Unpaid — Pedro Reyes — 0919 111 2233 — Luna (Cat) — "Balance ₱570.00 · 12 days" — Nov 24 · Reached - will pay
- Not seen — Liza Gomez — 0915 444 5566 — Mimi (Cat) — "Last visit Oct 2025" — Never

=== LOG CONTACT PANEL (slides in from the right, 440px) ===
- Title "Log contact" with a close icon.
- Read-only summary box (light cyan background): owner name, contact no., pet, and the reason pill with its details.
- "How did you contact them?" — 4 chips with icons: Call (phone), Text (message-square), Messaging app (messages-square), In person (user). Selected = cyan background, bold navy text, navy border.
- "Outcome*" dropdown: Reached - will book, Reached - declined, No answer, Wrong number, Appointment booked.
- "Notes" textarea (3 rows, 255 characters, counter), placeholder "e.g., Will come on Saturday morning". Small gray hint: "Don't write medical details here."
- If the outcome is "Reached - will book": a mint box with the button "Book appointment now" (opens the booking panel with the owner and pet filled in).
- Footer: "Cancel", orange "Save". After saving, show a green toast "Contact logged. Hidden from the list for 3 days."

=== OWNER DETAILS PAGE (additions) ===
OWNER HISTORY SUMMARY CARD (top of the page, white card, full width)
- Left: owner name (24px Nunito 800), contact no., and a small pill "Client since Mar 2025".
- A row of 8 small stat blocks (icon, big number, gray label), divided by thin lines:
  - Pets: "2"
  - Total visits: "9"
  - Last visit: "Nov 17, 2026"
  - Next appointment: "Dec 05, 2026" (or a gray "None")
  - Total billed: "₱8,420.00"
  - Total paid: "₱7,850.00" (green)
  - Outstanding balance: "₱570.00" (orange, bold; mint "₱0.00" when clear)
  - No-shows: "1" (amber when above 0)
- For Veterinarians, hide the three money blocks.

TABS UNDER THE CARD
- "Pets" (existing), "Visit timeline", "Contact history".
- Visit timeline: vertical timeline with date, pet name, reason pill, and vet name. Newest first.
- Contact history: table with Date, Reason pill, Method, Outcome chip, Notes, Staff name. Empty: "No contact logged yet." A small orange button "Log contact" at the top right.

STAFF DASHBOARD (addition)
- A small card "Follow-ups today" (phone-call icon) showing the number (e.g., "12") with the link "Open Follow-ups →".

RESPONSIVE
- Summary cards wrap to 2 per row, the owner stat blocks wrap to 2 rows of 4, tables scroll sideways, and the Log contact panel becomes full width.
```
