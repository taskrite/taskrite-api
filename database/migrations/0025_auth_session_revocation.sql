-- Legacy tokens have no session binding and must authenticate again after rollout.
IF COL_LENGTH('dbo.Users','AuthSecurityVersion') IS NULL
    ALTER TABLE dbo.Users ADD AuthSecurityVersion bigint NOT NULL CONSTRAINT DF_Users_AuthSecurityVersion DEFAULT(0);
IF COL_LENGTH('dbo.RefreshTokens','AuthSessionId') IS NULL
    ALTER TABLE dbo.RefreshTokens ADD AuthSessionId uniqueidentifier NULL;
IF COL_LENGTH('dbo.RefreshTokens','AuthSecurityVersion') IS NULL
    ALTER TABLE dbo.RefreshTokens ADD AuthSecurityVersion bigint NOT NULL CONSTRAINT DF_RefreshTokens_AuthSecurityVersion DEFAULT(0);
IF NOT EXISTS(SELECT 1 FROM sys.indexes WHERE object_id=OBJECT_ID('dbo.RefreshTokens') AND name='IX_RefreshTokens_AuthSession')
    CREATE INDEX IX_RefreshTokens_AuthSession ON dbo.RefreshTokens(UserId,AuthSessionId) INCLUDE(IsRevoked,ExpiresAt,AuthSecurityVersion);
EXEC(N'CREATE OR ALTER TRIGGER dbo.TR_Users_InvalidateAuthSessions ON dbo.Users AFTER UPDATE AS
BEGIN
    SET NOCOUNT ON;
    IF NOT (UPDATE(Password) OR UPDATE(Is_Active) OR UPDATE(Is_Delete) OR UPDATE(Mail) OR UPDATE(Role_ID)) RETURN;
    DECLARE @Changed TABLE(Id int PRIMARY KEY);
    INSERT @Changed SELECT i.ID FROM inserted i JOIN deleted d ON i.ID=d.ID
      WHERE EXISTS(SELECT i.Password,i.Is_Active,i.Is_Delete,i.Mail,i.Role_ID EXCEPT SELECT d.Password,d.Is_Active,d.Is_Delete,d.Mail,d.Role_ID);
    UPDATE u SET AuthSecurityVersion=u.AuthSecurityVersion+1 FROM dbo.Users u JOIN @Changed c ON c.Id=u.ID;
    UPDATE r SET IsRevoked=1,RevokedAt=GETDATE() FROM dbo.RefreshTokens r JOIN @Changed c ON c.Id=r.UserId WHERE r.IsRevoked=0;
    UPDATE o SET Is_Used=1 FROM dbo.Login_OTP_Tokens o JOIN @Changed c ON c.Id=o.User_ID WHERE o.Is_Used=0;
END');
