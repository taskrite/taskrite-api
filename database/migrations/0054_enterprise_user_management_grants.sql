-- Additive only. Deliberately NO INSERT/UPDATE/backfill of user privileges.
IF OBJECT_ID(N'dbo.Enterprise_UserManagement_Grants',N'U') IS NULL
BEGIN
    CREATE TABLE dbo.Enterprise_UserManagement_Grants
    (
        UserId int NOT NULL CONSTRAINT PK_Enterprise_UserManagement_Grants PRIMARY KEY,
        IsEnabled bit NOT NULL CONSTRAINT DF_Enterprise_UserManagement_Grants_Enabled DEFAULT(0),
        GrantedAtUtc datetime2 NOT NULL CONSTRAINT DF_Enterprise_UserManagement_Grants_At DEFAULT(SYSUTCDATETIME()),
        GrantedByOperator nvarchar(200) NOT NULL,
        ChangeReason nvarchar(500) NOT NULL,
        Version rowversion NOT NULL,
        CONSTRAINT FK_Enterprise_UserManagement_Grants_User FOREIGN KEY(UserId) REFERENCES dbo.Users(ID)
    );
END;
