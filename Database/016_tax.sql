/*
    VetCare – Tax in sales
    Source: Tasks/VetCare_Tax_Feature.md.

    Bill:     SubtotalAmount, TaxAmount, TaxMode (None / Added / Included), TaxRate.
              TaxMode and TaxRate are copied when the bill is created, so old bills never change.
              TotalAmount keeps its meaning of "what the owner pays" (subtotal + tax when tax is added on top).
    BillItem: IsTaxable (copied from the medicine, or set when a consultation / service line is added).
    Medicine: IsTaxable (on by default; vaccines are medicines too).
    Clinic:   TIN (the clinic's tax ID number, entered by the Administrator in Clinic settings → Tax).
    Settings: Tax.Mode, Tax.Label, Tax.Rate, Tax.ConsultationTaxable (clinics can override all four).

    Old bills: SubtotalAmount = TotalAmount, TaxAmount = 0, TaxMode = None.
    Written for SQL Server 2008. Safe to run more than once.
    Run with:  sqlcmd -S .\SQLEXPRESS -E -d db_vetcare -b -I -i Database\016_tax.sql
*/
SET XACT_ABORT ON;
SET NOCOUNT ON;
GO

-- Bill -----------------------------------------------------------------------------------------------------------
IF COL_LENGTH(N'dbo.Bill', N'SubtotalAmount') IS NULL
    ALTER TABLE dbo.Bill ADD SubtotalAmount decimal(10,2) NOT NULL CONSTRAINT DF_Bill_SubtotalAmount DEFAULT (0);
IF COL_LENGTH(N'dbo.Bill', N'TaxAmount') IS NULL
    ALTER TABLE dbo.Bill ADD TaxAmount decimal(10,2) NOT NULL CONSTRAINT DF_Bill_TaxAmount DEFAULT (0);
IF COL_LENGTH(N'dbo.Bill', N'TaxMode') IS NULL
    ALTER TABLE dbo.Bill ADD TaxMode varchar(10) NOT NULL CONSTRAINT DF_Bill_TaxMode DEFAULT ('None');
IF COL_LENGTH(N'dbo.Bill', N'TaxRate') IS NULL
    ALTER TABLE dbo.Bill ADD TaxRate decimal(5,2) NOT NULL CONSTRAINT DF_Bill_TaxRate DEFAULT (0);
GO

IF NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = N'CK_Bill_TaxMode')
    ALTER TABLE dbo.Bill ADD CONSTRAINT CK_Bill_TaxMode CHECK (TaxMode IN ('None', 'Added', 'Included'));
IF NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = N'CK_Bill_TaxRate')
    ALTER TABLE dbo.Bill ADD CONSTRAINT CK_Bill_TaxRate CHECK (TaxRate >= 0 AND TaxRate <= 30);
GO

-- Old bills: no tax, the subtotal is the total.
UPDATE dbo.Bill SET SubtotalAmount = ISNULL(TotalAmount, 0)
WHERE TaxMode = 'None' AND TaxAmount = 0 AND SubtotalAmount <> ISNULL(TotalAmount, 0);
GO

-- BillItem / Medicine / Clinic ---------------------------------------------------------------------------------------
IF COL_LENGTH(N'dbo.BillItem', N'IsTaxable') IS NULL
    ALTER TABLE dbo.BillItem ADD IsTaxable bit NOT NULL CONSTRAINT DF_BillItem_IsTaxable DEFAULT (1);
IF COL_LENGTH(N'dbo.Medicine', N'IsTaxable') IS NULL
    ALTER TABLE dbo.Medicine ADD IsTaxable bit NOT NULL CONSTRAINT DF_Medicine_IsTaxable DEFAULT (1);
IF COL_LENGTH(N'dbo.Clinic', N'TIN') IS NULL
    ALTER TABLE dbo.Clinic ADD TIN varchar(20) NULL;
GO

-- Settings (global defaults; clinics can override) ----------------------------------------------------------------------
DECLARE @S TABLE (K varchar(100), V varchar(255), T varchar(20));
INSERT INTO @S VALUES
    ('Tax.Mode', 'None', 'Text'),
    ('Tax.Label', 'VAT', 'Text'),
    ('Tax.Rate', '12', 'Number'),
    ('Tax.ConsultationTaxable', 'true', 'Boolean');
INSERT INTO dbo.SystemSetting (ClinicID, SettingKey, SettingValue, DefaultValue, DataType, Category, AllowClinicOverride)
SELECT NULL, s.K, s.V, s.V, s.T, 'Tax', 1 FROM @S s
WHERE NOT EXISTS (SELECT 1 FROM dbo.SystemSetting x WHERE x.SettingKey = s.K AND x.ClinicID IS NULL);
GO

PRINT 'Tax schema is up to date.';
GO
