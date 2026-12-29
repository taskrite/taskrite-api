-- Additive only. No data movement, cutover or legacy file deletion.
IF OBJECT_ID(N'dbo.PrivateAvatarObjects',N'U') IS NULL
BEGIN
    CREATE TABLE dbo.PrivateAvatarObjects (
        PublicPath nvarchar(260) NOT NULL CONSTRAINT PK_PrivateAvatarObjects PRIMARY KEY,
        UserId int NOT NULL,
        StorageReference varchar(500) NOT NULL,
        CreatedAtUtc datetime2 NOT NULL CONSTRAINT DF_PrivateAvatarObjects_Created DEFAULT SYSUTCDATETIME()
    );
END;
IF OBJECT_ID(N'dbo.PrivateStorageMigration',N'U') IS NULL
BEGIN
    CREATE TABLE dbo.PrivateStorageMigration (
        RunId uniqueidentifier NOT NULL,
        Area varchar(16) NOT NULL,
        EntityId nvarchar(64) NOT NULL,
        OriginalReference nvarchar(max) NOT NULL,
        NewReference varchar(500) NOT NULL,
        ContentSha256 char(64) NOT NULL,
        FileSize bigint NOT NULL,
        VerifiedAtUtc datetime2 NULL,
        SwitchedAtUtc datetime2 NULL,
        RolledBackAtUtc datetime2 NULL,
        CONSTRAINT PK_PrivateStorageMigration PRIMARY KEY(RunId,Area,EntityId)
    );
END;
