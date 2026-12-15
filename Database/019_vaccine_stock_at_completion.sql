/*
    VetCare – Vaccine stock is deducted only when the vet completes the visit
    Source: Tasks/VetCare_Vaccination_Module.md, Tasks/VetCare_Pharmacy_Module.md, Tasks/VetCare_Medical_Records_Module.md.

    VaccinationDraft   the vaccine rows of a consultation that is still In Consultation. They are only part of the
                       draft: no stock change, no inventory transaction, no bill item, and they do not appear in the
                       pet's vaccination history or the due / overdue lists. At "Save & complete visit" they become
                       Vaccination rows in the same transaction that lowers the stock.
    InventoryTransaction.VaccinationID
                       the Vaccination a 'Vaccine Used' row belongs to. A unique index allows only one 'Vaccine Used'
                       row per Vaccination, so a repeated completion or sync can never lower the stock twice.

    Old rows: Vaccination rows of a visit that is not Completed yet were never taken from stock (the old code only
    deducted at completion), so they move into VaccinationDraft.

    Written for SQL Server 2008. Safe to run more than once.
    Run with:  sqlcmd -S .\SQLEXPRESS -E -d db_vetcare -b -I -i Database\019_vaccine_stock_at_completion.sql
*/
SET XACT_ABORT ON;
SET NOCOUNT ON;
GO

-- 1. VaccinationDraft ----------------------------------------------------------------------------------------------
IF OBJECT_ID(N'dbo.VaccinationDraft', N'U') IS NULL
    CREATE TABLE dbo.VaccinationDraft (
        DraftID     int IDENTITY(1,1) NOT NULL CONSTRAINT PK_VaccinationDraft PRIMARY KEY,
        RecordID    int      NOT NULL CONSTRAINT FK_VaccinationDraft_MedicalRecord REFERENCES dbo.MedicalRecord (RecordID),
        MedicineID  int      NOT NULL CONSTRAINT FK_VaccinationDraft_Medicine REFERENCES dbo.Medicine (MedicineID),
        DoseNo      int      NOT NULL CONSTRAINT DF_VaccinationDraft_DoseNo DEFAULT 1,
        NextDueDate date     NULL,
        CreatedAt   datetime NOT NULL CONSTRAINT DF_VaccinationDraft_CreatedAt DEFAULT GETDATE()
    );
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_VaccinationDraft_RecordID' AND object_id = OBJECT_ID(N'dbo.VaccinationDraft'))
    CREATE INDEX IX_VaccinationDraft_RecordID ON dbo.VaccinationDraft (RecordID);
GO

-- 2. InventoryTransaction.VaccinationID + one 'Vaccine Used' row per Vaccination -----------------------------------------
IF COL_LENGTH('dbo.InventoryTransaction', 'VaccinationID') IS NULL
    ALTER TABLE dbo.InventoryTransaction ADD VaccinationID int NULL
        CONSTRAINT FK_InventoryTransaction_Vaccination REFERENCES dbo.Vaccination (VaccinationID);
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'UX_InventoryTransaction_VaccineUsed' AND object_id = OBJECT_ID(N'dbo.InventoryTransaction'))
    CREATE UNIQUE INDEX UX_InventoryTransaction_VaccineUsed ON dbo.InventoryTransaction (VaccinationID)
        WHERE TransactionType = 'Vaccine Used' AND VaccinationID IS NOT NULL;
GO

-- 3. Old drafts: vaccines of a visit that is not completed move into VaccinationDraft -------------------------------------
BEGIN TRANSACTION;

INSERT INTO dbo.VaccinationDraft (RecordID, MedicineID, DoseNo, NextDueDate)
SELECT v.RecordID, v.MedicineID, v.DoseNo, v.NextDueDate
FROM dbo.Vaccination v
JOIN dbo.MedicalRecord r ON r.RecordID = v.RecordID
JOIN dbo.Appointment a ON a.AppointmentID = r.AppointmentID
WHERE v.IsDeleted = 0 AND a.Status <> 'Completed'
ORDER BY v.VaccinationID;

DELETE v
FROM dbo.Vaccination v
JOIN dbo.MedicalRecord r ON r.RecordID = v.RecordID
JOIN dbo.Appointment a ON a.AppointmentID = r.AppointmentID
WHERE a.Status <> 'Completed';

COMMIT TRANSACTION;
GO
