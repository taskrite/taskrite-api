SET IDENTITY_INSERT dbo.UserRoles ON;
INSERT dbo.UserRoles(ID,Name) VALUES(2,'Synthetic changed role');
SET IDENTITY_INSERT dbo.UserRoles OFF;
