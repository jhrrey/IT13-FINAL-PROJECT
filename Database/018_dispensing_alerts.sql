/*
    VetCare – Prescription dispensing alerts
    Source: Tasks/VetCare_Prescription_Dispensing_Alerts.md.

    Prescription.IsDispensed (yes/no) becomes DispenseStatus with three states:
      Pending       waiting at the pharmacy (the default for every new prescription)
      Dispensed     given to the owner; the stock went down and it is on the bill
      NotDispensed  settled without giving it (owner declined, bought elsewhere, ...); no stock change, not billed
    NotDispensedReason  required for NotDispensed ("Owner declined", or "Other: <short note>")
    ResolvedBy / ResolvedAt  who dispensed it or marked it not dispensed, and when
                             (they replace DispensedBy / DispensedAt)

    Old rows: IsDispensed = 1 -> Dispensed (keeping who and when), IsDispensed = 0 -> Pending.
    Then IsDispensed, DispensedAt and DispensedBy are dropped.
    Setting: Pharmacy.DispenseWarnMinutes (15, clinics can override).

    Written for SQL Server 2008. Safe to run more than once.
    Run with:  sqlcmd -S .\SQLEXPRESS -E -d db_vetcare -b -I -i Database\018_dispensing_alerts.sql
*/
SET XACT_ABORT ON;
SET NOCOUNT ON;
GO

-- New columns -------------------------------------------------------------------------------------------------------
IF COL_LENGTH('dbo.Prescription', 'DispenseStatus') IS NULL
    ALTER TABLE dbo.Prescription ADD DispenseStatus varchar(15) NOT NULL
        CONSTRAINT DF_Prescription_DispenseStatus DEFAULT ('Pending');
IF COL_LENGTH('dbo.Prescription', 'NotDispensedReason') IS NULL
    ALTER TABLE dbo.Prescription ADD NotDispensedReason varchar(100) NULL;
IF COL_LENGTH('dbo.Prescription', 'ResolvedBy') IS NULL
    ALTER TABLE dbo.Prescription ADD ResolvedBy int NULL
        CONSTRAINT FK_Prescription_ResolvedBy REFERENCES dbo.[User] (UserID);
IF COL_LENGTH('dbo.Prescription', 'ResolvedAt') IS NULL
    ALTER TABLE dbo.Prescription ADD ResolvedAt datetime NULL;
GO

IF NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = N'CK_Prescription_DispenseStatus')
    ALTER TABLE dbo.Prescription ADD CONSTRAINT CK_Prescription_DispenseStatus
        CHECK (DispenseStatus IN ('Pending', 'Dispensed', 'NotDispensed'));
GO

-- Convert the old yes/no (only while the old column is still there) -------------------------------------------------
IF COL_LENGTH('dbo.Prescription', 'IsDispensed') IS NOT NULL
    EXEC (N'
UPDATE dbo.Prescription
SET DispenseStatus = CASE WHEN IsDispensed = 1 THEN ''Dispensed'' ELSE ''Pending'' END,
    ResolvedAt = CASE WHEN IsDispensed = 1 THEN ISNULL(DispensedAt, UpdatedAt) END,
    ResolvedBy = CASE WHEN IsDispensed = 1 THEN DispensedBy END;');
GO

-- Drop the old columns ----------------------------------------------------------------------------------------------
IF EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_Prescription_IsDispensed' AND object_id = OBJECT_ID(N'dbo.Prescription'))
    DROP INDEX IX_Prescription_IsDispensed ON dbo.Prescription;
IF OBJECT_ID(N'dbo.DF_Prescription_IsDispensed', N'D') IS NOT NULL
    ALTER TABLE dbo.Prescription DROP CONSTRAINT DF_Prescription_IsDispensed;
IF OBJECT_ID(N'dbo.FK_Prescription_DispensedBy', N'F') IS NOT NULL
    ALTER TABLE dbo.Prescription DROP CONSTRAINT FK_Prescription_DispensedBy;
IF COL_LENGTH('dbo.Prescription', 'IsDispensed') IS NOT NULL
    ALTER TABLE dbo.Prescription DROP COLUMN IsDispensed;
IF COL_LENGTH('dbo.Prescription', 'DispensedAt') IS NOT NULL
    ALTER TABLE dbo.Prescription DROP COLUMN DispensedAt;
IF COL_LENGTH('dbo.Prescription', 'DispensedBy') IS NOT NULL
    ALTER TABLE dbo.Prescription DROP COLUMN DispensedBy;
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_Prescription_DispenseStatus' AND object_id = OBJECT_ID(N'dbo.Prescription'))
    CREATE INDEX IX_Prescription_DispenseStatus ON dbo.Prescription (DispenseStatus, MedicineID);
GO

-- Setting (global default; clinics can override) --------------------------------------------------------------------
INSERT INTO dbo.SystemSetting (ClinicID, SettingKey, SettingValue, DefaultValue, DataType, Category, AllowClinicOverride)
SELECT NULL, 'Pharmacy.DispenseWarnMinutes', '15', '15', 'Number', 'Pharmacy', 1
WHERE NOT EXISTS (SELECT 1 FROM dbo.SystemSetting WHERE SettingKey = 'Pharmacy.DispenseWarnMinutes' AND ClinicID IS NULL);
GO

PRINT 'Dispensing alerts schema is up to date.';
GO
