-- Preserve the request evidence available at acceptance time. Historical rows stay NULL.
SET XACT_ABORT ON;
GO
IF COL_LENGTH('dbo.UserTermsAcceptances', 'IpAddress') IS NULL
    ALTER TABLE dbo.UserTermsAcceptances ADD IpAddress nvarchar(45) NULL;
GO
-- Keep the original User-Agent without silently truncating evidence or rejecting signup.
IF COL_LENGTH('dbo.UserTermsAcceptances', 'UserAgent') IS NULL
    ALTER TABLE dbo.UserTermsAcceptances ADD UserAgent nvarchar(max) NULL;
GO
