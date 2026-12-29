using System.Security.Cryptography;
using Dapper;
using Xunit;

namespace TaskRite.Api.IntegrationTests;

// Source-only acceptance until the existing native isolation prerequisite is satisfied.
// Synthetic transaction; no Microsoft, credentials, storage, deployment or production targets.
public sealed class SharedMailboxSchemaIntegrationTests
{
    [Fact]
    public async Task ThreeSharedMailboxesRetainOneConnectionAndCanonicalViewBoundaryThenRollback()
    {
        var fixture = new SqlServerIntegrationFixture();
        await using var tenants = await TenantIsolationSqlFixture.CreateAsync(fixture);
        await using var c = await fixture.OpenConnectionAsync();
        Assert.Equal(
            1,
            await c.ExecuteScalarAsync<int>(
                "SELECT CASE WHEN COL_LENGTH('dbo.SupportMailboxes','MailboxKind') IS NOT NULL THEN 1 ELSE 0 END"));
        var connection = Guid.NewGuid();
        var tenant = Guid.NewGuid();
        var product = tenants.ProductAId;
        var user = tenants.ManagerAUserId;
        var boxes = new[] { Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid() };
        await using (var tx = await c.BeginTransactionAsync())
        {
            var account = await c.ExecuteScalarAsync<int>("SELECT AccountId FROM dbo.Products WHERE ID=@product", new { product }, tx);
            var department = await c.ExecuteScalarAsync<int>("""
                INSERT dbo.Departments(Product_ID,Name,Is_Deleted) OUTPUT inserted.ID
                VALUES(@product,'Synthetic shared SQL acceptance',0)
                """, new { product }, tx);
            await c.ExecuteAsync("""
                INSERT dbo.SupportMailConnections(Id,AccountId,ProductId,OwnerUserId,TenantId,ObjectId,Address,DisplayName,InboxId,
                    ConnectionKind,OrganizationProfile)
                VALUES(@connection,@account,@product,@user,@tenant,@app,'','Synthetic organization','','Organization',@profile)
                """,
                    new
                    {
                        connection,
                        account,
                        product,
                        user,
                        tenant,
                        app = Guid.NewGuid(),
                        profile = "fixture-" + Guid.NewGuid().ToString("N")
                    },
                    tx);
            foreach (var id in boxes)
                await c.ExecuteAsync("""
                    INSERT dbo.SupportMailboxes(Id,ConnectionId,AccountId,ProductId,Name,DepartmentId,SettingsJson,TenantId,ObjectId,
                        Address,InboxId,MailboxKind)
                    VALUES(@id,@connection,@account,@product,'Synthetic shared',@department,'{}',@tenant,@oid,
                        'synthetic@example.invalid','synthetic-inbox','Shared')
                    """, new { id, connection, account, product, department, tenant, oid = Guid.NewGuid() }, tx);
            Assert.Equal(
                3,
                await c.ExecuteScalarAsync<int>(
                    "SELECT COUNT(*) FROM dbo.SupportMailboxes WHERE ConnectionId=@connection",
                    new { connection },
                    tx));
            var normal = await c.ExecuteScalarAsync<int>("""
                INSERT dbo.Support_Tickets(Product_ID,Title,Status,Priority,Created_By,Is_Deleted) OUTPUT inserted.ID
                VALUES(@product,'Synthetic normal','open','medium',@user,0)
                """, new { product, user }, tx);
            var mail = await c.ExecuteScalarAsync<int>("""
                INSERT dbo.Support_Tickets(Product_ID,Title,Status,Priority,Created_By,Is_Deleted,EmailMailboxId) OUTPUT inserted.ID
                VALUES(@product,'Synthetic external','open','medium',NULL,0,@box)
                """, new { product, box = boxes[0] }, tx);
            Assert.Equal(
                1,
                await c.ExecuteScalarAsync<int>(
                    "SELECT COUNT(*) FROM dbo.Support_Tickets_Interactive WHERE ID=@normal",
                    new { normal },
                    tx));
            Assert.Equal(
                0,
                await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM dbo.Support_Tickets_Interactive WHERE ID=@mail", new { mail }, tx));
            Assert.Equal(
                1,
                await c.ExecuteAsync(
                    "UPDATE dbo.Support_Tickets_Interactive SET Title='Synthetic normal updated' WHERE ID=@normal",
                    new { normal },
                    tx));
            await c.ExecuteAsync("""
                INSERT dbo.SupportMailTicketState(TicketId,ProductId,SourceMailboxId,ReplyMailboxId,RequesterAddress,RequesterName,
                    ReferenceHash,ReferenceCipher,ReferenceRecordId,ReceivedAt,FirstResponseDueAt,ResolutionDueAt)
                VALUES(@mail,@product,@source,@source,'requester@example.invalid','External requester',@hash,
                    'synthetic-unused-cipher',@record,SYSDATETIMEOFFSET(),DATEADD(hour,1,SYSDATETIMEOFFSET()),
                    DATEADD(day,1,SYSDATETIMEOFFSET()))
                """,
                    new { mail, product, source = boxes[0], hash = SHA256.HashData(Guid.NewGuid().ToByteArray()), record = Guid.NewGuid() },
                    tx);
            await c.ExecuteAsync(
                "UPDATE dbo.Support_Tickets SET EmailMailboxId=@destination WHERE ID=@mail",
                new { mail, destination = boxes[1] },
                tx);
            Assert.Equal(
                boxes[0],
                await c.ExecuteScalarAsync<Guid>(
                    "SELECT ReplyMailboxId FROM dbo.SupportMailTicketState WHERE TicketId=@mail",
                    new { mail },
                    tx));
            Assert.Equal(
                boxes[1],
                await c.ExecuteScalarAsync<Guid>("SELECT EmailMailboxId FROM dbo.Support_Tickets WHERE ID=@mail", new { mail }, tx));
            await tx.RollbackAsync();
        }
        Assert.Equal(
            0,
            await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM dbo.SupportMailConnections WHERE Id=@connection", new { connection }));
        Assert.Equal(0, await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM dbo.SupportMailboxes WHERE Id IN @boxes", new { boxes }));
    }
}
