# VetCare – Tax in Sales ("Tax" feature)

**Feature:** Adds tax to every sale (bill) in VetCare
**Touches these modules:** Billing (main), System Settings, Pharmacy, Reports, Clinic settings (Administrator)
**Used by:** Cashier/Staff (see tax on bills), Administrator (set up tax, view reports), Super Admin (sets the default tax settings only)
**Tables changed:** Bill, BillItem, Medicine, Clinic, SystemSetting (rows only). **No new table.**

---

## 1. What this feature does

When the clinic sells something (consultation, vaccine, medicine, service), the bill must show the **tax** the owner pays, and the system must record it. VetCare adds this in a simple way:

- Each clinic chooses **how it charges tax** in its settings. Not every clinic is tax-registered, so tax can also be turned off.
- Each bill saves the **subtotal, tax amount and total**.
- The receipt shows the tax and the clinic's **TIN** (tax ID number).
- A new report shows the **tax on sales** for any date range.

> This is a simplified tax setup for a school project. Please confirm the exact tax rules (rate, which items are taxable, receipt requirements) with your adviser.

---

## 2. Tax modes

Each clinic picks one mode in **Settings → Tax**.

| Mode | Meaning | Example (item price ₱1,000.00, rate 12%) |
|---|---|---|
| **No tax** (default) | The clinic doesn't charge tax. Bills look the same as before. | Total ₱1,000.00 |
| **Tax added on top** | The tax is added to the prices. | Subtotal ₱1,000.00 + Tax ₱120.00 = **Total ₱1,120.00** |
| **Tax included in prices** | Prices already include the tax. The system shows how much of the total is tax. | Subtotal ₱892.86 + Tax ₱107.14 = **Total ₱1,000.00** |

### How the system calculates it
- **Taxable amount** = sum of the items marked **Taxable**.
- **Tax added on top:** Tax = taxable amount × rate. Total = subtotal + tax.
- **Tax included:** Tax = taxable amount − (taxable amount ÷ (1 + rate)). Total = sum of the items (it doesn't change).
- Tax is **rounded to 2 decimals once per bill** (not per item), so the receipt adds up exactly.
- If the bill has a **discount** (optional `DiscountAmount`), the discount is taken off **before** tax is computed.

---

## 3. Data changes (update the ERD)

### Bill table (new fields)
| Field | Type | Notes |
|---|---|---|
| SubtotalAmount | DECIMAL(10,2) | Total of items **before tax** |
| TaxAmount | DECIMAL(10,2) | Tax on this bill. ₱0.00 if tax is off |
| TaxMode | VARCHAR(10) | None, Added, Included. **Copied when the bill is created** |
| TaxRate | DECIMAL(5,2) | e.g., 12.00. **Copied when the bill is created** |
| TotalAmount | DECIMAL(10,2) | *Already exists.* Now means **what the owner pays** (subtotal + tax when added on top) |

- Copying **TaxMode** and **TaxRate** onto the bill means old bills **never change** when the clinic later changes its tax settings.

### BillItem table (new field)
| Field | Type | Notes |
|---|---|---|
| IsTaxable | BIT | 1 = tax applies to this item. Copied from the medicine, or set when adding a service |

### Medicine table (new field)
| Field | Type | Notes |
|---|---|---|
| IsTaxable | BIT | Default 1. Uncheck for items that should have no tax. Vaccines are also medicines, so they use this too |

### Clinic table (new field)
| Field | Type | Notes |
|---|---|---|
| TIN | VARCHAR(20), nullable | The clinic's tax ID number. Filled in by the Administrator in Clinic settings (not in the Create Account modal) |

### SystemSetting (new rows only, no new table)
| Setting | Key | Default | Allowed values | Clinic override |
|---|---|---|---|---|
| Tax mode | `Tax.Mode` | None | None / Added / Included | Yes |
| Tax name on receipts | `Tax.Label` | VAT | Up to 10 characters | Yes |
| Tax rate (%) | `Tax.Rate` | 12 | 0–30 | Yes |
| Consultation fee is taxable | `Tax.ConsultationTaxable` | On | On / Off | Yes |

- Default mode is **None**, so existing clinics and bills are not affected until the Administrator turns tax on.
- **Old data:** existing bills get SubtotalAmount = TotalAmount, TaxAmount = 0, TaxMode = None.

---

## 4. Screens

### A. Settings → Tax (Super Admin default, Administrator for their clinic)
- Segmented choice: **No tax / Tax added on top / Tax included in prices**.
- Tax name (e.g., VAT), Tax rate (%), and a switch for "Consultation fee is taxable".
- A small **live preview**: "Example: ₱1,000.00 item → Tax ₱120.00 → Total ₱1,120.00".
- Administrator also enters the clinic's **TIN** here (Clinic settings page).

### B. Pharmacy → Add / Edit medicine
- A **"Taxable"** switch (on by default) with helper text "Turn off if no tax applies to this item."
- Shown in the medicine table as a small "Tax" pill.

### C. Billing → Create bill
- The items table gets a small **Taxable** checkbox per item. Medicine and Vaccine rows follow the medicine setting and are locked. Consultation and Service rows can be changed.
- The totals box shows: **Subtotal, Tax (12%), Total**. When tax is off, only **Total** is shown, like before.
- With "Tax included in prices", the box shows: **Total**, then a gray line "Includes VAT ₱107.14".

### D. Billing → Bill details and Receipt
- Same subtotal, tax and total lines.
- The receipt also shows the **clinic's TIN**, and a tax breakdown: **Taxable sales, Tax amount, Non-taxable sales**.
- When tax is off, the receipt looks the same as before, with no tax lines.

### E. Reports → Sales & tax summary (new report #18, Financial category)
- Filters: date range (Today, This week, This month, custom).
- Summary cards: **Total sales, Taxable sales, Tax amount, Non-taxable sales**.
- Table by day: Date, No. of bills, Subtotal, Tax, Total. Totals row at the bottom.
- Export to PDF and Excel like the other reports.

---

## 5. Rules (checked in BillingController and SettingController)

1. **Tax is always calculated by the system.** Users can't type a tax amount.
2. The bill copies the clinic's **Tax mode and rate when it is created**. Later changes to settings **don't change existing bills**.
3. Items added to an **unpaid bill later** (like a medicine dispensed after billing) use the **bill's own** mode and rate, not the new settings.
4. **Paid bills are locked**, including their tax.
5. **Tax applies to the total bill**, so **payments don't change**. The owner just pays the new total, and partial payments work as before.
6. **Void bills** are not counted in the tax reports.
7. **Taxable and tax settings** can only be changed by the **Administrator** (their clinic) or the **Super Admin** (default for all clinics).
8. Tax rate must be between 0 and 30. Tax name can't be empty when tax is on.
9. Turning tax **on or off** or **changing the rate** needs a confirmation dialog ("This will apply to new bills only.").
10. Every tax setting change is saved in the **Audit trail** (Module = Settings).
11. The **Sales & tax summary** only uses the clinic's own bills (`Session.ClinicID`). The Super Admin can't see it.

---

## 6. Offline / online sync

- Tax settings are downloaded with the other settings, so **tax works offline**.
- A bill created offline saves its own **TaxMode, TaxRate and TaxAmount**.
- When syncing, the server **recalculates** SubtotalAmount, TaxAmount and TotalAmount from the bill items (using the bill's saved mode and rate), the same way it already recalculates totals.
- If a clinic changes its tax settings while a computer is offline, that computer uses the **old settings** for new bills until it syncs. This is allowed, since each bill keeps its own mode and rate.

---

## 7. MVC files

| Layer | File | Change |
|---|---|---|
| Model | `Models/Entities/Bill.cs`, `BillItem.cs`, `Medicine.cs`, `Clinic.cs` | Add the new fields |
| Model | `Models/Repositories/BillingRepository.cs` | Save and read the new fields |
| Controller | `Controllers/BillingController.cs` | Calculate tax in `PrepareBill`, `CreateBill`, `AddServiceItem`, `AddMedicineItem`, `AddVaccineItem` |
| Controller | `Controllers/SettingController.cs` | Validate and save the Tax settings |
| Controller | `Controllers/ReportController.cs` | New `GetSalesTaxSummary(dateFrom, dateTo)` |
| Helper | `Helpers/TaxHelper.cs` (new) | `CalculateTax(items, mode, rate)` returns subtotal, tax and total, with rounding |
| View | `Views/Staff/CreateBillPage.xaml`, `BillDetailsPage.xaml` | Taxable checkbox, tax lines |
| View | `Views/Shared/ReceiptPrint.xaml` | TIN and tax breakdown |
| View | `Views/Staff/PharmacyPage.xaml` (medicine form) | Taxable switch |
| View | `Views/Admin/ClinicSettingsPage.xaml`, `Views/SuperAdmin/SystemSettingsPage.xaml` | Tax category |
| View | `Views/Admin/ReportsPage.xaml` | Sales & tax summary report |

**TaxHelper** keeps all tax math in one place, so the Billing page, receipt and report always agree.

---

## 8. Other files to update

| File | Update |
|---|---|
| `VetCare_Billing_Module.md` | Add the new Bill and BillItem fields, tax lines in the screens and receipt, and tax rules |
| `VetCare_System_Settings_Module.md` | Add a **Tax** category with the 4 settings |
| `VetCare_Pharmacy_Module.md` | Add the Taxable switch to the medicine form and table |
| `VetCare_Reports_Module.md` | Add report #18, Sales & tax summary |
| `VetCare_Project_Overview.md` | Mention tax in Billing, the new fields in the DB recommendations, and this file in the document list |
| ERD (`gen_erd.py`) | Add the new fields to Bill, BillItem, Medicine and Clinic |

---

## 9. UI build prompt

```
Update the existing VetCare screens to support TAX on sales. Keep the same clean, light, rounded style and all existing functionality. Money is in Philippine pesos (₱) with 2 decimals. When the clinic's tax mode is "No tax", every screen must look exactly as it does today, with no tax lines.

DESIGN TOKENS
- Page background: #F5FAFD
- Primary navy: #0A2E4F
- Accent orange (primary buttons): #D4421C, hover #B83715
- Body text gray: #5B6B7B
- Light cyan: #B8F0F2 / #D3EEF8
- Mint: #C4F1E1, Pale blue: #DCEBFB, Light orange: #FDE8E1, Amber: #FFF4E0, Light gray: #EEF1F4
- Borders: 1px #CFE3EC
- Cards: white, 12px radius, 1px border, very soft shadow
- Fonts: headings "Nunito" (800), body "DM Sans" (400/500); money uses tabular numbers
- Icons: Lucide outline, 20px, stroke 1.75
- Toggle switches: 40x22px, cyan #5DCFD6 when on, gray #C9D3DA when off

=== 1. SETTINGS → TAX (new category in System settings and in the Administrator's Clinic settings) ===
- Add "Tax" (icon: percent) to the left settings menu.
- Category title "Tax" with the gray description "Choose how this clinic charges tax on bills."
- Row 1 "Tax mode": a segmented control with three options — "No tax", "Tax added on top", "Tax included in prices". Small gray text under each option: "Bills have no tax." / "Tax is added to the item prices." / "Prices already include the tax."
- Row 2 "Tax name": text input, default "VAT" (max 10 characters).
- Row 3 "Tax rate": number input with a "%" suffix, default 12, allowed range shown under it "0–30".
- Row 4 "Consultation fee is taxable": toggle switch, on by default.
- Rows 2–4 are disabled and grayed out when the mode is "No tax".
- Live preview card (light cyan background) under the rows: "Example: a ₱1,000.00 item" and then either "Total ₱1,000.00" (no tax), "Subtotal ₱1,000.00 + VAT ₱120.00 = Total ₱1,120.00" (added on top), or "Subtotal ₱892.86 + VAT ₱107.14 = Total ₱1,000.00" (included). It updates live as the inputs change.
- In the Administrator's Clinic settings page, also show a "Tax ID number (TIN)" text input (placeholder "000-000-000-000") above the tax rows.
- Confirm dialog when saving a mode or rate change: amber alert icon, title "Change tax settings?", text "This will apply to new bills only. Existing bills won't change." Buttons: Cancel / orange "Yes, save".

=== 2. PHARMACY → ADD / EDIT MEDICINE ===
- Add a "Taxable" toggle switch (on by default) with the helper text "Turn off if no tax applies to this item."
- In the medicines table, show a small pale-blue "Tax" pill beside the price for taxable items (only when the clinic's tax mode is not "No tax").

=== 3. BILLING → CREATE BILL ===
- In the items table, add a narrow "Tax" column with a checkbox per row (only when tax mode is not "No tax").
  - Consultation and Service rows: the checkbox can be changed. New services are checked by default. Consultation follows the "Consultation fee is taxable" setting.
  - Medicine and Vaccine rows: the checkbox is read-only with a small lock icon and the tooltip "From pharmacy — can't be edited here".
- Totals card on the right (sticky, 320px):
  - Tax added on top: "Subtotal ₱1,070.00", "VAT (12%) ₱128.40", divider, "Total" (28px Nunito 800 navy) "₱1,198.40".
  - Tax included: "Total" (28px) "₱1,070.00", then a small gray line "Includes VAT ₱114.64".
  - No tax: only "Total" as before.
- A small gray note under the totals when tax is on: "Tax is calculated automatically."

=== 4. BILLING → BILL DETAILS AND RECEIVE PAYMENT ===
- Bill details show the same Subtotal / Tax / Total lines in the balance box.
- The Bills table "Total" column shows the full total (with tax). No other table changes.
- The Receive payment panel is unchanged. It uses the bill's total.

=== 5. RECEIPT (print, 80 mm thermal style, black and white; also A5) ===
- Under the clinic name, address and contact no., add "TIN: 000-000-000-000" (only if the clinic has entered one).
- After the item list and a dashed divider, show (only when tax mode is not "No tax"):
  - Tax added on top: "Subtotal", "VAT (12%)", then "TOTAL" in bold.
  - Tax included: "TOTAL" in bold, then the small lines "Taxable sales ₱955.36", "VAT (12%) ₱114.64", "Non-taxable sales ₱0.00".
- Everything else stays the same.

=== 6. REPORTS → SALES & TAX SUMMARY (new report in the Financial category) ===
- Page title "Sales & tax summary", subtitle "See your sales and the tax on them."
- Toolbar: date range picker (Today, This week, This month, Custom) and "Export" menu (PDF, Excel).
- 4 summary cards: "Total sales" (₱), "Taxable sales", "Tax amount" (pale-blue circle, percent icon), "Non-taxable sales".
- Table inside a white card: Date, No. of bills, Subtotal, Tax, Total. Totals row at the bottom in bold. Voided bills are not counted.
- Small gray note under the table: "Based on bills created in this period, excluding voided bills."
- Empty state: percent icon in a light cyan circle, "No sales in this period".

SAMPLE DATA (today = Nov 23, 2026, tax mode = Tax added on top, rate 12%)
- VC-2026-0141 — Pedro Reyes — Luna: Consultation fee ₱400.00 (taxable); Itraconazole 100 mg 14 × ₱35.00 = ₱490.00 (taxable); Miconazole Cream 2% ₱180.00 (taxable). Subtotal ₱1,070.00, VAT (12%) ₱128.40, Total ₱1,198.40.
- VC-2026-0139 — Ana Villanueva — Snow: Consultation fee ₱400.00; Doxycycline 100 mg 5 × ₱15.00 = ₱75.00. Subtotal ₱475.00, VAT (12%) ₱57.00, Total ₱532.00.
Sales & tax summary (Nov 1–23): Total sales ₱128,541.00, Taxable sales ₱114,768.75, Tax amount ₱13,772.25, Non-taxable sales ₱0.00.

RESPONSIVE
- Totals card moves below the items on small widths, the settings tax rows stack, and tables scroll sideways if needed.
```
