/*
    VetCare – Audit Trail module
    Source: Tasks/VetCare_Audit_Trail_Module.md.

    AuditLog: an append-only diary of who did what, and when (insert only; no UpdatedAt / IsDeleted).
      ClinicID NULL = a platform event; IsPlatform = 1 for events the Super Admin sees (clinic approvals,
      clinic admin accounts, global settings, devices, Super Admin logins).
      AuditKey is the entry's GUID, used to ignore duplicates when entries arrive by sync.
    It replaces SettingChangeLog: those rows are copied in (Module = Settings) and the table is dropped.

    User: FailedLogins / LockedUntil (Security.MaxFailedLogins and Security.LockMinutes are now enforced),
          AuditSeenAt (the notification bell counts Critical events after this time).
    Setting: Retention.AuditLogDays (365 by default, 90–1095).

    Written for SQL Server 2008. Safe to run more than once.
    Run with:  sqlcmd -S .\SQLEXPRESS -E -d db_vetcare -b -I -i Database\015_audit_trail.sql
*/
SET XACT_ABORT ON;
SET NOCOUNT ON;
GO

IF OBJECT_ID(N'dbo.AuditLog', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.AuditLog
    (
        AuditID     bigint IDENTITY(1,1) NOT NULL CONSTRAINT PK_AuditLog PRIMARY KEY,
        AuditKey    uniqueidentifier NOT NULL CONSTRAINT DF_AuditLog_Key DEFAULT (NEWID()),
        ClinicID    int NULL CONSTRAINT FK_AuditLog_Clinic REFERENCES dbo.Clinic(ClinicID),
        IsPlatform  bit NOT NULL CONSTRAINT DF_AuditLog_Platform DEFAULT (0),
        UserID      int NULL CONSTRAINT FK_AuditLog_User REFERENCES dbo.[User](UserID),
        UserName    varchar(100) NULL,
        RoleName    varchar(30) NULL,
        DeviceID    int NULL CONSTRAINT FK_AuditLog_Device REFERENCES dbo.Device(DeviceID),
        Module      varchar(40) NOT NULL,
        Action      varchar(30) NOT NULL,
        EntityType  varchar(40) NULL,
        EntityID    int NULL,
        EntityLabel varchar(150) NULL,
        Summary     varchar(255) NOT NULL,
        OldValues   nvarchar(max) NULL,
        NewValues   nvarchar(max) NULL,
        Severity    varchar(10) NOT NULL CONSTRAINT CK_AuditLog_Severity CHECK (Severity IN ('Info', 'Important', 'Critical')),
        OccurredAt  datetime NOT NULL,
        CreatedAt   datetime NOT NULL CONSTRAINT DF_AuditLog_Created DEFAULT (GETDATE()),
        SyncStatus  varchar(20) NOT NULL CONSTRAINT DF_AuditLog_Sync DEFAULT ('Synced')
    );
    CREATE UNIQUE INDEX UX_AuditLog_Key ON dbo.AuditLog(AuditKey);
    CREATE INDEX IX_AuditLog_Clinic ON dbo.AuditLog(ClinicID, OccurredAt);
    CREATE INDEX IX_AuditLog_User ON dbo.AuditLog(UserID, OccurredAt);
    CREATE INDEX IX_AuditLog_ModuleAction ON dbo.AuditLog(Module, Action);
    CREATE INDEX IX_AuditLog_Platform ON dbo.AuditLog(IsPlatform, OccurredAt);
END
GO

-- SettingChangeLog → AuditLog (then drop it) ----------------------------------------------------------------
IF OBJECT_ID(N'dbo.SettingChangeLog', N'U') IS NOT NULL
BEGIN
    INSERT INTO dbo.AuditLog (ClinicID, IsPlatform, UserID, UserName, RoleName, Module, Action, EntityType, EntityLabel,
                              Summary, OldValues, NewValues, Severity, OccurredAt, CreatedAt)
    SELECT l.ClinicID, CASE WHEN l.ClinicID IS NULL THEN 1 ELSE 0 END, l.ChangedBy, u.FirstName + ' ' + u.LastName, r.RoleName,
           'Settings', 'Update', 'Setting', l.SettingKey,
           LEFT('Changed ' + l.SettingKey + ' from ' + ISNULL(l.OldValue, '—') + ' to ' + ISNULL(l.NewValue, '—') + '.', 255),
           N'{"' + l.SettingKey + N'":"' + ISNULL(REPLACE(l.OldValue, '"', ''), '') + N'"}',
           N'{"' + l.SettingKey + N'":"' + ISNULL(REPLACE(l.NewValue, '"', ''), '') + N'"}',
           'Critical', l.ChangedAt, l.ChangedAt
    FROM dbo.SettingChangeLog l
    LEFT JOIN dbo.[User] u ON u.UserID = l.ChangedBy
    LEFT JOIN dbo.Role r ON r.RoleID = u.RoleID;
    DROP TABLE dbo.SettingChangeLog;
END
GO

-- User: lockout and the bell ------------------------------------------------------------------------------------
IF COL_LENGTH(N'dbo.[User]', N'FailedLogins') IS NULL
    ALTER TABLE dbo.[User] ADD FailedLogins int NOT NULL CONSTRAINT DF_User_FailedLogins DEFAULT (0);
IF COL_LENGTH(N'dbo.[User]', N'LockedUntil') IS NULL
    ALTER TABLE dbo.[User] ADD LockedUntil datetime NULL;
IF COL_LENGTH(N'dbo.[User]', N'AuditSeenAt') IS NULL
    ALTER TABLE dbo.[User] ADD AuditSeenAt datetime NULL;
GO

-- Setting: audit retention --------------------------------------------------------------------------------------
IF NOT EXISTS (SELECT 1 FROM dbo.SystemSetting WHERE SettingKey = 'Retention.AuditLogDays' AND ClinicID IS NULL)
    INSERT INTO dbo.SystemSetting (ClinicID, SettingKey, SettingValue, DefaultValue, DataType, Category, AllowClinicOverride)
    VALUES (NULL, 'Retention.AuditLogDays', '365', '365', 'Number', 'Retention', 0);
GO

PRINT 'Audit trail schema is up to date.';
GO
