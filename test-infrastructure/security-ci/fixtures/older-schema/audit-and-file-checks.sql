-- Independent public invariant fixtures only; not a production clone or migration replay.
ALTER TABLE dbo.[Audit_Logs] WITH CHECK ADD CONSTRAINT [CK_Audit_Logs_Severity] CHECK (Severity=N'Info' OR Severity=N'Warning' OR Severity=N'Critical');
ALTER TABLE dbo.[Audit_Logs] WITH CHECK ADD CONSTRAINT [CK_Audit_Logs_Source] CHECK (Source=N'Backend');
ALTER TABLE dbo.[CDN_Files] WITH CHECK ADD CONSTRAINT [CHK_CDN_Files_Module] CHECK (Module=N'tasks' OR Module=N'tickets' OR Module=N'chat' OR Module=N'general');
