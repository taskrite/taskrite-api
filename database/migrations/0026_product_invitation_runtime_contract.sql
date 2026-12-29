-- The existing invitation service already reads/writes this contract.
IF OBJECT_ID('dbo.Product_Invitations','U') IS NULL
BEGIN
    CREATE TABLE dbo.Product_Invitations
    (
        Invitation_ID int IDENTITY(1,1) NOT NULL CONSTRAINT PK_Product_Invitations PRIMARY KEY,
        Product_ID int NOT NULL,
        Invited_User_ID int NULL,
        Invited_Email nvarchar(320) NOT NULL,
        Invited_User_Name nvarchar(256) NULL,
        Invited_By_User_ID int NOT NULL,
        RoleId int NOT NULL,
        Status int NOT NULL CONSTRAINT DF_Product_Invitations_Status DEFAULT(0),
        Invited_Date datetime2 NOT NULL CONSTRAINT DF_Product_Invitations_Date DEFAULT(SYSUTCDATETIME()),
        Response_Date datetime2 NULL,
        Invite_Token nvarchar(256) NULL,
        Token_Expiry datetime2 NULL
    );
    CREATE INDEX IX_Product_Invitations_Product_Email_Status ON dbo.Product_Invitations(Product_ID,Invited_Email,Status);
    CREATE UNIQUE INDEX UX_Product_Invitations_Token ON dbo.Product_Invitations(Invite_Token) WHERE Invite_Token IS NOT NULL;
END;
