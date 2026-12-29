-- Personal dashboard layout of a user, per product and department category.
-- Until now only sql/UserDashboardLayouts_Persistence.sql created this table, and only in a database with a
-- fixed name. An existing table is left as it is.
-- Run only through DatabaseMigrator.
SET XACT_ABORT ON;
IF OBJECT_ID(N'dbo.User_Dashboard_Layouts', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.User_Dashboard_Layouts(
        ID int IDENTITY(1,1) NOT NULL CONSTRAINT PK_User_Dashboard_Layouts PRIMARY KEY,
        Product_ID int NOT NULL CONSTRAINT FK_User_Dashboard_Layouts_Product REFERENCES dbo.Products(ID),
        User_ID int NOT NULL CONSTRAINT FK_User_Dashboard_Layouts_User REFERENCES dbo.Users(ID),
        Department_Category_Code nvarchar(80) NOT NULL,
        Layout_Json nvarchar(max) NOT NULL CONSTRAINT CK_User_Dashboard_Layouts_Json CHECK(ISJSON(Layout_Json) = 1),
        Version int NOT NULL CONSTRAINT DF_User_Dashboard_Layouts_Version DEFAULT(1),
        Created_At datetime2(3) NOT NULL CONSTRAINT DF_User_Dashboard_Layouts_Created_At DEFAULT(SYSUTCDATETIME()),
        Updated_At datetime2(3) NOT NULL CONSTRAINT DF_User_Dashboard_Layouts_Updated_At DEFAULT(SYSUTCDATETIME())
    );
    CREATE UNIQUE INDEX UX_User_Dashboard_Layouts_User_Product_Category
        ON dbo.User_Dashboard_Layouts(Product_ID, User_ID, Department_Category_Code);
END
GO
