-- Additive runtime contract for UserProfileRepository and DepartmentRepository.
-- Run only through DatabaseMigrator after target review. Never rewrite historical checksums.
-- No role, primary-department or joined-date inference for existing memberships.
SET XACT_ABORT ON;
IF @@TRANCOUNT <> 1 THROW 51053, 'Runtime column migration requires the migrator transaction.', 1;
IF OBJECT_ID(N'dbo.User_Profiles',N'U') IS NULL OR OBJECT_ID(N'dbo.Department_Users',N'U') IS NULL
    THROW 51053, 'Required baseline tables are missing; review migration history.', 1;

IF COL_LENGTH('dbo.User_Profiles','Phone') IS NULL
    ALTER TABLE dbo.User_Profiles ADD Phone nvarchar(20) NULL;
IF COL_LENGTH('dbo.User_Profiles','Location') IS NULL
    ALTER TABLE dbo.User_Profiles ADD Location nvarchar(100) NULL;
IF COL_LENGTH('dbo.User_Profiles','Description') IS NULL
    ALTER TABLE dbo.User_Profiles ADD Description nvarchar(500) NULL;
IF COL_LENGTH('dbo.Department_Users','Role') IS NULL
    ALTER TABLE dbo.Department_Users ADD Role nvarchar(50) NULL;
IF COL_LENGTH('dbo.Department_Users','Joined_Date') IS NULL
    ALTER TABLE dbo.Department_Users ADD Joined_Date datetime2(7) NULL;
IF COL_LENGTH('dbo.Department_Users','Is_Primary') IS NULL
    ALTER TABLE dbo.Department_Users ADD Is_Primary bit NOT NULL
        CONSTRAINT DF_Department_Users_Is_Primary_Runtime DEFAULT(0) WITH VALUES;

-- Preserve compatible existing legacy columns, values, relationships and permissions.
-- Refuse incompatible shapes instead of destructive conversion or silently adopting them.
IF EXISTS (
    SELECT 1 FROM (VALUES
      (N'dbo.User_Profiles',N'Phone',20),(N'dbo.User_Profiles',N'Location',100),
      (N'dbo.User_Profiles',N'Description',500),(N'dbo.Department_Users',N'Role',50)
    ) expected(TableName,ColumnName,MinCharacters)
    JOIN sys.columns c ON c.object_id=OBJECT_ID(expected.TableName) AND c.name=expected.ColumnName
    WHERE c.system_type_id NOT IN (167,231) OR (c.max_length<>-1 AND
       c.max_length < expected.MinCharacters * CASE WHEN c.system_type_id=231 THEN 2 ELSE 1 END)
)
    THROW 51053, 'Existing runtime text column has an incompatible shape; explicit review required.', 1;
IF EXISTS (SELECT 1 FROM sys.columns WHERE object_id=OBJECT_ID(N'dbo.Department_Users') AND
    ((name=N'Is_Primary' AND system_type_id<>104) OR (name=N'Joined_Date' AND system_type_id NOT IN (61,42))))
    THROW 51053, 'Existing membership runtime column has an incompatible type; explicit review required.', 1;
-- No UPDATE, DELETE, indexes, new membership grants, completion backfill or UTC conversion.
