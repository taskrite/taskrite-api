-- No historical users are backfilled or presumed to have accepted.
IF OBJECT_ID('dbo.UserTermsAcceptances','U') IS NULL
BEGIN
    CREATE TABLE dbo.UserTermsAcceptances
    (
        UserId INT NOT NULL,
        TermsVersion NVARCHAR(64) NOT NULL,
        AcceptedAtUtc DATETIME2(7) NOT NULL DEFAULT SYSUTCDATETIME(),
        Source NVARCHAR(32) NOT NULL,
        CONSTRAINT PK_UserTermsAcceptances PRIMARY KEY(UserId,TermsVersion),
        CONSTRAINT FK_UserTermsAcceptances_User FOREIGN KEY(UserId) REFERENCES dbo.Users(ID) ON DELETE CASCADE,
        CONSTRAINT CK_UserTermsAcceptances_Source CHECK(Source IN ('registration','invitation'))
    );
END;
