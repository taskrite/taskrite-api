-- Required for explicit reacceptance; preserves all rows and the existing composite PK.
-- Run only through the reviewed deployment migration process, never from the application.
ALTER TABLE dbo.UserTermsAcceptances DROP CONSTRAINT CK_UserTermsAcceptances_Source;
ALTER TABLE dbo.UserTermsAcceptances WITH CHECK ADD CONSTRAINT CK_UserTermsAcceptances_Source
    CHECK (Source IN ('registration','invitation','login_policy_update'));
