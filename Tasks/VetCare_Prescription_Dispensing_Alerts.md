# VetCare – Prescription Dispensing Alerts ("Dispense before billing")

**Purpose:** Make sure the Cashier/Staff always knows when a veterinarian has prescribed medicine that still needs to be dispensed, and can't create a bill before those prescriptions are settled.
**Touches these modules:** Pharmacy (main), Billing, Dashboard, Medical Records, System Settings
**Used by:** Cashier/Staff (alerts, dispense, mark as not dispensed), Veterinarian (sees the status of their prescriptions), Administrator (view only)
**Tables changed:** Prescription (new fields). **No new table.**

---

## 1. The problem

In the current design:
- The staff dashboard has a "Prescriptions to dispense" card, but the cashier only sees it when the dashboard is open.
- The Create bill page only shows a gray note, so the cashier can still skip it.
- If the owner pays **before** the medicine is dispensed, the medicine can't be added to the bill, because **paid bills are locked**.

## 2. The solution (4 levels)

| Level | What the cashier sees | Type |
|---|---|---|
| 1. **Sidebar badge** | A red count on the "Prescriptions" menu item, on every page | Always visible |
| 2. **Notification** | A popup and a bell entry when the vet completes a visit with prescriptions | Alert |
| 3. **Warning in "Ready to bill"** | An amber tag "2 to dispense", and the button changes to **Dispense first** | Guide |
| 4. **Billing block** | A bill **can't be created** until every prescription of the visit is **Dispensed** or **Not dispensed** (with a reason) | Rule |

Level 4 fixes the locked-bill problem. All medicines are settled **before** the bill exists, so the bill is always complete.

---

## 3. Data changes (update the ERD)

### Prescription table
| Field | Type | Notes |
|---|---|---|
| DispenseStatus | VARCHAR(15) | **Replaces `IsDispensed`.** Pending, Dispensed, NotDispensed. Default Pending |
| NotDispensedReason | VARCHAR(100), nullable | Required when the status is NotDispensed. Quick reasons: Owner declined, Bought elsewhere, Out of stock, Vet cancelled, Other (with a short note) |
| ResolvedBy | UNIQUEIDENTIFIER (FK → User, nullable) | The staff member who dispensed it or marked it Not dispensed |
| ResolvedAt | DATETIME, nullable | When it was resolved |

- **Old data:** `IsDispensed = 1` becomes **Dispensed**, and `IsDispensed = 0` becomes **Pending**.

### Status meaning
| Status | Meaning | Stock | On the bill |
|---|---|---|---|
| **Pending** | The vet prescribed it, and nothing has been done yet | No change | Not yet |
| **Dispensed** | The medicine was handed to the owner | Lowered | Added |
| **Not dispensed** | The owner declined it, or it couldn't be given | No change | **Not** added |

### New setting (System Settings, row only)
| Setting | Key | Default | Allowed values | Clinic override |
|---|---|---|---|---|
| Warn if a prescription waits longer than (minutes) | `Pharmacy.DispenseWarnMinutes` | 15 | 5–120 | Yes |

### Calculated, not saved
- **Badge count** = number of **Pending** prescriptions from **Completed** visits in the clinic.
- **Notification bell list** = the visits that have Pending prescriptions. It is calculated from the Prescription table, so there is no notification table.
- **Waiting time** = now − the time the visit was completed.

---

## 4. Screens

### A. Sidebar badge
- Red pill with the number beside "Prescriptions" (hidden when 0). Updates every 60 seconds and after each sync.

### B. Notification (popup and bell)
- **Popup (toast)** at the bottom right: "Luna (Pedro Reyes): 2 prescriptions to dispense" with a **View** button. Shown when the vet completes a visit that has prescriptions.
- **Bell icon** at the top right of every page, with a red count. The list shows each visit with pending prescriptions, how long it has been waiting, and a link to the Prescriptions page for that visit.
- Only **Cashier/Staff** receive these. If the vet and cashier use different computers, the alert appears after the next sync (use **Sync now** to get it right away).

### C. Staff dashboard
- The **"Prescriptions to dispense"** card turns **amber** when the count is above 0.
- In **Today's queue**, a completed visit with pending prescriptions shows **Dispense first** as its next action instead of Create bill.

### D. Prescriptions page → To dispense tab
- New column **Waiting** (e.g., "18 min"). It turns amber when it passes `Pharmacy.DispenseWarnMinutes`.
- Each prescription row has **Dispense** and a three-dot menu with **Mark as not dispensed**.
- Group header per visit: shows the pet, owner, vet, and the buttons **Dispense all** and **Mark all as not dispensed**.
- Tab 2 is now **History**, with a status filter (Dispensed / Not dispensed). Not dispensed rows show the reason.

### E. Mark as not dispensed dialog
- Shows the pet, owner and medicine, then **Reason*** (dropdown: Owner declined, Bought elsewhere, Out of stock, Vet cancelled, Other), and an optional short note.
- Buttons: Cancel, **Mark as not dispensed**.
- **Undo** is available only until the visit's bill is created.

### F. Billing → Ready to bill tab
- Visits with Pending prescriptions show an amber pill **"2 to dispense"**, and the button becomes **Dispense first** (navy outline), which opens the Prescriptions page for that visit.
- When everything is settled, the button becomes the orange **Create bill**.

### G. Billing → "Can't create bill yet" dialog
- Appears if the cashier tries to create a bill (by any route) while Pending prescriptions remain.
- Text: "Luna has 2 prescriptions that aren't dispensed yet."
- Buttons: **Go to Prescriptions** (orange) and **Close**.

### H. Billing → Create bill page
- The old note now only shows **Not dispensed** items: "1 prescription was not dispensed (Owner declined): Otomax Ear Drops. It isn't on this bill."

### I. Medical records (vet view)
- The prescription status pill has three states: **Dispensed** (mint), **Not yet** (amber), **Not dispensed** (gray, with the reason on hover).

---

## 5. Rules (checked in PharmacyController and BillingController)

1. **A bill can only be created when no prescription of that visit is Pending.** This is checked in the **controller**, not only in the screen.
2. Only **Cashier/Staff** can dispense or mark a prescription as Not dispensed. The vet and the Administrator can only view.
3. **Not dispensed needs a reason.**
4. **Not dispensed** prescriptions don't change stock and are **not billed**.
5. **Dispensing** works as before (stock lowered through an InventoryTransaction, in one SQL transaction), and it also needs enough stock and a medicine that isn't expired. If the stock is too low, the staff can mark it **Not dispensed (Out of stock)**.
6. **Undo** (Not dispensed → Pending) is only allowed while the visit has **no bill**. After the bill is created, the prescription is **locked**.
7. A prescription **can't be dispensed** if the visit's bill is already **Paid** or **Void**. (This should no longer happen with rule 1.)
8. The badge, popup and bell count only prescriptions from **Completed** visits, not drafts.
9. Alerts are shown only for the user's **own clinic** (`Session.ClinicID`).
10. Dispensing or marking as Not dispensed is saved in the **Audit trail** (Not dispensed is an *Important* event).
11. Vaccines are **not** part of this flow. They are recorded by the vet and taken from stock automatically.

> Billing rule 7 ("medicines dispensed after the bill is created are added automatically") stays only as a safety net for Unpaid bills created before this feature.

---

## 6. Offline / online sync

- Everything works **offline** on the same computer. The badge and the "Dispense first" warning use the data saved on that computer.
- If the vet and the cashier are on **different computers**, the cashier sees the new prescription **after the next sync** (auto-sync runs every 5 minutes by default, and **Sync now** works immediately). The page shows "Last synced 10:05 AM".
- If two computers handle the same prescription offline, the status that was **resolved first wins**, and the second is marked **Conflict** for the staff to check. If both dispensed it, the stock is rebuilt from the transactions as usual.
- The bill rule is checked again when syncing. A bill that was created while a prescription was still Pending on another computer is marked **Conflict**.

---

## 7. MVC files

| Layer | File | Change |
|---|---|---|
| Model | `Models/Entities/Prescription.cs` | Replace `IsDispensed` with `DispenseStatus`, add `NotDispensedReason`, `ResolvedBy`, `ResolvedAt` |
| Model | `Models/Repositories/PrescriptionRepository.cs` | New queries: pending count, pending by visit |
| Controller | `Controllers/PharmacyController.cs` | New `MarkNotDispensed`, `UndoNotDispensed`, `GetPendingCount`, `GetPendingByVisit` |
| Controller | `Controllers/BillingController.cs` | `PrepareBill` and `CreateBill` refuse when a prescription is Pending |
| Controller | `Controllers/DashboardController.cs` | Use the new count and queue action |
| Helper | `Helpers/AlertHelper.cs` (new) | Calculates the badge, popup and bell list |
| View | `Views/Staff/PrescriptionsPage.xaml` | Waiting column, Mark as not dispensed, History tab |
| View | `Views/Shared/MarkNotDispensedDialog.xaml` (new) | Reason dialog |
| View | `Views/Shared/BillBlockedDialog.xaml` (new) | "Can't create bill yet" dialog |
| View | `Views/Shared/NotificationBell.xaml`, `ToastView.xaml` (new) | Bell and popup |
| View | `Views/Staff/BillingPage.xaml`, `CreateBillPage.xaml` | Amber tag, Dispense first, updated note |
| View | `Views/Staff/StaffDashboardPage.xaml` | Amber card, queue action |
| View | Main shell / sidebar | Red badge on "Prescriptions" |

---

## 8. Other files to update

| File | Update |
|---|---|
| `VetCare_Pharmacy_Module.md` | New Prescription fields and statuses, Not dispensed flow, Waiting column, History tab |
| `VetCare_Billing_Module.md` | Rule 1 (no bill with Pending prescriptions), Ready to bill changes, blocked dialog, updated note |
| `VetCare_Dashboard_Module.md` | Amber card and "Dispense first" queue action |
| `VetCare_Medical_Records_Module.md` | Three-state prescription pill |
| `VetCare_System_Settings_Module.md` | Add `Pharmacy.DispenseWarnMinutes` |
| `VetCare_Audit_Trail_Module.md` | Add Dispense and Not dispensed events |
| `VetCare_Project_Overview.md` | Update the process flow (dispense before billing) and the Prescription table |
| `VetCare_MVC_Structure.md` | Add the new views and helper |
| ERD (`gen_erd.py`) | Update the Prescription table |

---

## 9. UI build prompt

```
Update the existing VetCare screens so the Cashier/Staff is always informed about prescriptions that still need to be dispensed, and can't create a bill before they are settled. Keep the same clean, light, rounded style and all existing functionality.

DESIGN TOKENS
- Page background: #F5FAFD
- Primary navy: #0A2E4F
- Accent orange (primary buttons): #D4421C, hover #B83715
- Body text gray: #5B6B7B
- Light cyan: #B8F0F2 / #D3EEF8
- Mint: #C4F1E1, Pale blue: #DCEBFB, Light orange: #FDE8E1, Amber: #FFF4E0 (text #8A5A00), Light gray: #EEF1F4, Light red: #FDE2E2, Red: #D32F2F
- Borders: 1px #CFE3EC
- Cards: white, 12px radius, 1px border, very soft shadow
- Fonts: headings "Nunito" (800), body "DM Sans" (400/500)
- Icons: Lucide outline, 20px, stroke 1.75
- Buttons: 6px radius, 44px tall

=== 1. SIDEBAR BADGE (Cashier/Staff) ===
- On the "Prescriptions" item, add a small red pill (min 20px wide, 20px tall, white bold 12px number) on the right side, e.g. "3". Hide it when the count is 0. It updates every 60 seconds and after each sync.

=== 2. NOTIFICATION BELL AND POPUP (Cashier/Staff) ===
- Bell icon button at the top right of every page, 40px, with a small red count circle when above 0.
- Clicking opens a dropdown card (360px wide, white, 12px radius, soft shadow). Title "Notifications". Each row: a pill icon in an amber circle, bold navy line "Luna · Pedro Reyes", gray line "2 prescriptions to dispense · waiting 18 min", and a small orange link "Open". Empty state: "You're all caught up."
- Popup (toast) at the bottom right when the vet completes a visit that has prescriptions: white card, 4px amber left border, pill icon, bold text "2 prescriptions to dispense", gray line "Luna · Pedro Reyes · Dr. Grace Lim", and an orange "View" button. It disappears after 8 seconds.

=== 3. STAFF DASHBOARD CHANGES ===
- The stat card "Prescriptions to dispense" turns amber (amber background, amber icon circle) when the number is above 0, and is normal (white) when it is 0.
- In "Today's queue", a Completed visit with pending prescriptions shows the navy outline button "Dispense first" instead of "Create bill". When all are settled, it shows the orange "Create bill".

=== 4. PRESCRIPTIONS PAGE CHANGES ===
- Tab 1 "To dispense": add a "Waiting" column showing minutes, e.g. "18 min". If it is longer than the warning time (default 15 min), show it in amber bold with a clock icon.
- Each row: orange small "Dispense" button and a three-dot menu with "Mark as not dispensed".
- Visit group header (light gray): "Luna · Pedro Reyes · Dr. Grace Lim · Nov 16, 2026", with the buttons "Dispense all" (orange, small) and "Mark all as not dispensed" (gray outline, small) on the right.
- Tab 2 is renamed "History". Add a status filter (All, Dispensed, Not dispensed). Status pills: Dispensed = mint, Not dispensed = light gray. Not dispensed rows show the reason in small gray text, e.g., "Owner declined", and an "Undo" link (only while the visit has no bill).

MARK AS NOT DISPENSED DIALOG (centered modal, 460px)
- Title "Mark as not dispensed".
- Info block (light cyan background): pet and owner, medicine, quantity.
- "Reason*" dropdown: Owner declined, Bought elsewhere, Out of stock, Vet cancelled, Other. If "Other" is chosen, show a text input "Short note" (100 characters).
- Gray note: "This medicine won't be billed and the stock won't change."
- Buttons: "Cancel", orange "Mark as not dispensed".

=== 5. BILLING PAGE CHANGES ===
- "Ready to bill" tab: visits with pending prescriptions show an amber pill "2 to dispense" in the Items found column, and the action button becomes the navy outline "Dispense first" (it opens the Prescriptions page filtered to that visit). When nothing is pending, the button is the orange "Create bill".
- Create bill page: replace the old amber note. It only appears when some prescriptions were marked Not dispensed: "1 prescription was not dispensed (Owner declined): Otomax Ear Drops. It isn't on this bill."

CAN'T CREATE BILL DIALOG (centered modal, 460px)
- Amber alert icon, title "Can't create the bill yet".
- Text: "Luna has 2 prescriptions that aren't dispensed yet. Dispense them, or mark them as not dispensed, then try again."
- Buttons: "Close", orange "Go to Prescriptions".

=== 6. MEDICAL RECORDS (vet view) ===
- In the Prescriptions table, the status pill has 3 states: "Dispensed" (mint), "Not yet" (amber), "Not dispensed" (light gray, with the reason in a tooltip).

SAMPLE DATA (today = Nov 29, 2026)
- Pending: Luna (Cat) — Pedro Reyes — Dr. Grace Lim — Nov 29, 10:12 AM visit — Itraconazole 100 mg × 14, waiting 18 min (amber); Miconazole Cream 2% × 1, waiting 18 min.
- Pending: Bantay (Dog) — Juan Dela Cruz — Dr. Maria Santos — Amoxicillin 250 mg × 10, waiting 4 min.
- History: Max (Dog) — Pedro Reyes — Otomax Ear Drops × 1 — Not dispensed — Owner declined.
- Badge on Prescriptions: 3. Bell count: 2 (Luna, Bantay).

RESPONSIVE
- The toast spans the bottom on small widths, the bell dropdown becomes full width, and tables scroll sideways.
```
