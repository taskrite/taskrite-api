-- Add missing runtime schema without creating any permission grant.
SET XACT_ABORT ON;
IF OBJECT_ID(N'dbo.GitLab_User_Permissions',N'U') IS NULL
BEGIN
 CREATE TABLE dbo.GitLab_User_Permissions(
  ID int IDENTITY NOT NULL CONSTRAINT PK_GitLab_User_Permissions PRIMARY KEY,
  Product_ID int NOT NULL,User_ID int NOT NULL,GitLab_Config_ID int NULL,
  Permission_Key nvarchar(128) NOT NULL,Permission_State nvarchar(16) NOT NULL,
  Created_By int NULL,Created_At datetime2 NOT NULL DEFAULT SYSUTCDATETIME(),Updated_By int NULL,Updated_At datetime2 NULL,
  CONSTRAINT CK_GitLabPermissionState CHECK(Permission_State IN(N'allow',N'deny',N'inherit') AND (GitLab_Config_ID IS NOT NULL OR Permission_State<>N'inherit')),
  CONSTRAINT FK_GitLabPermission_Product FOREIGN KEY(Product_ID) REFERENCES dbo.Products(ID),
  CONSTRAINT FK_GitLabPermission_User FOREIGN KEY(User_ID) REFERENCES dbo.Users(ID)
 );
END;
IF COL_LENGTH(N'dbo.GitLab_User_Permissions',N'Permission_Key') IS NULL OR COL_LENGTH(N'dbo.GitLab_User_Permissions',N'Updated_At') IS NULL
 THROW 51044,'Installed GitLab permission schema requires explicit compatibility review',1;
IF NOT EXISTS(SELECT 1 FROM sys.indexes WHERE object_id=OBJECT_ID(N'dbo.GitLab_User_Permissions') AND name=N'UX_GitLabPermission_Product')
 CREATE UNIQUE INDEX UX_GitLabPermission_Product ON dbo.GitLab_User_Permissions(Product_ID,User_ID,Permission_Key) WHERE GitLab_Config_ID IS NULL;
IF NOT EXISTS(SELECT 1 FROM sys.indexes WHERE object_id=OBJECT_ID(N'dbo.GitLab_User_Permissions') AND name=N'UX_GitLabPermission_Config')
 CREATE UNIQUE INDEX UX_GitLabPermission_Config ON dbo.GitLab_User_Permissions(Product_ID,User_ID,GitLab_Config_ID,Permission_Key) WHERE GitLab_Config_ID IS NOT NULL;
-- Reject cross-product config associations, including pre-existing ones; never translate them into grants.
IF NOT EXISTS(SELECT 1 FROM sys.indexes WHERE object_id=OBJECT_ID(N'dbo.Product_Git_Integrations') AND name=N'UX_GitIntegration_IdProduct')
 CREATE UNIQUE INDEX UX_GitIntegration_IdProduct ON dbo.Product_Git_Integrations(Id,ProductId);
IF NOT EXISTS(SELECT 1 FROM sys.foreign_keys WHERE parent_object_id=OBJECT_ID(N'dbo.GitLab_User_Permissions') AND name=N'FK_GitLabPermission_ConfigScope')
 ALTER TABLE dbo.GitLab_User_Permissions WITH CHECK ADD CONSTRAINT FK_GitLabPermission_ConfigScope FOREIGN KEY(GitLab_Config_ID,Product_ID) REFERENCES dbo.Product_Git_Integrations(Id,ProductId);

IF OBJECT_ID(N'dbo.TodoStatuses',N'U') IS NULL
 CREATE TABLE dbo.TodoStatuses(Code nvarchar(32) NOT NULL CONSTRAINT PK_TodoStatuses PRIMARY KEY,Name nvarchar(100) NOT NULL);
IF NOT EXISTS(SELECT 1 FROM dbo.TodoStatuses WHERE Code=N'todo') INSERT dbo.TodoStatuses(Code,Name) VALUES(N'todo',N'To do');
IF NOT EXISTS(SELECT 1 FROM dbo.TodoStatuses WHERE Code=N'in-progress') INSERT dbo.TodoStatuses(Code,Name) VALUES(N'in-progress',N'In progress');
IF NOT EXISTS(SELECT 1 FROM dbo.TodoStatuses WHERE Code=N'done') INSERT dbo.TodoStatuses(Code,Name) VALUES(N'done',N'Done');
IF OBJECT_ID(N'dbo.UserTodos',N'U') IS NULL
BEGIN
 CREATE TABLE dbo.UserTodos(
  Id int IDENTITY NOT NULL CONSTRAINT PK_UserTodos PRIMARY KEY,UserId int NOT NULL,
  Title nvarchar(500) NOT NULL,Description nvarchar(max) NULL,Priority nvarchar(32) NOT NULL DEFAULT N'medium',Status nvarchar(32) NOT NULL DEFAULT N'todo',
  DueDate datetime2 NULL,CompletedAt datetime2 NULL,Tags nvarchar(max) NULL,AssigneeProfileId int NULL,
  CreatedAt datetime2 NOT NULL DEFAULT SYSUTCDATETIME(),UpdatedAt datetime2 NULL,IsDeleted bit NOT NULL DEFAULT 0,DeletedAt datetime2 NULL,
  CONSTRAINT FK_UserTodos_User FOREIGN KEY(UserId) REFERENCES dbo.Users(ID),
  CONSTRAINT FK_UserTodos_Profile FOREIGN KEY(AssigneeProfileId) REFERENCES dbo.User_Profiles(ID)
 );
 CREATE INDEX IX_UserTodos_Owner ON dbo.UserTodos(UserId,IsDeleted,CreatedAt);
END;
IF OBJECT_ID(N'dbo.UserTodoSubTasks',N'U') IS NULL
 CREATE TABLE dbo.UserTodoSubTasks(Id int IDENTITY NOT NULL CONSTRAINT PK_UserTodoSubTasks PRIMARY KEY,TodoId int NOT NULL,Title nvarchar(500) NOT NULL,IsCompleted bit NOT NULL DEFAULT 0,CreatedAt datetime2 NOT NULL DEFAULT SYSUTCDATETIME(),UpdatedAt datetime2 NULL,CONSTRAINT FK_UserTodoSubTasks_Todo FOREIGN KEY(TodoId) REFERENCES dbo.UserTodos(Id));
