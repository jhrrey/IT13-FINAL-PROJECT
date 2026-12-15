/*
    VetCare – CRM features ("Follow-ups" and "Owner history summary")
    Source: Tasks/VetCare_CRM_Features.md.

    ContactLog: one row per call / text / visit made to an owner about a follow-up (never edited or deleted;
      a mistake is fixed by logging a new contact). The follow-up list itself is calculated from Appointment,
      Vaccination, Bill, Owner and Pet each time the page opens, so nothing else is stored.
      OwnerID is NULL for guest bookings that were never registered: the row points to the appointment only and
      never stores a guest's name or number (cleared with the guest info after Retention.GuestInfoDays).
    Settings: Crm.MissedWindowDays, Crm.UnpaidAfterDays, Crm.InactiveMonths, Crm.SnoozeDays (clinics can override).

    Keys are int, like every other VetCare table. Written for SQL Server 2008. Safe to run more than once.
    Run with:  sqlcmd -S .\SQLEXPRESS -E -d db_vetcare -b -I -i Database\017_crm_followups.sql
*/
SET XACT_ABORT ON;
SET NOCOUNT ON;
GO

IF OBJECT_ID(N'dbo.ContactLog', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.ContactLog
    (
        ContactID      int IDENTITY(1,1) NOT NULL CONSTRAINT PK_ContactLog PRIMARY KEY,
        ClinicID       int NOT NULL CONSTRAINT FK_ContactLog_Clinic REFERENCES dbo.Clinic(ClinicID),
        OwnerID        int NULL CONSTRAINT FK_ContactLog_Owner REFERENCES dbo.Owner(OwnerID),
        PetID          int NULL CONSTRAINT FK_ContactLog_Pet REFERENCES dbo.Pet(PetID),
        AppointmentID  int NULL CONSTRAINT FK_ContactLog_Appointment REFERENCES dbo.Appointment(AppointmentID),
        VaccinationID  int NULL CONSTRAINT FK_ContactLog_Vaccination REFERENCES dbo.Vaccination(VaccinationID),
        BillID         int NULL CONSTRAINT FK_ContactLog_Bill REFERENCES dbo.Bill(BillID),
        Reason         varchar(20) NOT NULL,
        Method         varchar(20) NOT NULL,
        Outcome        varchar(25) NOT NULL,
        Notes          varchar(255) NULL,
        ContactedBy    int NOT NULL CONSTRAINT FK_ContactLog_User REFERENCES dbo.[User](UserID),
        ContactedAt    datetime NOT NULL CONSTRAINT DF_ContactLog_ContactedAt DEFAULT (GETDATE()),
        CreatedAt      datetime NOT NULL CONSTRAINT DF_ContactLog_CreatedAt DEFAULT (GETDATE()),
        UpdatedAt      datetime NOT NULL CONSTRAINT DF_ContactLog_UpdatedAt DEFAULT (GETDATE()),
        IsDeleted      bit NOT NULL CONSTRAINT DF_ContactLog_IsDeleted DEFAULT (0),
        SyncStatus     varchar(20) NOT NULL CONSTRAINT DF_ContactLog_SyncStatus DEFAULT ('Synced'),
        CONSTRAINT CK_ContactLog_Reason CHECK (Reason IN ('VaccineDue', 'Reminder', 'MissedAppointment', 'UnpaidBalance', 'Inactive', 'Other')),
        CONSTRAINT CK_ContactLog_Method CHECK (Method IN ('Call', 'Text', 'Messaging app', 'In person')),
        CONSTRAINT CK_ContactLog_Outcome CHECK (Outcome IN ('Reached - will book', 'Reached - declined', 'No answer', 'Wrong number', 'Appointment booked'))
    );
END
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_ContactLog_Clinic_ContactedAt')
    CREATE INDEX IX_ContactLog_Clinic_ContactedAt ON dbo.ContactLog (ClinicID, ContactedAt);
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_ContactLog_Owner')
    CREATE INDEX IX_ContactLog_Owner ON dbo.ContactLog (OwnerID, ContactedAt);
GO

-- Settings (global defaults; clinics can override) ----------------------------------------------------------------------
DECLARE @S TABLE (K varchar(100), V varchar(255));
INSERT INTO @S VALUES
    ('Crm.MissedWindowDays', '14'),
    ('Crm.UnpaidAfterDays', '7'),
    ('Crm.InactiveMonths', '12'),
    ('Crm.SnoozeDays', '3');
INSERT INTO dbo.SystemSetting (ClinicID, SettingKey, SettingValue, DefaultValue, DataType, Category, AllowClinicOverride)
SELECT NULL, s.K, s.V, s.V, 'Number', 'Crm', 1 FROM @S s
WHERE NOT EXISTS (SELECT 1 FROM dbo.SystemSetting x WHERE x.SettingKey = s.K AND x.ClinicID IS NULL);
GO

PRINT 'CRM follow-ups schema is up to date.';
GO
