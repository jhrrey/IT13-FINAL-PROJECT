# VetCare – Audit Trail Module ("Audit trail")

**Module:** 9 – User & Clinic Management (activity log, Super Admin and Administrator)
**Sidebar location:** SYSTEM → Audit trail (Super Admin and Administrator only)
**Used by:** Super Admin (platform activity), Administrator (their own clinic's activity)
**Tables:** **AuditLog (new)**, linked to Clinic, User and Device

---

## 1. What this module does

The Audit Trail is a **read-only diary of who did what, and when**. Every important action in VetCare (logging in, editing a medical record, voiding a bill, adjusting stock, approving a clinic) is saved automatically. Nobody can edit or delete these entries, not even the Super Admin.

It helps to:
- Find out **who changed or removed** something.
- Spot **suspicious activity**, like many failed logins or a bill voided late at night.
- Show **accountability** to the clinic owner or a panel.

| Role | What they see |
|---|---|
| Super Admin | **Platform activity only**: clinic sign-ups and approvals, clinic activation/deactivation, Clinic Admin accounts, system settings changes, device deactivation, Super Admin logins. **No clinic records, owner or pet details, or money.** |
| Administrator | **Everything in their own clinic**: all staff logins, and changes to owners, pets, appointments, medical records, vaccinations, medicines, bills and settings. Never other clinics. |
| Veterinarian / Cashier/Staff | No access to this page. Their actions are still recorded. |

---

## 2. Data used (new table)

### AuditLog table (add to the ERD)
| Field | Type | Notes |
|---|---|---|
| AuditID | UNIQUEIDENTIFIER (PK) | Created automatically |
| ClinicID | UNIQUEIDENTIFIER (FK, nullable) | **NULL = platform event** (Super Admin side). Filled = event inside that clinic |
| UserID | UNIQUEIDENTIFIER (FK → User, nullable) | Who did it. NULL for failed logins with an unknown username |
| UserName | VARCHAR(100) | Name copied at the time, so the log stays correct even if the user is renamed |
| RoleName | VARCHAR(30) | Role at the time |
| DeviceID | UNIQUEIDENTIFIER (FK → Device, nullable) | Which clinic computer was used |
| Module | VARCHAR(40) | Login, Owner, Pet, Appointment, MedicalRecord, Vaccination, Pharmacy, Billing, User, Clinic, Settings, Sync |
| Action | VARCHAR(30) | Create, Update, Archive, Restore, Void, Login, LoginFailed, Logout, Approve, Reject, Activate, Deactivate, Reset, Adjust, Print, Export, Dispense, NotDispensed, Undo |
| EntityType | VARCHAR(40) | e.g., Bill, Pet, Medicine |
| EntityID | UNIQUEIDENTIFIER (nullable) | The record that was affected |
| EntityLabel | VARCHAR(150) | Readable name, e.g., "Bill VC-2026-0145" or "Bantay (Dog)" |
| Summary | VARCHAR(255) | One sentence, e.g., "Voided bill VC-2026-0145. Reason: wrong item." |
| OldValues | NVARCHAR(MAX), nullable | Changed fields before (JSON text) |
| NewValues | NVARCHAR(MAX), nullable | Changed fields after (JSON text) |
| Severity | VARCHAR(10) | Info, Important, Critical |
| OccurredAt | DATETIME2 | Time on the computer when it happened |
| CreatedAt, SyncStatus | Sync fields | Handled automatically. **No UpdatedAt or IsDeleted** because rows never change |

- The table is **append-only** (insert only).
- **Never store** passwords, password hashes, or full medical notes. For medical records, save only **which fields were changed**, not the text itself.
- This table **replaces the optional SettingChangeLog** from the System Settings module. Settings changes are saved here with Module = Settings and the old and new values.
- Suggested indexes: (ClinicID, OccurredAt), (UserID, OccurredAt), (Module, Action).

---

## 3. What gets recorded

### Severity guide
| Severity | Meaning | Examples |
|---|---|---|
| Info | Normal activity | Login, logout, new owner, new appointment, printed a receipt |
| Important | Changes to existing data | Edited a pet, edited a medical record, archived an owner, stock adjustment, price change |
| Critical | Risky or sensitive actions | Voided bill, failed logins locked an account, password reset, clinic deactivated, user deactivated, settings changed |

### Events by module
| Module | Recorded actions |
|---|---|
| Login | Login, logout, failed login, account locked, offline login |
| User Management | Add, edit, activate/deactivate, reset password, role change |
| Owner / Pet | Register, edit, archive, restore |
| Appointments | Book, reschedule, cancel, check in, mark no-show, complete |
| Medical Records | Create, edit (field names only), archive |
| Vaccination | Add, edit, archive |
| Pharmacy | Add or edit medicine, stock in, stock adjustment, archive. Prescriptions: **Dispense** (Info), **Not dispensed** with the reason (Important), **Undo** of a not dispensed (Important) — added by `VetCare_Prescription_Dispensing_Alerts.md` |
| Billing | Create bill, add or remove item, record payment, **void**, print receipt |
| Settings | Any clinic or global setting change (old and new value) |
| Clinic (Super Admin) | Approve, reject, activate, deactivate, edit clinic |
| Clinic Admin accounts (Super Admin) | Create, reset password, deactivate |
| Devices & Sync | Register, deactivate, reactivate a device, forced sync |

---

## 4. Screens

### A. Audit trail page (Administrator view)
- **Summary cards:** Events today, Critical events (7 days), Failed logins (7 days), Most active user.
- **Tabs:** All activity, Security events (logins, failed logins, locks), Critical only.
- **Filters:** date range, user, module, action, severity, search box (searches the summary and record name).
- **Table:** Date & time, User (+ role), Module, Action (colored pill), Record, Summary, Severity, Device.
- **Click a row** to open a **detail drawer** with the full event, including the Old value and New value side by side.
- **Export** the filtered result to CSV or PDF.

### B. Audit trail page (Super Admin view)
- Same layout, but only platform events (ClinicID is NULL, plus clinic-level events like approve, deactivate and settings).
- Extra filter: **Clinic**. The clinic is shown only as a name, never any of its records.

### C. User activity (from User Management)
- A **"View activity"** link on a user opens the Audit trail already filtered to that user.

---

## 5. Rules (checked in AuditController and AuditLogger)

1. The log is **append-only**. There is **no edit and no delete** button, and the repository has no update or delete method.
2. Entries are written **automatically** by the controllers through `AuditLogger`, in the **same database transaction** as the action. If the log can't be saved, the action is cancelled.
3. The Administrator sees **only their clinic's** entries (filtered by the session ClinicID).
4. The Super Admin sees **only platform-level entries**, with no owner, pet, medical or money details.
5. Only **Super Admin and Administrator** can open the page. Other roles get "You don't have access".
6. **Never save passwords** or full medical text. Medical record edits list only the changed field names.
7. **Critical** events appear in the **notification bell** of the Administrator (or Super Admin for platform events).
8. Exports are **themselves logged** (Action = Export).
9. **Retention:** keep entries for **365 days** by default (new setting `Retention.AuditLogDays`, range 90–1095). Older entries are archived or removed by a scheduled cleanup, and the cleanup is also logged. Critical entries should be kept at least twice as long.
10. Viewing the audit trail is **not logged** (to avoid noise), but exporting it is.

---

## 6. Offline / online sync

- Entries are **saved on the clinic computer first**, then pushed to the server with the normal sync (SyncStatus = Pending → Synced).
- **OccurredAt** keeps the time on the computer when the action happened. The server also saves when it received the entry.
- Because rows are never edited, there are **no sync conflicts**. Duplicates are ignored using the AuditID.
- The Administrator can see entries from **all of their clinic's computers** after those computers sync.
- Entries made offline show a small **"Synced later"** note.
- The Super Admin sees clinic-level entries only after the clinic's computers sync.

---

## 7. MVC files

| Layer | File |
|---|---|
| Model | `Models/Entities/AuditLog.cs` |
| Model | `Models/Repositories/AuditRepository.cs` (insert and read only) |
| Controller | `Controllers/AuditController.cs` |
| View | `Views/Admin/AuditTrailPage.xaml` |
| View | `Views/SuperAdmin/AuditTrailPage.xaml` |
| View | `Views/Shared/AuditDetailDrawer.xaml` |
| Helper | `Helpers/AuditLogger.cs` (one call used by every controller, e.g., `AuditLogger.Log(Module.Billing, Action.Void, bill, reason)`) |

**AuditController methods**
- `GetAuditLogs(filters, page)`
- `GetAuditDetail(auditId)`
- `GetSummary(dateFrom, dateTo)` (the four summary cards)
- `GetUserActivity(userId, dateFrom, dateTo)`
- `ExportAuditLogs(filters, format)` (CSV or PDF, also logs the export)
- `CleanupOldLogs()` (runs on a schedule, follows the retention setting)

**AuditLogger** only has write methods, and builds the Summary, Old/New values, Severity, Device and User for you.

---

## 8. UI build prompt

```
Build the "Audit trail" page for the VetCare veterinary clinic management system. It is used by the Administrator (their clinic's activity) and the Super Admin (platform activity only). It sits to the right of the existing VetCare sidebar. Add a sidebar section "SYSTEM" with the item "Audit trail" (icon: scroll-text) shown to the Administrator and Super Admin, and make it active (light cyan #B8F0F2 background, bold navy text). Keep the same clean, light, rounded style.

DESIGN TOKENS
- Page background: #F5FAFD
- Primary navy: #0A2E4F
- Accent orange (primary buttons): #D4421C, hover #B83715
- Body text gray: #5B6B7B
- Light cyan: #B8F0F2 / #D3EEF8
- Mint: #C4F1E1, Pale blue: #DCEBFB, Light orange: #FDE8E1, Amber: #FFF4E0, Light gray: #EEF1F4, Light red: #FDE2E2
- Borders: 1px #CFE3EC
- Cards: white, 12px radius, 1px border, very soft shadow
- Fonts: headings "Nunito" (800), body "DM Sans" (400/500), small monospace for IDs
- Icons: Lucide outline, 20px, stroke 1.75
- Buttons: 6px radius, 44px tall

PAGE HEADER
- Eyebrow (13px, uppercase, orange): "SYSTEM"
- Title (32px, Nunito 800, navy): "Audit trail"
- Subtitle (gray): "A read-only record of who did what, and when." (Super Admin version: "A read-only record of platform activity.")
- Right side: outline button "Export" (icon: download) with a small menu: CSV, PDF.

SUMMARY CARDS (4 across, white cards)
- Events today (icon: activity, pale-blue circle) — "86"
- Critical events, last 7 days (icon: alert-triangle, light-red circle) — "3"
- Failed logins, last 7 days (icon: shield-alert, amber circle) — "5"
- Most active user (icon: user, mint circle) — "Ana Cruz" with small gray "42 actions today"

TABS (under the cards)
- "All activity", "Security events", "Critical only". Active tab: orange 3px underline, bold navy text. Count badge on Critical only.

FILTER BAR (white card, one row)
- Date range picker (default "Last 7 days"), User dropdown, Module dropdown (Login, Owner, Pet, Appointment, Medical record, Vaccination, Pharmacy, Billing, User, Settings, Sync), Action dropdown, Severity dropdown, and a search box "Search summary or record name". "Clear filters" gray text link.
- Super Admin version: add a Clinic dropdown, and limit Module options to Login, Clinic, Clinic admin, Settings, Sync.

TABLE (white card, 12px radius)
- Columns: Date & time (e.g., "Nov 18, 2026 3:42 PM"), User (name bold + role in small gray), Module, Action (colored pill), Record (name, small gray ID below), Summary, Severity (pill), Device (small gray, e.g., "Front desk PC").
- Action pill colors: Create = mint, Update = pale blue, Archive/Restore = light gray, Void/Deactivate/Reset = light red, Login/Logout = light cyan, Approve = mint, Reject = light red, Print/Export = amber.
- Severity pills: Info = light gray, Important = amber, Critical = light red with bold red text.
- Critical rows have a 3px red left border. Row hover: #EAF6FA. Rows are clickable.
- Sample rows (Administrator view):
  - Nov 18, 3:42 PM — Mark Uy (Cashier/Staff) — Billing — Void — Bill VC-2026-0145 — "Voided bill VC-2026-0145. Reason: wrong item." — Critical — Front desk PC
  - Nov 18, 2:10 PM — Dr. Santos (Veterinarian) — Medical record — Update — Bantay (Dog) — "Edited diagnosis and treatment fields." — Important — Exam room PC
  - Nov 18, 11:05 AM — Ana Cruz (Administrator) — Pharmacy — Adjust — Amoxicillin 250mg — "Stock adjustment: 40 → 38. Reason: damaged." — Important — Admin PC
  - Nov 18, 9:01 AM — Unknown user "mark.u" — Login — LoginFailed — — — "Failed login attempt (3rd in a row)." — Important — Front desk PC
  - Nov 18, 8:30 AM — Mark Uy (Cashier/Staff) — Login — Login — — — "Signed in." — Info — Front desk PC
- Footer: "Showing 1–25 of 312 events" with Previous / Next buttons.

DETAIL DRAWER (slides in from the right, 460px, white)
- Header: Action pill + Severity pill, close (x) button.
- Section "What happened": the summary sentence in 16px navy.
- Section "Who and where": User, Role, Computer, Date & time, and a small gray note "Synced later" if it was made offline.
- Section "Record": record type and name.
- Section "Changes" (only if present): a two-column table Field / Before / After. Old values in gray with strikethrough, new values in bold navy. Medical record edits show only the field names with the text "Details are not stored for privacy."
- Footer: small gray text "Audit entries can't be edited or deleted."

SECURITY EVENTS TAB
- Same table, filtered to Login module, with the failed logins highlighted in amber and "Account locked" in light red.

EMPTY STATE
- Illustration (scroll-text icon, large, light cyan) with "No activity found" and "Try a different date range or filter."

RESPONSIVE
- On smaller widths, summary cards become 2 across, the filter bar wraps, and the table becomes a list of cards (date, user, action pill, summary). The drawer becomes full width.
```
