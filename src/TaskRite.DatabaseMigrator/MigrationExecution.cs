using System.Security.Cryptography;
using System.Text;
namespace TaskRite.DatabaseMigrator;

public sealed record MigrationExecutionPlan(string Sql, string SourceChecksum, string ExecutionChecksum);
/// <summary>Versioned, digest-pinned compilation repairs. Never edits catalog files or accepts alternate history checksums.</summary>
public static class MigrationExecution
{
    public static string Hash(string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text))).ToLowerInvariant();
    public static MigrationExecutionPlan Resolve(MigrationFile file)
    {
        if (Hash(file.Sql) != file.Checksum)
            throw new InvalidOperationException("Migration source checksum mismatch");
        var sql = file.Sql;
        switch (file.MigrationId)
        {
            case "0037_microsoft365_support_mail":
                if (file.Checksum != "f5eea1f208ca484ee59855fd13d50c1dc8b1eb03ee0c47356d0bde9ec14d0fd8")
                    throw new InvalidOperationException("Unreviewed immutable migration source: 0037_microsoft365_support_mail");
                sql = ReplaceOnce(sql, "ALTER TABLE dbo.Support_Tickets ADD CONSTRAINT CK_SupportTicketRequester CHECK(Created_By IS NOT NULL OR EmailMailboxId IS NOT NULL);", "EXEC(N'ALTER TABLE dbo.Support_Tickets ADD CONSTRAINT CK_SupportTicketRequester CHECK(Created_By IS NOT NULL OR EmailMailboxId IS NOT NULL);');");
                sql = ReplaceOnce(sql, "ALTER TABLE dbo.Support_Tickets ADD CONSTRAINT FK_SupportTicketMailbox FOREIGN KEY(EmailMailboxId) REFERENCES dbo.SupportMailboxes(Id);", "EXEC(N'ALTER TABLE dbo.Support_Tickets ADD CONSTRAINT FK_SupportTicketMailbox FOREIGN KEY(EmailMailboxId) REFERENCES dbo.SupportMailboxes(Id);');");
                sql = ReplaceOnce(sql, "CREATE INDEX IX_SupportTicketMailQueue ON dbo.Support_Tickets(Product_ID,EmailMailboxId,Is_Deleted,ID) INCLUDE(To_Department,Assigned_To,Status);", "EXEC(N'CREATE INDEX IX_SupportTicketMailQueue ON dbo.Support_Tickets(Product_ID,EmailMailboxId,Is_Deleted,ID) INCLUDE(To_Department,Assigned_To,Status);');");
                if (Hash(sql) != "a9a08ebdb4295b209886373573c57cd908cd1185fcda5adbb3eaf941e2a98485")
                    throw new InvalidOperationException("Execution repair digest mismatch");
                break;
            case "0038_microsoft365_shared_mailboxes":
                if (file.Checksum != "bbcede933f9c83b0539fac210f1ece415e4a9a3fb0976681d9bd884f2c89b8be")
                    throw new InvalidOperationException("Unreviewed immutable migration source: 0038_microsoft365_shared_mailboxes");
                sql = ReplaceOnce(sql, "EXEC('ALTER TABLE dbo.SupportMailboxes DROP CONSTRAINT '+QUOTENAME(@unique));", "DECLARE @dropMailboxUnique nvarchar(max)=N'ALTER TABLE dbo.SupportMailboxes DROP CONSTRAINT '+QUOTENAME(@unique); EXEC sys.sp_executesql @dropMailboxUnique;");
                if (Hash(sql) != "52f615e3511b249419f3699dc843f1e0f0ba61523b45cc764bbe1f2c5a6ef43f")
                    throw new InvalidOperationException("Execution repair digest mismatch");
                break;
            case "0042_support_inbox_productivity":
                if (file.Checksum != "7cfa3289df1d82617ee915ef6950fefd3c847a52c36346bc8bd7da93198862f8")
                    throw new InvalidOperationException("Unreviewed immutable migration source: 0042_support_inbox_productivity");
                sql = ReplaceOnce(sql, "ALTER TABLE dbo.SupportMailOutbox ADD SignatureText nvarchar(6002) NULL;", "BEGIN ALTER TABLE dbo.SupportMailOutbox ADD SignatureText nvarchar(max) NULL; EXEC(N'ALTER TABLE dbo.SupportMailOutbox ADD CONSTRAINT CK_SupportMailOutbox_SignatureTextLengthV1 CHECK(SignatureText IS NULL OR DATALENGTH(SignatureText)<=12004);'); END;");
                if (Hash(sql) != "0abd384c4e9b5d0fe1ee043db61aa57ee90b19b53593deca66a8a4a64034f910")
                    throw new InvalidOperationException("Execution repair digest mismatch");
                break;
        }
        return new(sql, file.Checksum, Hash(sql));
    }
    private static string ReplaceOnce(string sql, string before, string after)
    {
        var index = sql.IndexOf(before, StringComparison.Ordinal);
        if (index < 0 || sql.IndexOf(before, index + before.Length, StringComparison.Ordinal) >= 0)
            throw new InvalidOperationException("Repair source shape mismatch");
        return sql[..index] + after + sql[(index + before.Length)..];
    }
}
