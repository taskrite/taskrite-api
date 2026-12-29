IF OBJECT_ID(N'dbo.User_Availability_Preferences', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.User_Availability_Preferences
    (
        UserId INT NOT NULL CONSTRAINT PK_User_Availability_Preferences PRIMARY KEY,
        Preference NVARCHAR(16) NOT NULL CONSTRAINT DF_User_Availability_Preferences_Preference DEFAULT (N'Online'),
        Version BIGINT NOT NULL CONSTRAINT DF_User_Availability_Preferences_Version DEFAULT (1),
        UpdatedAt DATETIMEOFFSET NOT NULL CONSTRAINT DF_User_Availability_Preferences_UpdatedAt DEFAULT (SYSDATETIMEOFFSET()),
        CONSTRAINT FK_User_Availability_Preferences_Users FOREIGN KEY (UserId) REFERENCES dbo.Users(ID),
        CONSTRAINT CK_User_Availability_Preferences_Preference CHECK (Preference IN (N'Online', N'Away', N'Busy'))
    );
END;
GO
