-- ProductRepository membership/role mutations already write this legacy field.
-- Preserve existing installations and data; align clean installs without rewriting history.
IF OBJECT_ID(N'dbo.Product_Users', N'U') IS NOT NULL
   AND COL_LENGTH(N'dbo.Product_Users', N'Updated_Date') IS NULL
BEGIN
    ALTER TABLE dbo.Product_Users ADD Updated_Date datetime2 NULL;
END;
