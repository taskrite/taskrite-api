-- Wave 1.1 canonical API Tester contract. Additive; no data deletion, cleanup, grants or privilege backfill.
-- Run through the transactional MigrationRunner. Existing incompatible shapes fail explicitly.
SET XACT_ABORT ON;
DECLARE @columns table(TableName sysname,ColumnName sysname,TypeName sysname,MaxLength int,Nullable bit,IdentityColumn bit,CollationName sysname NULL,AddSql nvarchar(max));
INSERT @columns VALUES
(N'API_Collections',N'Id',N'int',4,0,1,NULL,N''),
(N'API_Collections',N'ProductId',N'int',4,0,0,NULL,N''),
(N'API_Collections',N'CreatedBy',N'int',4,0,0,NULL,N''),
(N'API_Collections',N'Name',N'nvarchar',510,0,0,N'Turkish_CI_AS',N''),
(N'API_Collections',N'Description',N'nvarchar',-1,1,0,N'Turkish_CI_AS',N'ALTER TABLE dbo.[API_Collections] ADD [Description] nvarchar(max) COLLATE Turkish_CI_AS NULL;'),
(N'API_Collections',N'Color',N'varchar',7,1,0,N'Turkish_CI_AS',N'ALTER TABLE dbo.[API_Collections] ADD [Color] varchar(7) COLLATE Turkish_CI_AS NULL;'),
(N'API_Collections',N'CreatedAt',N'datetime',8,1,0,NULL,N'ALTER TABLE dbo.[API_Collections] ADD [CreatedAt] datetime NULL;'),
(N'API_Collections',N'UpdatedAt',N'datetime',8,1,0,NULL,N'ALTER TABLE dbo.[API_Collections] ADD [UpdatedAt] datetime NULL;'),
(N'API_Collections',N'IsDeleted',N'bit',1,1,0,NULL,N'ALTER TABLE dbo.[API_Collections] ADD [IsDeleted] bit NULL;'),
(N'API_Collections',N'ParentCollectionId',N'int',4,1,0,NULL,N'ALTER TABLE dbo.[API_Collections] ADD [ParentCollectionId] int NULL;'),
(N'API_Request_Environment_Variables',N'Id',N'int',4,0,1,NULL,N''),
(N'API_Request_Environment_Variables',N'ProductId',N'int',4,0,0,NULL,N''),
(N'API_Request_Environment_Variables',N'EnvironmentId',N'int',4,0,0,NULL,N''),
(N'API_Request_Environment_Variables',N'CreatedBy',N'int',4,0,0,NULL,N''),
(N'API_Request_Environment_Variables',N'Key',N'nvarchar',240,0,0,N'Turkish_CI_AS',N''),
(N'API_Request_Environment_Variables',N'Value',N'nvarchar',-1,1,0,N'Turkish_CI_AS',N'ALTER TABLE dbo.[API_Request_Environment_Variables] ADD [Value] nvarchar(max) COLLATE Turkish_CI_AS NULL;'),
(N'API_Request_Environment_Variables',N'IsSecret',N'bit',1,0,0,NULL,N'ALTER TABLE dbo.[API_Request_Environment_Variables] ADD [IsSecret] bit NOT NULL DEFAULT(0) WITH VALUES;'),
(N'API_Request_Environment_Variables',N'CreatedAt',N'datetime',8,0,0,NULL,N''),
(N'API_Request_Environment_Variables',N'UpdatedAt',N'datetime',8,0,0,NULL,N''),
(N'API_Request_Environment_Variables',N'IsDeleted',N'bit',1,0,0,NULL,N''),
(N'API_Request_Environments',N'Id',N'int',4,0,1,NULL,N''),
(N'API_Request_Environments',N'ProductId',N'int',4,0,0,NULL,N''),
(N'API_Request_Environments',N'CreatedBy',N'int',4,0,0,NULL,N''),
(N'API_Request_Environments',N'Name',N'nvarchar',240,0,0,N'Turkish_CI_AS',N''),
(N'API_Request_Environments',N'Description',N'nvarchar',1000,1,0,N'Turkish_CI_AS',N'ALTER TABLE dbo.[API_Request_Environments] ADD [Description] nvarchar(500) COLLATE Turkish_CI_AS NULL;'),
(N'API_Request_Environments',N'IsDefault',N'bit',1,0,0,NULL,N''),
(N'API_Request_Environments',N'CreatedAt',N'datetime',8,0,0,NULL,N''),
(N'API_Request_Environments',N'UpdatedAt',N'datetime',8,0,0,NULL,N''),
(N'API_Request_Environments',N'IsDeleted',N'bit',1,0,0,NULL,N''),
(N'API_Request_Executions',N'Id',N'int',4,0,1,NULL,N''),
(N'API_Request_Executions',N'ProductId',N'int',4,0,0,NULL,N''),
(N'API_Request_Executions',N'TemplateId',N'int',4,1,0,NULL,N'ALTER TABLE dbo.[API_Request_Executions] ADD [TemplateId] int NULL;'),
(N'API_Request_Executions',N'ExecutedBy',N'int',4,0,0,NULL,N''),
(N'API_Request_Executions',N'Method',N'nvarchar',32,0,0,N'Turkish_CI_AS',N''),
(N'API_Request_Executions',N'URL',N'nvarchar',-1,0,0,N'Turkish_CI_AS',N''),
(N'API_Request_Executions',N'Headers',N'nvarchar',-1,0,0,N'Turkish_CI_AS',N''),
(N'API_Request_Executions',N'Body',N'nvarchar',-1,1,0,N'Turkish_CI_AS',N'ALTER TABLE dbo.[API_Request_Executions] ADD [Body] nvarchar(max) COLLATE Turkish_CI_AS NULL;'),
(N'API_Request_Executions',N'BodyFormat',N'nvarchar',100,1,0,N'Turkish_CI_AS',N'ALTER TABLE dbo.[API_Request_Executions] ADD [BodyFormat] nvarchar(50) COLLATE Turkish_CI_AS NULL;'),
(N'API_Request_Executions',N'AuthType',N'nvarchar',100,1,0,N'Turkish_CI_AS',N'ALTER TABLE dbo.[API_Request_Executions] ADD [AuthType] nvarchar(50) COLLATE Turkish_CI_AS NULL;'),
(N'API_Request_Executions',N'AuthToken',N'nvarchar',-1,1,0,N'Turkish_CI_AS',N'ALTER TABLE dbo.[API_Request_Executions] ADD [AuthToken] nvarchar(max) COLLATE Turkish_CI_AS NULL;'),
(N'API_Request_Executions',N'StatusCode',N'int',4,1,0,NULL,N'ALTER TABLE dbo.[API_Request_Executions] ADD [StatusCode] int NULL;'),
(N'API_Request_Executions',N'Response',N'nvarchar',-1,1,0,N'Turkish_CI_AS',N'ALTER TABLE dbo.[API_Request_Executions] ADD [Response] nvarchar(max) COLLATE Turkish_CI_AS NULL;'),
(N'API_Request_Executions',N'ResponseTime',N'int',4,1,0,NULL,N'ALTER TABLE dbo.[API_Request_Executions] ADD [ResponseTime] int NULL;'),
(N'API_Request_Executions',N'Error',N'nvarchar',-1,1,0,N'Turkish_CI_AS',N'ALTER TABLE dbo.[API_Request_Executions] ADD [Error] nvarchar(max) COLLATE Turkish_CI_AS NULL;'),
(N'API_Request_Executions',N'CreatedAt',N'datetime',8,0,0,NULL,N''),
(N'API_Request_Executions',N'IsDeleted',N'bit',1,0,0,NULL,N''),
(N'API_Request_Executions',N'ResponseHeadersJson',N'nvarchar',-1,1,0,N'Turkish_CI_AS',N'ALTER TABLE dbo.[API_Request_Executions] ADD [ResponseHeadersJson] nvarchar(max) COLLATE Turkish_CI_AS NULL;'),
(N'API_Request_Executions',N'ResponseCookiesJson',N'nvarchar',-1,1,0,N'Turkish_CI_AS',N'ALTER TABLE dbo.[API_Request_Executions] ADD [ResponseCookiesJson] nvarchar(max) COLLATE Turkish_CI_AS NULL;'),
(N'API_Request_Executions',N'ResponseSizeBytes',N'bigint',8,1,0,NULL,N'ALTER TABLE dbo.[API_Request_Executions] ADD [ResponseSizeBytes] bigint NULL;'),
(N'API_Request_Executions',N'ResponseContentType',N'nvarchar',1024,1,0,N'Turkish_CI_AS',N'ALTER TABLE dbo.[API_Request_Executions] ADD [ResponseContentType] nvarchar(512) COLLATE Turkish_CI_AS NULL;'),
(N'API_Request_Executions',N'FinalUrl',N'nvarchar',4096,1,0,N'Turkish_CI_AS',N'ALTER TABLE dbo.[API_Request_Executions] ADD [FinalUrl] nvarchar(2048) COLLATE Turkish_CI_AS NULL;'),
(N'API_Request_Executions',N'IsBodyTruncated',N'bit',1,1,0,NULL,N'ALTER TABLE dbo.[API_Request_Executions] ADD [IsBodyTruncated] bit NULL;'),
(N'API_Request_Templates',N'Id',N'int',4,0,1,NULL,N''),
(N'API_Request_Templates',N'ProductId',N'int',4,0,0,NULL,N''),
(N'API_Request_Templates',N'CollectionId',N'int',4,0,0,NULL,N''),
(N'API_Request_Templates',N'CreatedBy',N'int',4,0,0,NULL,N''),
(N'API_Request_Templates',N'RequestName',N'nvarchar',400,0,0,N'Turkish_CI_AS',N''),
(N'API_Request_Templates',N'Method',N'nvarchar',20,0,0,N'Turkish_CI_AS',N''),
(N'API_Request_Templates',N'URL',N'nvarchar',-1,0,0,N'Turkish_CI_AS',N''),
(N'API_Request_Templates',N'Headers',N'nvarchar',-1,0,0,N'Turkish_CI_AS',N''),
(N'API_Request_Templates',N'Body',N'nvarchar',-1,1,0,N'Turkish_CI_AS',N'ALTER TABLE dbo.[API_Request_Templates] ADD [Body] nvarchar(max) COLLATE Turkish_CI_AS NULL;'),
(N'API_Request_Templates',N'BodyFormat',N'nvarchar',100,1,0,N'Turkish_CI_AS',N'ALTER TABLE dbo.[API_Request_Templates] ADD [BodyFormat] nvarchar(50) COLLATE Turkish_CI_AS NULL;'),
(N'API_Request_Templates',N'AuthType',N'nvarchar',100,1,0,N'Turkish_CI_AS',N'ALTER TABLE dbo.[API_Request_Templates] ADD [AuthType] nvarchar(50) COLLATE Turkish_CI_AS NULL;'),
(N'API_Request_Templates',N'AuthToken',N'nvarchar',-1,1,0,N'Turkish_CI_AS',N'ALTER TABLE dbo.[API_Request_Templates] ADD [AuthToken] nvarchar(max) COLLATE Turkish_CI_AS NULL;'),
(N'API_Request_Templates',N'CreatedAt',N'datetime',8,0,0,NULL,N''),
(N'API_Request_Templates',N'UpdatedAt',N'datetime',8,1,0,NULL,N'ALTER TABLE dbo.[API_Request_Templates] ADD [UpdatedAt] datetime NULL;'),
(N'API_Request_Templates',N'IsDeleted',N'bit',1,0,0,NULL,N'');
DECLARE @error nvarchar(2048);
IF EXISTS(SELECT 1 FROM @columns e WHERE OBJECT_ID(N'dbo.'+e.TableName) IS NOT NULL AND OBJECT_ID(N'dbo.'+e.TableName,N'U') IS NULL)
    THROW 51055,'API Tester schema object is not a user table.',1;
SELECT TOP(1) @error=N'API Tester incompatible column: dbo.'+e.TableName+N'.'+e.ColumnName
FROM @columns e LEFT JOIN sys.columns c ON c.object_id=OBJECT_ID(N'dbo.'+e.TableName,N'U') AND c.name=e.ColumnName
WHERE OBJECT_ID(N'dbo.'+e.TableName,N'U') IS NOT NULL AND
 ((c.column_id IS NULL AND e.AddSql=N'') OR (c.column_id IS NOT NULL AND
  (TYPE_NAME(c.user_type_id)<>e.TypeName OR c.max_length<>e.MaxLength OR c.is_nullable<>e.Nullable OR c.is_identity<>e.IdentityColumn
   OR c.is_computed=1 OR ISNULL(c.collation_name,N'')<>ISNULL(e.CollationName,N''))));
IF @error IS NOT NULL THROW 51055,@error,1;
IF EXISTS(SELECT 1 FROM sys.columns c JOIN sys.tables t ON t.object_id=c.object_id JOIN sys.schemas s ON s.schema_id=t.schema_id
 WHERE s.name=N'dbo' AND EXISTS(SELECT 1 FROM @columns e WHERE e.TableName=t.name)
 AND NOT EXISTS(SELECT 1 FROM @columns e WHERE e.TableName=t.name AND e.ColumnName=c.name))
 THROW 51055,'API Tester table has columns outside the reviewed schema contract.',1;
IF EXISTS(SELECT 1 FROM sys.check_constraints WHERE parent_object_id IN (OBJECT_ID(N'dbo.API_Collections'),OBJECT_ID(N'dbo.API_Request_Environments'),OBJECT_ID(N'dbo.API_Request_Environment_Variables'),OBJECT_ID(N'dbo.API_Request_Templates'),OBJECT_ID(N'dbo.API_Request_Executions')))
 THROW 51055,'API Tester table has an unreviewed CHECK constraint.',1;
IF EXISTS(SELECT 1 FROM sys.triggers WHERE parent_class=1 AND parent_id IN (OBJECT_ID(N'dbo.API_Collections'),OBJECT_ID(N'dbo.API_Request_Environments'),OBJECT_ID(N'dbo.API_Request_Environment_Variables'),OBJECT_ID(N'dbo.API_Request_Templates'),OBJECT_ID(N'dbo.API_Request_Executions')))
 THROW 51055,'API Tester table has an unreviewed DML trigger.',1;
IF EXISTS(SELECT 1 FROM sys.indexes WHERE object_id IN (OBJECT_ID(N'dbo.API_Collections'),OBJECT_ID(N'dbo.API_Request_Environments'),OBJECT_ID(N'dbo.API_Request_Environment_Variables'),OBJECT_ID(N'dbo.API_Request_Templates'),OBJECT_ID(N'dbo.API_Request_Executions')) AND is_unique=1 AND is_primary_key=0)
 THROW 51055,'API Tester table has an unreviewed unique index.',1;
IF OBJECT_ID(N'dbo.API_Collections',N'U') IS NULL EXEC(N'CREATE TABLE [dbo].[API_Collections] ([Id] int IDENTITY(1,1) NOT NULL,[ProductId] int NOT NULL,[CreatedBy] int NOT NULL,[Name] nvarchar(255) COLLATE Turkish_CI_AS NOT NULL,[Description] nvarchar(max) COLLATE Turkish_CI_AS NULL,[Color] varchar(7) COLLATE Turkish_CI_AS NULL,[CreatedAt] datetime NULL,[UpdatedAt] datetime NULL,[IsDeleted] bit NULL,[ParentCollectionId] int NULL);');
IF OBJECT_ID(N'dbo.API_Request_Environments',N'U') IS NULL EXEC(N'CREATE TABLE [dbo].[API_Request_Environments] ([Id] int IDENTITY(1,1) NOT NULL,[ProductId] int NOT NULL,[CreatedBy] int NOT NULL,[Name] nvarchar(120) COLLATE Turkish_CI_AS NOT NULL,[Description] nvarchar(500) COLLATE Turkish_CI_AS NULL,[IsDefault] bit NOT NULL,[CreatedAt] datetime NOT NULL,[UpdatedAt] datetime NOT NULL,[IsDeleted] bit NOT NULL);');
IF OBJECT_ID(N'dbo.API_Request_Environment_Variables',N'U') IS NULL EXEC(N'CREATE TABLE [dbo].[API_Request_Environment_Variables] ([Id] int IDENTITY(1,1) NOT NULL,[ProductId] int NOT NULL,[EnvironmentId] int NOT NULL,[CreatedBy] int NOT NULL,[Key] nvarchar(120) COLLATE Turkish_CI_AS NOT NULL,[Value] nvarchar(max) COLLATE Turkish_CI_AS NULL,[IsSecret] bit NOT NULL,[CreatedAt] datetime NOT NULL,[UpdatedAt] datetime NOT NULL,[IsDeleted] bit NOT NULL);');
IF OBJECT_ID(N'dbo.API_Request_Templates',N'U') IS NULL EXEC(N'CREATE TABLE [dbo].[API_Request_Templates] ([Id] int IDENTITY(1,1) NOT NULL,[ProductId] int NOT NULL,[CollectionId] int NOT NULL,[CreatedBy] int NOT NULL,[RequestName] nvarchar(200) COLLATE Turkish_CI_AS NOT NULL,[Method] nvarchar(10) COLLATE Turkish_CI_AS NOT NULL,[URL] nvarchar(max) COLLATE Turkish_CI_AS NOT NULL,[Headers] nvarchar(max) COLLATE Turkish_CI_AS NOT NULL,[Body] nvarchar(max) COLLATE Turkish_CI_AS NULL,[BodyFormat] nvarchar(50) COLLATE Turkish_CI_AS NULL,[AuthType] nvarchar(50) COLLATE Turkish_CI_AS NULL,[AuthToken] nvarchar(max) COLLATE Turkish_CI_AS NULL,[CreatedAt] datetime NOT NULL,[UpdatedAt] datetime NULL,[IsDeleted] bit NOT NULL);');
IF OBJECT_ID(N'dbo.API_Request_Executions',N'U') IS NULL EXEC(N'CREATE TABLE [dbo].[API_Request_Executions] ([Id] int IDENTITY(1,1) NOT NULL,[ProductId] int NOT NULL,[TemplateId] int NULL,[ExecutedBy] int NOT NULL,[Method] nvarchar(16) COLLATE Turkish_CI_AS NOT NULL,[URL] nvarchar(max) COLLATE Turkish_CI_AS NOT NULL,[Headers] nvarchar(max) COLLATE Turkish_CI_AS NOT NULL,[Body] nvarchar(max) COLLATE Turkish_CI_AS NULL,[BodyFormat] nvarchar(50) COLLATE Turkish_CI_AS NULL,[AuthType] nvarchar(50) COLLATE Turkish_CI_AS NULL,[AuthToken] nvarchar(max) COLLATE Turkish_CI_AS NULL,[StatusCode] int NULL,[Response] nvarchar(max) COLLATE Turkish_CI_AS NULL,[ResponseTime] int NULL,[Error] nvarchar(max) COLLATE Turkish_CI_AS NULL,[CreatedAt] datetime NOT NULL,[IsDeleted] bit NOT NULL,[ResponseHeadersJson] nvarchar(max) COLLATE Turkish_CI_AS NULL,[ResponseCookiesJson] nvarchar(max) COLLATE Turkish_CI_AS NULL,[ResponseSizeBytes] bigint NULL,[ResponseContentType] nvarchar(512) COLLATE Turkish_CI_AS NULL,[FinalUrl] nvarchar(2048) COLLATE Turkish_CI_AS NULL,[IsBodyTruncated] bit NULL);');
DECLARE @add nvarchar(max),@table sysname,@column sysname;
DECLARE missing CURSOR LOCAL FAST_FORWARD FOR SELECT e.AddSql,e.TableName,e.ColumnName FROM @columns e
 WHERE e.AddSql<>N'' AND NOT EXISTS(SELECT 1 FROM sys.columns c WHERE c.object_id=OBJECT_ID(N'dbo.'+e.TableName,N'U') AND c.name=e.ColumnName);
OPEN missing;FETCH NEXT FROM missing INTO @add,@table,@column;
WHILE @@FETCH_STATUS=0 BEGIN EXEC sys.sp_executesql @add;PRINT N'Completed API Tester column: '+@table+N'.'+@column;FETCH NEXT FROM missing INTO @add,@table,@column;END;
CLOSE missing;DEALLOCATE missing;
IF EXISTS(SELECT 1 FROM sys.indexes i WHERE i.object_id=OBJECT_ID(N'dbo.API_Collections') AND i.is_primary_key=1 AND
 (i.is_disabled=1 OR i.ignore_dup_key=1 OR (SELECT COUNT(*) FROM sys.index_columns ic WHERE ic.object_id=i.object_id AND ic.index_id=i.index_id AND ic.key_ordinal>0)<>1 OR
 NOT EXISTS(SELECT 1 FROM sys.index_columns ic JOIN sys.columns c ON c.object_id=ic.object_id AND c.column_id=ic.column_id WHERE ic.object_id=i.object_id AND ic.index_id=i.index_id AND ic.key_ordinal=1 AND c.name=N'Id')))
 THROW 51055,'API Tester incompatible primary key: API_Collections',1;
IF NOT EXISTS(SELECT 1 FROM sys.indexes WHERE object_id=OBJECT_ID(N'dbo.API_Collections') AND is_primary_key=1)
 EXEC(N'ALTER TABLE dbo.[API_Collections] ADD CONSTRAINT [PK_API_Collections] PRIMARY KEY ([Id]);');
IF EXISTS(SELECT 1 FROM sys.indexes i WHERE i.object_id=OBJECT_ID(N'dbo.API_Request_Environments') AND i.is_primary_key=1 AND
 (i.is_disabled=1 OR i.ignore_dup_key=1 OR (SELECT COUNT(*) FROM sys.index_columns ic WHERE ic.object_id=i.object_id AND ic.index_id=i.index_id AND ic.key_ordinal>0)<>1 OR
 NOT EXISTS(SELECT 1 FROM sys.index_columns ic JOIN sys.columns c ON c.object_id=ic.object_id AND c.column_id=ic.column_id WHERE ic.object_id=i.object_id AND ic.index_id=i.index_id AND ic.key_ordinal=1 AND c.name=N'Id')))
 THROW 51055,'API Tester incompatible primary key: API_Request_Environments',1;
IF NOT EXISTS(SELECT 1 FROM sys.indexes WHERE object_id=OBJECT_ID(N'dbo.API_Request_Environments') AND is_primary_key=1)
 EXEC(N'ALTER TABLE dbo.[API_Request_Environments] ADD CONSTRAINT [PK_API_Request_Environments] PRIMARY KEY ([Id]);');
IF EXISTS(SELECT 1 FROM sys.indexes i WHERE i.object_id=OBJECT_ID(N'dbo.API_Request_Environment_Variables') AND i.is_primary_key=1 AND
 (i.is_disabled=1 OR i.ignore_dup_key=1 OR (SELECT COUNT(*) FROM sys.index_columns ic WHERE ic.object_id=i.object_id AND ic.index_id=i.index_id AND ic.key_ordinal>0)<>1 OR
 NOT EXISTS(SELECT 1 FROM sys.index_columns ic JOIN sys.columns c ON c.object_id=ic.object_id AND c.column_id=ic.column_id WHERE ic.object_id=i.object_id AND ic.index_id=i.index_id AND ic.key_ordinal=1 AND c.name=N'Id')))
 THROW 51055,'API Tester incompatible primary key: API_Request_Environment_Variables',1;
IF NOT EXISTS(SELECT 1 FROM sys.indexes WHERE object_id=OBJECT_ID(N'dbo.API_Request_Environment_Variables') AND is_primary_key=1)
 EXEC(N'ALTER TABLE dbo.[API_Request_Environment_Variables] ADD CONSTRAINT [PK_API_Request_Environment_Variables] PRIMARY KEY ([Id]);');
IF EXISTS(SELECT 1 FROM sys.indexes i WHERE i.object_id=OBJECT_ID(N'dbo.API_Request_Templates') AND i.is_primary_key=1 AND
 (i.is_disabled=1 OR i.ignore_dup_key=1 OR (SELECT COUNT(*) FROM sys.index_columns ic WHERE ic.object_id=i.object_id AND ic.index_id=i.index_id AND ic.key_ordinal>0)<>1 OR
 NOT EXISTS(SELECT 1 FROM sys.index_columns ic JOIN sys.columns c ON c.object_id=ic.object_id AND c.column_id=ic.column_id WHERE ic.object_id=i.object_id AND ic.index_id=i.index_id AND ic.key_ordinal=1 AND c.name=N'Id')))
 THROW 51055,'API Tester incompatible primary key: API_Request_Templates',1;
IF NOT EXISTS(SELECT 1 FROM sys.indexes WHERE object_id=OBJECT_ID(N'dbo.API_Request_Templates') AND is_primary_key=1)
 EXEC(N'ALTER TABLE dbo.[API_Request_Templates] ADD CONSTRAINT [PK_API_Request_Templates] PRIMARY KEY ([Id]);');
IF EXISTS(SELECT 1 FROM sys.indexes i WHERE i.object_id=OBJECT_ID(N'dbo.API_Request_Executions') AND i.is_primary_key=1 AND
 (i.is_disabled=1 OR i.ignore_dup_key=1 OR (SELECT COUNT(*) FROM sys.index_columns ic WHERE ic.object_id=i.object_id AND ic.index_id=i.index_id AND ic.key_ordinal>0)<>1 OR
 NOT EXISTS(SELECT 1 FROM sys.index_columns ic JOIN sys.columns c ON c.object_id=ic.object_id AND c.column_id=ic.column_id WHERE ic.object_id=i.object_id AND ic.index_id=i.index_id AND ic.key_ordinal=1 AND c.name=N'Id')))
 THROW 51055,'API Tester incompatible primary key: API_Request_Executions',1;
IF NOT EXISTS(SELECT 1 FROM sys.indexes WHERE object_id=OBJECT_ID(N'dbo.API_Request_Executions') AND is_primary_key=1)
 EXEC(N'ALTER TABLE dbo.[API_Request_Executions] ADD CONSTRAINT [PK_API_Request_Executions] PRIMARY KEY ([Id]);');
IF EXISTS(SELECT 1 FROM sys.default_constraints d JOIN sys.columns c ON c.object_id=d.parent_object_id AND c.column_id=d.parent_column_id
 WHERE d.parent_object_id=OBJECT_ID(N'dbo.API_Collections') AND c.name=N'Color' AND
 LOWER(REPLACE(REPLACE(REPLACE(REPLACE(REPLACE(d.definition,N'(',N''),N')',N''),N' ',N''),CHAR(13),N''),CHAR(10),N''))<>N'''#3b82f6''')
 THROW 51055,'API Tester incompatible default: API_Collections.Color',1;
IF NOT EXISTS(SELECT 1 FROM sys.default_constraints d JOIN sys.columns c ON c.object_id=d.parent_object_id AND c.column_id=d.parent_column_id WHERE d.parent_object_id=OBJECT_ID(N'dbo.API_Collections') AND c.name=N'Color')
 EXEC(N'ALTER TABLE dbo.[API_Collections] ADD CONSTRAINT [DF_W11_API_Collections_Color] DEFAULT (''#3B82F6'') FOR [Color];');
IF EXISTS(SELECT 1 FROM sys.default_constraints d JOIN sys.columns c ON c.object_id=d.parent_object_id AND c.column_id=d.parent_column_id
 WHERE d.parent_object_id=OBJECT_ID(N'dbo.API_Collections') AND c.name=N'CreatedAt' AND
 LOWER(REPLACE(REPLACE(REPLACE(REPLACE(REPLACE(d.definition,N'(',N''),N')',N''),N' ',N''),CHAR(13),N''),CHAR(10),N''))<>N'getdate')
 THROW 51055,'API Tester incompatible default: API_Collections.CreatedAt',1;
IF NOT EXISTS(SELECT 1 FROM sys.default_constraints d JOIN sys.columns c ON c.object_id=d.parent_object_id AND c.column_id=d.parent_column_id WHERE d.parent_object_id=OBJECT_ID(N'dbo.API_Collections') AND c.name=N'CreatedAt')
 EXEC(N'ALTER TABLE dbo.[API_Collections] ADD CONSTRAINT [DF_W11_API_Collections_CreatedAt] DEFAULT (getdate()) FOR [CreatedAt];');
IF EXISTS(SELECT 1 FROM sys.default_constraints d JOIN sys.columns c ON c.object_id=d.parent_object_id AND c.column_id=d.parent_column_id
 WHERE d.parent_object_id=OBJECT_ID(N'dbo.API_Collections') AND c.name=N'UpdatedAt' AND
 LOWER(REPLACE(REPLACE(REPLACE(REPLACE(REPLACE(d.definition,N'(',N''),N')',N''),N' ',N''),CHAR(13),N''),CHAR(10),N''))<>N'getdate')
 THROW 51055,'API Tester incompatible default: API_Collections.UpdatedAt',1;
IF NOT EXISTS(SELECT 1 FROM sys.default_constraints d JOIN sys.columns c ON c.object_id=d.parent_object_id AND c.column_id=d.parent_column_id WHERE d.parent_object_id=OBJECT_ID(N'dbo.API_Collections') AND c.name=N'UpdatedAt')
 EXEC(N'ALTER TABLE dbo.[API_Collections] ADD CONSTRAINT [DF_W11_API_Collections_UpdatedAt] DEFAULT (getdate()) FOR [UpdatedAt];');
IF EXISTS(SELECT 1 FROM sys.default_constraints d JOIN sys.columns c ON c.object_id=d.parent_object_id AND c.column_id=d.parent_column_id
 WHERE d.parent_object_id=OBJECT_ID(N'dbo.API_Collections') AND c.name=N'IsDeleted' AND
 LOWER(REPLACE(REPLACE(REPLACE(REPLACE(REPLACE(d.definition,N'(',N''),N')',N''),N' ',N''),CHAR(13),N''),CHAR(10),N''))<>N'0')
 THROW 51055,'API Tester incompatible default: API_Collections.IsDeleted',1;
IF NOT EXISTS(SELECT 1 FROM sys.default_constraints d JOIN sys.columns c ON c.object_id=d.parent_object_id AND c.column_id=d.parent_column_id WHERE d.parent_object_id=OBJECT_ID(N'dbo.API_Collections') AND c.name=N'IsDeleted')
 EXEC(N'ALTER TABLE dbo.[API_Collections] ADD CONSTRAINT [DF_W11_API_Collections_IsDeleted] DEFAULT ((0)) FOR [IsDeleted];');
IF EXISTS(SELECT 1 FROM sys.default_constraints d JOIN sys.columns c ON c.object_id=d.parent_object_id AND c.column_id=d.parent_column_id
 WHERE d.parent_object_id=OBJECT_ID(N'dbo.API_Request_Environment_Variables') AND c.name=N'IsSecret' AND
 LOWER(REPLACE(REPLACE(REPLACE(REPLACE(REPLACE(d.definition,N'(',N''),N')',N''),N' ',N''),CHAR(13),N''),CHAR(10),N''))<>N'0')
 THROW 51055,'API Tester incompatible default: API_Request_Environment_Variables.IsSecret',1;
IF NOT EXISTS(SELECT 1 FROM sys.default_constraints d JOIN sys.columns c ON c.object_id=d.parent_object_id AND c.column_id=d.parent_column_id WHERE d.parent_object_id=OBJECT_ID(N'dbo.API_Request_Environment_Variables') AND c.name=N'IsSecret')
 EXEC(N'ALTER TABLE dbo.[API_Request_Environment_Variables] ADD CONSTRAINT [DF_W11_API_Request_Environment_Variables_IsSecret] DEFAULT ((0)) FOR [IsSecret];');
IF EXISTS(SELECT 1 FROM sys.default_constraints d JOIN sys.columns c ON c.object_id=d.parent_object_id AND c.column_id=d.parent_column_id
 WHERE d.parent_object_id=OBJECT_ID(N'dbo.API_Request_Environment_Variables') AND c.name=N'CreatedAt' AND
 LOWER(REPLACE(REPLACE(REPLACE(REPLACE(REPLACE(d.definition,N'(',N''),N')',N''),N' ',N''),CHAR(13),N''),CHAR(10),N''))<>N'getdate')
 THROW 51055,'API Tester incompatible default: API_Request_Environment_Variables.CreatedAt',1;
IF NOT EXISTS(SELECT 1 FROM sys.default_constraints d JOIN sys.columns c ON c.object_id=d.parent_object_id AND c.column_id=d.parent_column_id WHERE d.parent_object_id=OBJECT_ID(N'dbo.API_Request_Environment_Variables') AND c.name=N'CreatedAt')
 EXEC(N'ALTER TABLE dbo.[API_Request_Environment_Variables] ADD CONSTRAINT [DF_W11_API_Request_Environment_Variables_CreatedAt] DEFAULT (getdate()) FOR [CreatedAt];');
IF EXISTS(SELECT 1 FROM sys.default_constraints d JOIN sys.columns c ON c.object_id=d.parent_object_id AND c.column_id=d.parent_column_id
 WHERE d.parent_object_id=OBJECT_ID(N'dbo.API_Request_Environment_Variables') AND c.name=N'UpdatedAt' AND
 LOWER(REPLACE(REPLACE(REPLACE(REPLACE(REPLACE(d.definition,N'(',N''),N')',N''),N' ',N''),CHAR(13),N''),CHAR(10),N''))<>N'getdate')
 THROW 51055,'API Tester incompatible default: API_Request_Environment_Variables.UpdatedAt',1;
IF NOT EXISTS(SELECT 1 FROM sys.default_constraints d JOIN sys.columns c ON c.object_id=d.parent_object_id AND c.column_id=d.parent_column_id WHERE d.parent_object_id=OBJECT_ID(N'dbo.API_Request_Environment_Variables') AND c.name=N'UpdatedAt')
 EXEC(N'ALTER TABLE dbo.[API_Request_Environment_Variables] ADD CONSTRAINT [DF_W11_API_Request_Environment_Variables_UpdatedAt] DEFAULT (getdate()) FOR [UpdatedAt];');
IF EXISTS(SELECT 1 FROM sys.default_constraints d JOIN sys.columns c ON c.object_id=d.parent_object_id AND c.column_id=d.parent_column_id
 WHERE d.parent_object_id=OBJECT_ID(N'dbo.API_Request_Environment_Variables') AND c.name=N'IsDeleted' AND
 LOWER(REPLACE(REPLACE(REPLACE(REPLACE(REPLACE(d.definition,N'(',N''),N')',N''),N' ',N''),CHAR(13),N''),CHAR(10),N''))<>N'0')
 THROW 51055,'API Tester incompatible default: API_Request_Environment_Variables.IsDeleted',1;
IF NOT EXISTS(SELECT 1 FROM sys.default_constraints d JOIN sys.columns c ON c.object_id=d.parent_object_id AND c.column_id=d.parent_column_id WHERE d.parent_object_id=OBJECT_ID(N'dbo.API_Request_Environment_Variables') AND c.name=N'IsDeleted')
 EXEC(N'ALTER TABLE dbo.[API_Request_Environment_Variables] ADD CONSTRAINT [DF_W11_API_Request_Environment_Variables_IsDeleted] DEFAULT ((0)) FOR [IsDeleted];');
IF EXISTS(SELECT 1 FROM sys.default_constraints d JOIN sys.columns c ON c.object_id=d.parent_object_id AND c.column_id=d.parent_column_id
 WHERE d.parent_object_id=OBJECT_ID(N'dbo.API_Request_Environments') AND c.name=N'IsDefault' AND
 LOWER(REPLACE(REPLACE(REPLACE(REPLACE(REPLACE(d.definition,N'(',N''),N')',N''),N' ',N''),CHAR(13),N''),CHAR(10),N''))<>N'0')
 THROW 51055,'API Tester incompatible default: API_Request_Environments.IsDefault',1;
IF NOT EXISTS(SELECT 1 FROM sys.default_constraints d JOIN sys.columns c ON c.object_id=d.parent_object_id AND c.column_id=d.parent_column_id WHERE d.parent_object_id=OBJECT_ID(N'dbo.API_Request_Environments') AND c.name=N'IsDefault')
 EXEC(N'ALTER TABLE dbo.[API_Request_Environments] ADD CONSTRAINT [DF_W11_API_Request_Environments_IsDefault] DEFAULT ((0)) FOR [IsDefault];');
IF EXISTS(SELECT 1 FROM sys.default_constraints d JOIN sys.columns c ON c.object_id=d.parent_object_id AND c.column_id=d.parent_column_id
 WHERE d.parent_object_id=OBJECT_ID(N'dbo.API_Request_Environments') AND c.name=N'CreatedAt' AND
 LOWER(REPLACE(REPLACE(REPLACE(REPLACE(REPLACE(d.definition,N'(',N''),N')',N''),N' ',N''),CHAR(13),N''),CHAR(10),N''))<>N'getdate')
 THROW 51055,'API Tester incompatible default: API_Request_Environments.CreatedAt',1;
IF NOT EXISTS(SELECT 1 FROM sys.default_constraints d JOIN sys.columns c ON c.object_id=d.parent_object_id AND c.column_id=d.parent_column_id WHERE d.parent_object_id=OBJECT_ID(N'dbo.API_Request_Environments') AND c.name=N'CreatedAt')
 EXEC(N'ALTER TABLE dbo.[API_Request_Environments] ADD CONSTRAINT [DF_W11_API_Request_Environments_CreatedAt] DEFAULT (getdate()) FOR [CreatedAt];');
IF EXISTS(SELECT 1 FROM sys.default_constraints d JOIN sys.columns c ON c.object_id=d.parent_object_id AND c.column_id=d.parent_column_id
 WHERE d.parent_object_id=OBJECT_ID(N'dbo.API_Request_Environments') AND c.name=N'UpdatedAt' AND
 LOWER(REPLACE(REPLACE(REPLACE(REPLACE(REPLACE(d.definition,N'(',N''),N')',N''),N' ',N''),CHAR(13),N''),CHAR(10),N''))<>N'getdate')
 THROW 51055,'API Tester incompatible default: API_Request_Environments.UpdatedAt',1;
IF NOT EXISTS(SELECT 1 FROM sys.default_constraints d JOIN sys.columns c ON c.object_id=d.parent_object_id AND c.column_id=d.parent_column_id WHERE d.parent_object_id=OBJECT_ID(N'dbo.API_Request_Environments') AND c.name=N'UpdatedAt')
 EXEC(N'ALTER TABLE dbo.[API_Request_Environments] ADD CONSTRAINT [DF_W11_API_Request_Environments_UpdatedAt] DEFAULT (getdate()) FOR [UpdatedAt];');
IF EXISTS(SELECT 1 FROM sys.default_constraints d JOIN sys.columns c ON c.object_id=d.parent_object_id AND c.column_id=d.parent_column_id
 WHERE d.parent_object_id=OBJECT_ID(N'dbo.API_Request_Environments') AND c.name=N'IsDeleted' AND
 LOWER(REPLACE(REPLACE(REPLACE(REPLACE(REPLACE(d.definition,N'(',N''),N')',N''),N' ',N''),CHAR(13),N''),CHAR(10),N''))<>N'0')
 THROW 51055,'API Tester incompatible default: API_Request_Environments.IsDeleted',1;
IF NOT EXISTS(SELECT 1 FROM sys.default_constraints d JOIN sys.columns c ON c.object_id=d.parent_object_id AND c.column_id=d.parent_column_id WHERE d.parent_object_id=OBJECT_ID(N'dbo.API_Request_Environments') AND c.name=N'IsDeleted')
 EXEC(N'ALTER TABLE dbo.[API_Request_Environments] ADD CONSTRAINT [DF_W11_API_Request_Environments_IsDeleted] DEFAULT ((0)) FOR [IsDeleted];');
IF EXISTS(SELECT 1 FROM sys.default_constraints d JOIN sys.columns c ON c.object_id=d.parent_object_id AND c.column_id=d.parent_column_id
 WHERE d.parent_object_id=OBJECT_ID(N'dbo.API_Request_Executions') AND c.name=N'IsDeleted' AND
 LOWER(REPLACE(REPLACE(REPLACE(REPLACE(REPLACE(d.definition,N'(',N''),N')',N''),N' ',N''),CHAR(13),N''),CHAR(10),N''))<>N'0')
 THROW 51055,'API Tester incompatible default: API_Request_Executions.IsDeleted',1;
IF NOT EXISTS(SELECT 1 FROM sys.default_constraints d JOIN sys.columns c ON c.object_id=d.parent_object_id AND c.column_id=d.parent_column_id WHERE d.parent_object_id=OBJECT_ID(N'dbo.API_Request_Executions') AND c.name=N'IsDeleted')
 EXEC(N'ALTER TABLE dbo.[API_Request_Executions] ADD CONSTRAINT [DF_W11_API_Request_Executions_IsDeleted] DEFAULT ((0)) FOR [IsDeleted];');
IF EXISTS(SELECT 1 FROM sys.default_constraints d JOIN sys.columns c ON c.object_id=d.parent_object_id AND c.column_id=d.parent_column_id
 WHERE d.parent_object_id=OBJECT_ID(N'dbo.API_Request_Templates') AND c.name=N'IsDeleted' AND
 LOWER(REPLACE(REPLACE(REPLACE(REPLACE(REPLACE(d.definition,N'(',N''),N')',N''),N' ',N''),CHAR(13),N''),CHAR(10),N''))<>N'0')
 THROW 51055,'API Tester incompatible default: API_Request_Templates.IsDeleted',1;
IF NOT EXISTS(SELECT 1 FROM sys.default_constraints d JOIN sys.columns c ON c.object_id=d.parent_object_id AND c.column_id=d.parent_column_id WHERE d.parent_object_id=OBJECT_ID(N'dbo.API_Request_Templates') AND c.name=N'IsDeleted')
 EXEC(N'ALTER TABLE dbo.[API_Request_Templates] ADD CONSTRAINT [DF_W11_API_Request_Templates_IsDeleted] DEFAULT ((0)) FOR [IsDeleted];');
IF EXISTS(SELECT 1 FROM sys.foreign_keys f JOIN sys.foreign_key_columns fc ON fc.constraint_object_id=f.object_id JOIN sys.columns c ON c.object_id=fc.parent_object_id AND c.column_id=fc.parent_column_id
 WHERE f.parent_object_id=OBJECT_ID(N'dbo.API_Collections') AND c.name=N'CreatedBy' AND
 (f.is_disabled=1 OR f.is_not_trusted=1 OR f.is_not_for_replication=1 OR f.delete_referential_action<>0 OR f.update_referential_action<>0 OR
 fc.referenced_object_id<>OBJECT_ID(N'dbo.Users') OR COL_NAME(fc.referenced_object_id,fc.referenced_column_id)<>N'ID' OR
 (SELECT COUNT(*) FROM sys.foreign_key_columns x WHERE x.constraint_object_id=f.object_id)<>1))
 THROW 51055,'API Tester incompatible foreign key: API_Collections.CreatedBy',1;
IF NOT EXISTS(SELECT 1 FROM sys.foreign_key_columns fc WHERE fc.parent_object_id=OBJECT_ID(N'dbo.API_Collections') AND COL_NAME(fc.parent_object_id,fc.parent_column_id)=N'CreatedBy')
 EXEC(N'ALTER TABLE dbo.[API_Collections] WITH CHECK ADD CONSTRAINT [FK_W11_API_Collections_CreatedBy] FOREIGN KEY ([CreatedBy]) REFERENCES dbo.[Users]([ID]);');
IF EXISTS(SELECT 1 FROM sys.foreign_keys f JOIN sys.foreign_key_columns fc ON fc.constraint_object_id=f.object_id JOIN sys.columns c ON c.object_id=fc.parent_object_id AND c.column_id=fc.parent_column_id
 WHERE f.parent_object_id=OBJECT_ID(N'dbo.API_Collections') AND c.name=N'ProductId' AND
 (f.is_disabled=1 OR f.is_not_trusted=1 OR f.is_not_for_replication=1 OR f.delete_referential_action<>0 OR f.update_referential_action<>0 OR
 fc.referenced_object_id<>OBJECT_ID(N'dbo.Products') OR COL_NAME(fc.referenced_object_id,fc.referenced_column_id)<>N'ID' OR
 (SELECT COUNT(*) FROM sys.foreign_key_columns x WHERE x.constraint_object_id=f.object_id)<>1))
 THROW 51055,'API Tester incompatible foreign key: API_Collections.ProductId',1;
IF NOT EXISTS(SELECT 1 FROM sys.foreign_key_columns fc WHERE fc.parent_object_id=OBJECT_ID(N'dbo.API_Collections') AND COL_NAME(fc.parent_object_id,fc.parent_column_id)=N'ProductId')
 EXEC(N'ALTER TABLE dbo.[API_Collections] WITH CHECK ADD CONSTRAINT [FK_W11_API_Collections_ProductId] FOREIGN KEY ([ProductId]) REFERENCES dbo.[Products]([ID]);');
IF EXISTS(SELECT 1 FROM sys.foreign_keys f JOIN sys.foreign_key_columns fc ON fc.constraint_object_id=f.object_id JOIN sys.columns c ON c.object_id=fc.parent_object_id AND c.column_id=fc.parent_column_id
 WHERE f.parent_object_id=OBJECT_ID(N'dbo.API_Collections') AND c.name=N'ParentCollectionId' AND
 (f.is_disabled=1 OR f.is_not_trusted=1 OR f.is_not_for_replication=1 OR f.delete_referential_action<>0 OR f.update_referential_action<>0 OR
 fc.referenced_object_id<>OBJECT_ID(N'dbo.API_Collections') OR COL_NAME(fc.referenced_object_id,fc.referenced_column_id)<>N'Id' OR
 (SELECT COUNT(*) FROM sys.foreign_key_columns x WHERE x.constraint_object_id=f.object_id)<>1))
 THROW 51055,'API Tester incompatible foreign key: API_Collections.ParentCollectionId',1;
IF NOT EXISTS(SELECT 1 FROM sys.foreign_key_columns fc WHERE fc.parent_object_id=OBJECT_ID(N'dbo.API_Collections') AND COL_NAME(fc.parent_object_id,fc.parent_column_id)=N'ParentCollectionId')
 EXEC(N'ALTER TABLE dbo.[API_Collections] WITH CHECK ADD CONSTRAINT [FK_W11_API_Collections_ParentCollectionId] FOREIGN KEY ([ParentCollectionId]) REFERENCES dbo.[API_Collections]([Id]);');
IF EXISTS(SELECT 1 FROM sys.foreign_keys f JOIN sys.foreign_key_columns fc ON fc.constraint_object_id=f.object_id JOIN sys.columns c ON c.object_id=fc.parent_object_id AND c.column_id=fc.parent_column_id
 WHERE f.parent_object_id=OBJECT_ID(N'dbo.API_Request_Environment_Variables') AND c.name=N'EnvironmentId' AND
 (f.is_disabled=1 OR f.is_not_trusted=1 OR f.is_not_for_replication=1 OR f.delete_referential_action<>0 OR f.update_referential_action<>0 OR
 fc.referenced_object_id<>OBJECT_ID(N'dbo.API_Request_Environments') OR COL_NAME(fc.referenced_object_id,fc.referenced_column_id)<>N'Id' OR
 (SELECT COUNT(*) FROM sys.foreign_key_columns x WHERE x.constraint_object_id=f.object_id)<>1))
 THROW 51055,'API Tester incompatible foreign key: API_Request_Environment_Variables.EnvironmentId',1;
IF NOT EXISTS(SELECT 1 FROM sys.foreign_key_columns fc WHERE fc.parent_object_id=OBJECT_ID(N'dbo.API_Request_Environment_Variables') AND COL_NAME(fc.parent_object_id,fc.parent_column_id)=N'EnvironmentId')
 EXEC(N'ALTER TABLE dbo.[API_Request_Environment_Variables] WITH CHECK ADD CONSTRAINT [FK_W11_API_Request_Environment_Variables_EnvironmentId] FOREIGN KEY ([EnvironmentId]) REFERENCES dbo.[API_Request_Environments]([Id]);');
IF EXISTS(SELECT 1 FROM sys.foreign_keys f JOIN sys.foreign_key_columns fc ON fc.constraint_object_id=f.object_id JOIN sys.columns c ON c.object_id=fc.parent_object_id AND c.column_id=fc.parent_column_id
 WHERE f.parent_object_id=OBJECT_ID(N'dbo.API_Request_Executions') AND c.name=N'TemplateId' AND
 (f.is_disabled=1 OR f.is_not_trusted=1 OR f.is_not_for_replication=1 OR f.delete_referential_action<>0 OR f.update_referential_action<>0 OR
 fc.referenced_object_id<>OBJECT_ID(N'dbo.API_Request_Templates') OR COL_NAME(fc.referenced_object_id,fc.referenced_column_id)<>N'Id' OR
 (SELECT COUNT(*) FROM sys.foreign_key_columns x WHERE x.constraint_object_id=f.object_id)<>1))
 THROW 51055,'API Tester incompatible foreign key: API_Request_Executions.TemplateId',1;
IF NOT EXISTS(SELECT 1 FROM sys.foreign_key_columns fc WHERE fc.parent_object_id=OBJECT_ID(N'dbo.API_Request_Executions') AND COL_NAME(fc.parent_object_id,fc.parent_column_id)=N'TemplateId')
 EXEC(N'ALTER TABLE dbo.[API_Request_Executions] WITH CHECK ADD CONSTRAINT [FK_W11_API_Request_Executions_TemplateId] FOREIGN KEY ([TemplateId]) REFERENCES dbo.[API_Request_Templates]([Id]);');
IF EXISTS(SELECT 1 FROM sys.foreign_keys f JOIN sys.foreign_key_columns fc ON fc.constraint_object_id=f.object_id JOIN sys.columns c ON c.object_id=fc.parent_object_id AND c.column_id=fc.parent_column_id
 WHERE f.parent_object_id=OBJECT_ID(N'dbo.API_Request_Templates') AND c.name=N'CollectionId' AND
 (f.is_disabled=1 OR f.is_not_trusted=1 OR f.is_not_for_replication=1 OR f.delete_referential_action<>0 OR f.update_referential_action<>0 OR
 fc.referenced_object_id<>OBJECT_ID(N'dbo.API_Collections') OR COL_NAME(fc.referenced_object_id,fc.referenced_column_id)<>N'Id' OR
 (SELECT COUNT(*) FROM sys.foreign_key_columns x WHERE x.constraint_object_id=f.object_id)<>1))
 THROW 51055,'API Tester incompatible foreign key: API_Request_Templates.CollectionId',1;
IF NOT EXISTS(SELECT 1 FROM sys.foreign_key_columns fc WHERE fc.parent_object_id=OBJECT_ID(N'dbo.API_Request_Templates') AND COL_NAME(fc.parent_object_id,fc.parent_column_id)=N'CollectionId')
 EXEC(N'ALTER TABLE dbo.[API_Request_Templates] WITH CHECK ADD CONSTRAINT [FK_W11_API_Request_Templates_CollectionId] FOREIGN KEY ([CollectionId]) REFERENCES dbo.[API_Collections]([Id]);');
IF EXISTS(SELECT 1 FROM sys.foreign_keys f JOIN sys.foreign_key_columns fc ON fc.constraint_object_id=f.object_id JOIN sys.columns c ON c.object_id=fc.parent_object_id AND c.column_id=fc.parent_column_id
 WHERE f.parent_object_id=OBJECT_ID(N'dbo.API_Request_Environments') AND c.name=N'ProductId' AND
 (f.is_disabled=1 OR f.is_not_trusted=1 OR f.is_not_for_replication=1 OR f.delete_referential_action<>0 OR f.update_referential_action<>0 OR
 fc.referenced_object_id<>OBJECT_ID(N'dbo.Products') OR COL_NAME(fc.referenced_object_id,fc.referenced_column_id)<>N'ID' OR
 (SELECT COUNT(*) FROM sys.foreign_key_columns x WHERE x.constraint_object_id=f.object_id)<>1))
 THROW 51055,'API Tester incompatible foreign key: API_Request_Environments.ProductId',1;
IF NOT EXISTS(SELECT 1 FROM sys.foreign_key_columns fc WHERE fc.parent_object_id=OBJECT_ID(N'dbo.API_Request_Environments') AND COL_NAME(fc.parent_object_id,fc.parent_column_id)=N'ProductId')
 EXEC(N'ALTER TABLE dbo.[API_Request_Environments] WITH CHECK ADD CONSTRAINT [FK_W11_API_Request_Environments_ProductId] FOREIGN KEY ([ProductId]) REFERENCES dbo.[Products]([ID]);');
IF EXISTS(SELECT 1 FROM sys.foreign_keys f JOIN sys.foreign_key_columns fc ON fc.constraint_object_id=f.object_id JOIN sys.columns c ON c.object_id=fc.parent_object_id AND c.column_id=fc.parent_column_id
 WHERE f.parent_object_id=OBJECT_ID(N'dbo.API_Request_Environments') AND c.name=N'CreatedBy' AND
 (f.is_disabled=1 OR f.is_not_trusted=1 OR f.is_not_for_replication=1 OR f.delete_referential_action<>0 OR f.update_referential_action<>0 OR
 fc.referenced_object_id<>OBJECT_ID(N'dbo.Users') OR COL_NAME(fc.referenced_object_id,fc.referenced_column_id)<>N'ID' OR
 (SELECT COUNT(*) FROM sys.foreign_key_columns x WHERE x.constraint_object_id=f.object_id)<>1))
 THROW 51055,'API Tester incompatible foreign key: API_Request_Environments.CreatedBy',1;
IF NOT EXISTS(SELECT 1 FROM sys.foreign_key_columns fc WHERE fc.parent_object_id=OBJECT_ID(N'dbo.API_Request_Environments') AND COL_NAME(fc.parent_object_id,fc.parent_column_id)=N'CreatedBy')
 EXEC(N'ALTER TABLE dbo.[API_Request_Environments] WITH CHECK ADD CONSTRAINT [FK_W11_API_Request_Environments_CreatedBy] FOREIGN KEY ([CreatedBy]) REFERENCES dbo.[Users]([ID]);');
IF EXISTS(SELECT 1 FROM sys.foreign_keys f JOIN sys.foreign_key_columns fc ON fc.constraint_object_id=f.object_id JOIN sys.columns c ON c.object_id=fc.parent_object_id AND c.column_id=fc.parent_column_id
 WHERE f.parent_object_id=OBJECT_ID(N'dbo.API_Request_Environment_Variables') AND c.name=N'ProductId' AND
 (f.is_disabled=1 OR f.is_not_trusted=1 OR f.is_not_for_replication=1 OR f.delete_referential_action<>0 OR f.update_referential_action<>0 OR
 fc.referenced_object_id<>OBJECT_ID(N'dbo.Products') OR COL_NAME(fc.referenced_object_id,fc.referenced_column_id)<>N'ID' OR
 (SELECT COUNT(*) FROM sys.foreign_key_columns x WHERE x.constraint_object_id=f.object_id)<>1))
 THROW 51055,'API Tester incompatible foreign key: API_Request_Environment_Variables.ProductId',1;
IF NOT EXISTS(SELECT 1 FROM sys.foreign_key_columns fc WHERE fc.parent_object_id=OBJECT_ID(N'dbo.API_Request_Environment_Variables') AND COL_NAME(fc.parent_object_id,fc.parent_column_id)=N'ProductId')
 EXEC(N'ALTER TABLE dbo.[API_Request_Environment_Variables] WITH CHECK ADD CONSTRAINT [FK_W11_API_Request_Environment_Variables_ProductId] FOREIGN KEY ([ProductId]) REFERENCES dbo.[Products]([ID]);');
IF EXISTS(SELECT 1 FROM sys.foreign_keys f JOIN sys.foreign_key_columns fc ON fc.constraint_object_id=f.object_id JOIN sys.columns c ON c.object_id=fc.parent_object_id AND c.column_id=fc.parent_column_id
 WHERE f.parent_object_id=OBJECT_ID(N'dbo.API_Request_Environment_Variables') AND c.name=N'CreatedBy' AND
 (f.is_disabled=1 OR f.is_not_trusted=1 OR f.is_not_for_replication=1 OR f.delete_referential_action<>0 OR f.update_referential_action<>0 OR
 fc.referenced_object_id<>OBJECT_ID(N'dbo.Users') OR COL_NAME(fc.referenced_object_id,fc.referenced_column_id)<>N'ID' OR
 (SELECT COUNT(*) FROM sys.foreign_key_columns x WHERE x.constraint_object_id=f.object_id)<>1))
 THROW 51055,'API Tester incompatible foreign key: API_Request_Environment_Variables.CreatedBy',1;
IF NOT EXISTS(SELECT 1 FROM sys.foreign_key_columns fc WHERE fc.parent_object_id=OBJECT_ID(N'dbo.API_Request_Environment_Variables') AND COL_NAME(fc.parent_object_id,fc.parent_column_id)=N'CreatedBy')
 EXEC(N'ALTER TABLE dbo.[API_Request_Environment_Variables] WITH CHECK ADD CONSTRAINT [FK_W11_API_Request_Environment_Variables_CreatedBy] FOREIGN KEY ([CreatedBy]) REFERENCES dbo.[Users]([ID]);');
IF EXISTS(SELECT 1 FROM sys.foreign_keys f JOIN sys.foreign_key_columns fc ON fc.constraint_object_id=f.object_id JOIN sys.columns c ON c.object_id=fc.parent_object_id AND c.column_id=fc.parent_column_id
 WHERE f.parent_object_id=OBJECT_ID(N'dbo.API_Request_Templates') AND c.name=N'ProductId' AND
 (f.is_disabled=1 OR f.is_not_trusted=1 OR f.is_not_for_replication=1 OR f.delete_referential_action<>0 OR f.update_referential_action<>0 OR
 fc.referenced_object_id<>OBJECT_ID(N'dbo.Products') OR COL_NAME(fc.referenced_object_id,fc.referenced_column_id)<>N'ID' OR
 (SELECT COUNT(*) FROM sys.foreign_key_columns x WHERE x.constraint_object_id=f.object_id)<>1))
 THROW 51055,'API Tester incompatible foreign key: API_Request_Templates.ProductId',1;
IF NOT EXISTS(SELECT 1 FROM sys.foreign_key_columns fc WHERE fc.parent_object_id=OBJECT_ID(N'dbo.API_Request_Templates') AND COL_NAME(fc.parent_object_id,fc.parent_column_id)=N'ProductId')
 EXEC(N'ALTER TABLE dbo.[API_Request_Templates] WITH CHECK ADD CONSTRAINT [FK_W11_API_Request_Templates_ProductId] FOREIGN KEY ([ProductId]) REFERENCES dbo.[Products]([ID]);');
IF EXISTS(SELECT 1 FROM sys.foreign_keys f JOIN sys.foreign_key_columns fc ON fc.constraint_object_id=f.object_id JOIN sys.columns c ON c.object_id=fc.parent_object_id AND c.column_id=fc.parent_column_id
 WHERE f.parent_object_id=OBJECT_ID(N'dbo.API_Request_Templates') AND c.name=N'CreatedBy' AND
 (f.is_disabled=1 OR f.is_not_trusted=1 OR f.is_not_for_replication=1 OR f.delete_referential_action<>0 OR f.update_referential_action<>0 OR
 fc.referenced_object_id<>OBJECT_ID(N'dbo.Users') OR COL_NAME(fc.referenced_object_id,fc.referenced_column_id)<>N'ID' OR
 (SELECT COUNT(*) FROM sys.foreign_key_columns x WHERE x.constraint_object_id=f.object_id)<>1))
 THROW 51055,'API Tester incompatible foreign key: API_Request_Templates.CreatedBy',1;
IF NOT EXISTS(SELECT 1 FROM sys.foreign_key_columns fc WHERE fc.parent_object_id=OBJECT_ID(N'dbo.API_Request_Templates') AND COL_NAME(fc.parent_object_id,fc.parent_column_id)=N'CreatedBy')
 EXEC(N'ALTER TABLE dbo.[API_Request_Templates] WITH CHECK ADD CONSTRAINT [FK_W11_API_Request_Templates_CreatedBy] FOREIGN KEY ([CreatedBy]) REFERENCES dbo.[Users]([ID]);');
IF EXISTS(SELECT 1 FROM sys.foreign_keys f JOIN sys.foreign_key_columns fc ON fc.constraint_object_id=f.object_id JOIN sys.columns c ON c.object_id=fc.parent_object_id AND c.column_id=fc.parent_column_id
 WHERE f.parent_object_id=OBJECT_ID(N'dbo.API_Request_Executions') AND c.name=N'ProductId' AND
 (f.is_disabled=1 OR f.is_not_trusted=1 OR f.is_not_for_replication=1 OR f.delete_referential_action<>0 OR f.update_referential_action<>0 OR
 fc.referenced_object_id<>OBJECT_ID(N'dbo.Products') OR COL_NAME(fc.referenced_object_id,fc.referenced_column_id)<>N'ID' OR
 (SELECT COUNT(*) FROM sys.foreign_key_columns x WHERE x.constraint_object_id=f.object_id)<>1))
 THROW 51055,'API Tester incompatible foreign key: API_Request_Executions.ProductId',1;
IF NOT EXISTS(SELECT 1 FROM sys.foreign_key_columns fc WHERE fc.parent_object_id=OBJECT_ID(N'dbo.API_Request_Executions') AND COL_NAME(fc.parent_object_id,fc.parent_column_id)=N'ProductId')
 EXEC(N'ALTER TABLE dbo.[API_Request_Executions] WITH CHECK ADD CONSTRAINT [FK_W11_API_Request_Executions_ProductId] FOREIGN KEY ([ProductId]) REFERENCES dbo.[Products]([ID]);');
IF EXISTS(SELECT 1 FROM sys.foreign_keys f JOIN sys.foreign_key_columns fc ON fc.constraint_object_id=f.object_id JOIN sys.columns c ON c.object_id=fc.parent_object_id AND c.column_id=fc.parent_column_id
 WHERE f.parent_object_id=OBJECT_ID(N'dbo.API_Request_Executions') AND c.name=N'ExecutedBy' AND
 (f.is_disabled=1 OR f.is_not_trusted=1 OR f.is_not_for_replication=1 OR f.delete_referential_action<>0 OR f.update_referential_action<>0 OR
 fc.referenced_object_id<>OBJECT_ID(N'dbo.Users') OR COL_NAME(fc.referenced_object_id,fc.referenced_column_id)<>N'ID' OR
 (SELECT COUNT(*) FROM sys.foreign_key_columns x WHERE x.constraint_object_id=f.object_id)<>1))
 THROW 51055,'API Tester incompatible foreign key: API_Request_Executions.ExecutedBy',1;
IF NOT EXISTS(SELECT 1 FROM sys.foreign_key_columns fc WHERE fc.parent_object_id=OBJECT_ID(N'dbo.API_Request_Executions') AND COL_NAME(fc.parent_object_id,fc.parent_column_id)=N'ExecutedBy')
 EXEC(N'ALTER TABLE dbo.[API_Request_Executions] WITH CHECK ADD CONSTRAINT [FK_W11_API_Request_Executions_ExecutedBy] FOREIGN KEY ([ExecutedBy]) REFERENCES dbo.[Users]([ID]);');
IF EXISTS(SELECT 1 FROM sys.indexes i WHERE i.object_id=OBJECT_ID(N'dbo.API_Collections') AND i.name=N'IX_API_Collections_ProductId' AND (i.type<>2 OR i.is_disabled=1 OR i.has_filter=1 OR (SELECT STRING_AGG(CONVERT(nvarchar(max),c.name+N':'+CONVERT(nvarchar(1),ic.is_descending_key)),N',') WITHIN GROUP(ORDER BY ic.key_ordinal) FROM sys.index_columns ic JOIN sys.columns c ON c.object_id=ic.object_id AND c.column_id=ic.column_id WHERE ic.object_id=i.object_id AND ic.index_id=i.index_id AND ic.key_ordinal>0)<>N'ProductId:0'))
 THROW 51055,'API Tester incompatible index: IX_API_Collections_ProductId',1;
IF NOT EXISTS(SELECT 1 FROM sys.indexes i WHERE i.object_id=OBJECT_ID(N'dbo.API_Collections') AND i.type=2 AND i.is_disabled=0 AND i.has_filter=0 AND (SELECT STRING_AGG(CONVERT(nvarchar(max),c.name+N':'+CONVERT(nvarchar(1),ic.is_descending_key)),N',') WITHIN GROUP(ORDER BY ic.key_ordinal) FROM sys.index_columns ic JOIN sys.columns c ON c.object_id=ic.object_id AND c.column_id=ic.column_id WHERE ic.object_id=i.object_id AND ic.index_id=i.index_id AND ic.key_ordinal>0)=N'ProductId:0')
 EXEC(N'CREATE NONCLUSTERED INDEX [IX_API_Collections_ProductId] ON dbo.[API_Collections] ([ProductId] ASC);');
IF EXISTS(SELECT 1 FROM sys.indexes i WHERE i.object_id=OBJECT_ID(N'dbo.API_Request_Environment_Variables') AND i.name=N'IX_API_Request_Environment_Variables_EnvironmentId_IsDeleted' AND (i.type<>2 OR i.is_disabled=1 OR i.has_filter=1 OR (SELECT STRING_AGG(CONVERT(nvarchar(max),c.name+N':'+CONVERT(nvarchar(1),ic.is_descending_key)),N',') WITHIN GROUP(ORDER BY ic.key_ordinal) FROM sys.index_columns ic JOIN sys.columns c ON c.object_id=ic.object_id AND c.column_id=ic.column_id WHERE ic.object_id=i.object_id AND ic.index_id=i.index_id AND ic.key_ordinal>0)<>N'EnvironmentId:0,IsDeleted:0'))
 THROW 51055,'API Tester incompatible index: IX_API_Request_Environment_Variables_EnvironmentId_IsDeleted',1;
IF NOT EXISTS(SELECT 1 FROM sys.indexes i WHERE i.object_id=OBJECT_ID(N'dbo.API_Request_Environment_Variables') AND i.type=2 AND i.is_disabled=0 AND i.has_filter=0 AND (SELECT STRING_AGG(CONVERT(nvarchar(max),c.name+N':'+CONVERT(nvarchar(1),ic.is_descending_key)),N',') WITHIN GROUP(ORDER BY ic.key_ordinal) FROM sys.index_columns ic JOIN sys.columns c ON c.object_id=ic.object_id AND c.column_id=ic.column_id WHERE ic.object_id=i.object_id AND ic.index_id=i.index_id AND ic.key_ordinal>0)=N'EnvironmentId:0,IsDeleted:0')
 EXEC(N'CREATE NONCLUSTERED INDEX [IX_API_Request_Environment_Variables_EnvironmentId_IsDeleted] ON dbo.[API_Request_Environment_Variables] ([EnvironmentId] ASC,[IsDeleted] ASC);');
IF EXISTS(SELECT 1 FROM sys.indexes i WHERE i.object_id=OBJECT_ID(N'dbo.API_Request_Environments') AND i.name=N'IX_API_Request_Environments_ProductId_IsDeleted' AND (i.type<>2 OR i.is_disabled=1 OR i.has_filter=1 OR (SELECT STRING_AGG(CONVERT(nvarchar(max),c.name+N':'+CONVERT(nvarchar(1),ic.is_descending_key)),N',') WITHIN GROUP(ORDER BY ic.key_ordinal) FROM sys.index_columns ic JOIN sys.columns c ON c.object_id=ic.object_id AND c.column_id=ic.column_id WHERE ic.object_id=i.object_id AND ic.index_id=i.index_id AND ic.key_ordinal>0)<>N'ProductId:0,IsDeleted:0,IsDefault:0'))
 THROW 51055,'API Tester incompatible index: IX_API_Request_Environments_ProductId_IsDeleted',1;
IF NOT EXISTS(SELECT 1 FROM sys.indexes i WHERE i.object_id=OBJECT_ID(N'dbo.API_Request_Environments') AND i.type=2 AND i.is_disabled=0 AND i.has_filter=0 AND (SELECT STRING_AGG(CONVERT(nvarchar(max),c.name+N':'+CONVERT(nvarchar(1),ic.is_descending_key)),N',') WITHIN GROUP(ORDER BY ic.key_ordinal) FROM sys.index_columns ic JOIN sys.columns c ON c.object_id=ic.object_id AND c.column_id=ic.column_id WHERE ic.object_id=i.object_id AND ic.index_id=i.index_id AND ic.key_ordinal>0)=N'ProductId:0,IsDeleted:0,IsDefault:0')
 EXEC(N'CREATE NONCLUSTERED INDEX [IX_API_Request_Environments_ProductId_IsDeleted] ON dbo.[API_Request_Environments] ([ProductId] ASC,[IsDeleted] ASC,[IsDefault] ASC);');
IF EXISTS(SELECT 1 FROM sys.indexes i WHERE i.object_id=OBJECT_ID(N'dbo.API_Request_Executions') AND i.name=N'IX_API_Request_Executions_CreatedAt' AND (i.type<>2 OR i.is_disabled=1 OR i.has_filter=1 OR (SELECT STRING_AGG(CONVERT(nvarchar(max),c.name+N':'+CONVERT(nvarchar(1),ic.is_descending_key)),N',') WITHIN GROUP(ORDER BY ic.key_ordinal) FROM sys.index_columns ic JOIN sys.columns c ON c.object_id=ic.object_id AND c.column_id=ic.column_id WHERE ic.object_id=i.object_id AND ic.index_id=i.index_id AND ic.key_ordinal>0)<>N'CreatedAt:0'))
 THROW 51055,'API Tester incompatible index: IX_API_Request_Executions_CreatedAt',1;
IF NOT EXISTS(SELECT 1 FROM sys.indexes i WHERE i.object_id=OBJECT_ID(N'dbo.API_Request_Executions') AND i.type=2 AND i.is_disabled=0 AND i.has_filter=0 AND (SELECT STRING_AGG(CONVERT(nvarchar(max),c.name+N':'+CONVERT(nvarchar(1),ic.is_descending_key)),N',') WITHIN GROUP(ORDER BY ic.key_ordinal) FROM sys.index_columns ic JOIN sys.columns c ON c.object_id=ic.object_id AND c.column_id=ic.column_id WHERE ic.object_id=i.object_id AND ic.index_id=i.index_id AND ic.key_ordinal>0)=N'CreatedAt:0')
 EXEC(N'CREATE NONCLUSTERED INDEX [IX_API_Request_Executions_CreatedAt] ON dbo.[API_Request_Executions] ([CreatedAt] ASC);');
IF EXISTS(SELECT 1 FROM sys.indexes i WHERE i.object_id=OBJECT_ID(N'dbo.API_Request_Executions') AND i.name=N'IX_API_Request_Executions_ProductId' AND (i.type<>2 OR i.is_disabled=1 OR i.has_filter=1 OR (SELECT STRING_AGG(CONVERT(nvarchar(max),c.name+N':'+CONVERT(nvarchar(1),ic.is_descending_key)),N',') WITHIN GROUP(ORDER BY ic.key_ordinal) FROM sys.index_columns ic JOIN sys.columns c ON c.object_id=ic.object_id AND c.column_id=ic.column_id WHERE ic.object_id=i.object_id AND ic.index_id=i.index_id AND ic.key_ordinal>0)<>N'ProductId:0'))
 THROW 51055,'API Tester incompatible index: IX_API_Request_Executions_ProductId',1;
IF NOT EXISTS(SELECT 1 FROM sys.indexes i WHERE i.object_id=OBJECT_ID(N'dbo.API_Request_Executions') AND i.type=2 AND i.is_disabled=0 AND i.has_filter=0 AND (SELECT STRING_AGG(CONVERT(nvarchar(max),c.name+N':'+CONVERT(nvarchar(1),ic.is_descending_key)),N',') WITHIN GROUP(ORDER BY ic.key_ordinal) FROM sys.index_columns ic JOIN sys.columns c ON c.object_id=ic.object_id AND c.column_id=ic.column_id WHERE ic.object_id=i.object_id AND ic.index_id=i.index_id AND ic.key_ordinal>0)=N'ProductId:0')
 EXEC(N'CREATE NONCLUSTERED INDEX [IX_API_Request_Executions_ProductId] ON dbo.[API_Request_Executions] ([ProductId] ASC);');
IF EXISTS(SELECT 1 FROM sys.indexes i WHERE i.object_id=OBJECT_ID(N'dbo.API_Request_Executions') AND i.name=N'IX_API_Request_Executions_TemplateId' AND (i.type<>2 OR i.is_disabled=1 OR i.has_filter=1 OR (SELECT STRING_AGG(CONVERT(nvarchar(max),c.name+N':'+CONVERT(nvarchar(1),ic.is_descending_key)),N',') WITHIN GROUP(ORDER BY ic.key_ordinal) FROM sys.index_columns ic JOIN sys.columns c ON c.object_id=ic.object_id AND c.column_id=ic.column_id WHERE ic.object_id=i.object_id AND ic.index_id=i.index_id AND ic.key_ordinal>0)<>N'TemplateId:0'))
 THROW 51055,'API Tester incompatible index: IX_API_Request_Executions_TemplateId',1;
IF NOT EXISTS(SELECT 1 FROM sys.indexes i WHERE i.object_id=OBJECT_ID(N'dbo.API_Request_Executions') AND i.type=2 AND i.is_disabled=0 AND i.has_filter=0 AND (SELECT STRING_AGG(CONVERT(nvarchar(max),c.name+N':'+CONVERT(nvarchar(1),ic.is_descending_key)),N',') WITHIN GROUP(ORDER BY ic.key_ordinal) FROM sys.index_columns ic JOIN sys.columns c ON c.object_id=ic.object_id AND c.column_id=ic.column_id WHERE ic.object_id=i.object_id AND ic.index_id=i.index_id AND ic.key_ordinal>0)=N'TemplateId:0')
 EXEC(N'CREATE NONCLUSTERED INDEX [IX_API_Request_Executions_TemplateId] ON dbo.[API_Request_Executions] ([TemplateId] ASC);');
IF EXISTS(SELECT 1 FROM sys.indexes i WHERE i.object_id=OBJECT_ID(N'dbo.API_Request_Templates') AND i.name=N'IX_API_Request_Templates_CollectionId' AND (i.type<>2 OR i.is_disabled=1 OR i.has_filter=1 OR (SELECT STRING_AGG(CONVERT(nvarchar(max),c.name+N':'+CONVERT(nvarchar(1),ic.is_descending_key)),N',') WITHIN GROUP(ORDER BY ic.key_ordinal) FROM sys.index_columns ic JOIN sys.columns c ON c.object_id=ic.object_id AND c.column_id=ic.column_id WHERE ic.object_id=i.object_id AND ic.index_id=i.index_id AND ic.key_ordinal>0)<>N'CollectionId:0'))
 THROW 51055,'API Tester incompatible index: IX_API_Request_Templates_CollectionId',1;
IF NOT EXISTS(SELECT 1 FROM sys.indexes i WHERE i.object_id=OBJECT_ID(N'dbo.API_Request_Templates') AND i.type=2 AND i.is_disabled=0 AND i.has_filter=0 AND (SELECT STRING_AGG(CONVERT(nvarchar(max),c.name+N':'+CONVERT(nvarchar(1),ic.is_descending_key)),N',') WITHIN GROUP(ORDER BY ic.key_ordinal) FROM sys.index_columns ic JOIN sys.columns c ON c.object_id=ic.object_id AND c.column_id=ic.column_id WHERE ic.object_id=i.object_id AND ic.index_id=i.index_id AND ic.key_ordinal>0)=N'CollectionId:0')
 EXEC(N'CREATE NONCLUSTERED INDEX [IX_API_Request_Templates_CollectionId] ON dbo.[API_Request_Templates] ([CollectionId] ASC);');
IF EXISTS(SELECT 1 FROM sys.indexes i WHERE i.object_id=OBJECT_ID(N'dbo.API_Request_Templates') AND i.name=N'IX_API_Request_Templates_ProductId' AND (i.type<>2 OR i.is_disabled=1 OR i.has_filter=1 OR (SELECT STRING_AGG(CONVERT(nvarchar(max),c.name+N':'+CONVERT(nvarchar(1),ic.is_descending_key)),N',') WITHIN GROUP(ORDER BY ic.key_ordinal) FROM sys.index_columns ic JOIN sys.columns c ON c.object_id=ic.object_id AND c.column_id=ic.column_id WHERE ic.object_id=i.object_id AND ic.index_id=i.index_id AND ic.key_ordinal>0)<>N'ProductId:0'))
 THROW 51055,'API Tester incompatible index: IX_API_Request_Templates_ProductId',1;
IF NOT EXISTS(SELECT 1 FROM sys.indexes i WHERE i.object_id=OBJECT_ID(N'dbo.API_Request_Templates') AND i.type=2 AND i.is_disabled=0 AND i.has_filter=0 AND (SELECT STRING_AGG(CONVERT(nvarchar(max),c.name+N':'+CONVERT(nvarchar(1),ic.is_descending_key)),N',') WITHIN GROUP(ORDER BY ic.key_ordinal) FROM sys.index_columns ic JOIN sys.columns c ON c.object_id=ic.object_id AND c.column_id=ic.column_id WHERE ic.object_id=i.object_id AND ic.index_id=i.index_id AND ic.key_ordinal>0)=N'ProductId:0')
 EXEC(N'CREATE NONCLUSTERED INDEX [IX_API_Request_Templates_ProductId] ON dbo.[API_Request_Templates] ([ProductId] ASC);');
IF EXISTS(SELECT 1 FROM sys.indexes i WHERE i.object_id=OBJECT_ID(N'dbo.API_Request_Executions') AND i.name=N'IX_API_Request_Executions_Owner_History' AND (i.type<>2 OR i.is_disabled=1 OR i.has_filter=1 OR (SELECT STRING_AGG(CONVERT(nvarchar(max),c.name+N':'+CONVERT(nvarchar(1),ic.is_descending_key)),N',') WITHIN GROUP(ORDER BY ic.key_ordinal) FROM sys.index_columns ic JOIN sys.columns c ON c.object_id=ic.object_id AND c.column_id=ic.column_id WHERE ic.object_id=i.object_id AND ic.index_id=i.index_id AND ic.key_ordinal>0)<>N'ProductId:0,ExecutedBy:0,IsDeleted:0,CreatedAt:1,Id:1'))
 THROW 51055,'API Tester incompatible index: IX_API_Request_Executions_Owner_History',1;
IF NOT EXISTS(SELECT 1 FROM sys.indexes i WHERE i.object_id=OBJECT_ID(N'dbo.API_Request_Executions') AND i.type=2 AND i.is_disabled=0 AND i.has_filter=0 AND (SELECT STRING_AGG(CONVERT(nvarchar(max),c.name+N':'+CONVERT(nvarchar(1),ic.is_descending_key)),N',') WITHIN GROUP(ORDER BY ic.key_ordinal) FROM sys.index_columns ic JOIN sys.columns c ON c.object_id=ic.object_id AND c.column_id=ic.column_id WHERE ic.object_id=i.object_id AND ic.index_id=i.index_id AND ic.key_ordinal>0)=N'ProductId:0,ExecutedBy:0,IsDeleted:0,CreatedAt:1,Id:1')
 EXEC(N'CREATE NONCLUSTERED INDEX [IX_API_Request_Executions_Owner_History] ON dbo.[API_Request_Executions] ([ProductId] ASC,[ExecutedBy] ASC,[IsDeleted] ASC,[CreatedAt] DESC,[Id] DESC);');
IF (SELECT COUNT(*) FROM sys.foreign_keys WHERE parent_object_id IN (OBJECT_ID(N'dbo.API_Collections'),OBJECT_ID(N'dbo.API_Request_Environments'),OBJECT_ID(N'dbo.API_Request_Environment_Variables'),OBJECT_ID(N'dbo.API_Request_Templates'),OBJECT_ID(N'dbo.API_Request_Executions')))<>14
 THROW 51055,'API Tester table has foreign keys outside the reviewed contract.',1;
PRINT N'Canonical API Tester contract validated: five active repository tables; existing payload and grants preserved.';
