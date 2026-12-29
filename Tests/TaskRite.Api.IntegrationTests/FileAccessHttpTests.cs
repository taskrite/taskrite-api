using System.Net;
using System.Text;
using Dapper;
using TaskRite.Api.Application.Cdn;
using Xunit;

namespace TaskRite.Api.IntegrationTests;

[Collection("Realtime")]
public sealed class FileAccessHttpTests(SqlServerIntegrationFixture sql) : IClassFixture<SqlServerIntegrationFixture>
{
    [Fact]
    [Trait("Category", "Sql")]
    public async Task Real_JWT_SQL_download_list_and_delete_denials_open_no_storage_and_return_no_filename()
    {
        var storage = new Storage();
        await using var host = await RealtimeHost.CreateAsync(sql, profiles: true, files: storage);
        var d = host.Data;
        var member = await host.CreateSessionAsync(d.MemberAUserId, d.MemberAUsername);
        var outsider = await host.CreateSessionAsync(d.OutsiderBUserId, d.OutsiderBUsername);
        using var allowed = host.Http(member.Access);
        using var foreign = host.Http(outsider.Access);
        await using var c = await sql.OpenConnectionAsync();
        var id = await c.ExecuteScalarAsync<int>("""
            INSERT dbo.CDN_Files(Product_ID,Uploaded_By,Module,Original_Name,Stored_Name,File_Path,Mime_Type,File_Size)
            VALUES(@product,@user,'general','SQL_FILE_CANARY.txt',@name,'synthetic-in-memory.txt','text/plain',20);
            SELECT CAST(SCOPE_IDENTITY() AS int)
            """, new { product = d.ProductAId, user = d.ManagerAUserId, name = Guid.NewGuid().ToString("N") + ".txt" });
        try
        {
            async Task Denied(HttpClient client, HttpMethod method, string url, HttpStatusCode status)
            {
                var before = storage.Reads;
                using var request = new HttpRequestMessage(method, url);
                using var response = await client.SendAsync(request);
                Assert.Equal(status, response.StatusCode);
                Assert.Equal(before, storage.Reads);
                Assert.DoesNotContain("SQL_FILE_CANARY", await response.Content.ReadAsStringAsync());
                Assert.Null(response.Content.Headers.ContentDisposition);
            }
            await Denied(foreign, HttpMethod.Get, "/api/cdn/file/" + id, HttpStatusCode.Unauthorized);
            await Denied(foreign, HttpMethod.Get, "/api/cdn?productId=" + d.ProductAId, HttpStatusCode.Unauthorized);
            await Denied(foreign, HttpMethod.Delete, "/api/cdn/" + id + "?productId=" + d.ProductBId, HttpStatusCode.NotFound);
            using (var response = await allowed.GetAsync("/api/cdn/file/" + id))
            {
                Assert.Equal(HttpStatusCode.OK, response.StatusCode);
                Assert.Equal(Storage.Bytes, await response.Content.ReadAsByteArrayAsync());
                Assert.True(response.Headers.CacheControl?.NoStore);
                Assert.True(response.Headers.CacheControl?.Private);
                Assert.Equal("nosniff", Assert.Single(response.Headers.GetValues("X-Content-Type-Options")));
            }
            Assert.Equal(1, storage.Reads);
            await c.ExecuteAsync(
                "UPDATE dbo.CDN_Files SET File_Path=@path WHERE ID=@id",
                new { path = $"r2:v1/cdn/general/{d.ProductBId}/wrong-tenant.txt", id });
            await Denied(allowed, HttpMethod.Get, "/api/cdn/file/" + id, HttpStatusCode.NotFound);
            await c.ExecuteAsync("""
                UPDATE dbo.CDN_Files
                SET File_Path='synthetic-in-memory.txt'
                WHERE ID=@id;
                UPDATE dbo.Product_Users
                SET Status=0
                WHERE Product_ID=@product AND User_ID=@user
                """, new { id, product = d.ProductAId, user = d.MemberAUserId });
            await Denied(allowed, HttpMethod.Get, "/api/cdn/file/" + id, HttpStatusCode.Unauthorized);
            await Denied(allowed, HttpMethod.Get, "/api/cdn?productId=" + d.ProductAId, HttpStatusCode.Unauthorized);
            Assert.Equal(0, await c.ExecuteScalarAsync<int>("SELECT CAST(Is_Deleted AS int) FROM dbo.CDN_Files WHERE ID=@id", new { id }));
            Assert.Equal(0, storage.Writes);
            Assert.Equal(0, storage.Deletes);
        }
        finally
        {
            await c.ExecuteAsync("DELETE dbo.CDN_Files WHERE ID=@id", new { id });
        }
    }

    private sealed class Storage : ICdnStorage
    {
        public static readonly byte[] Bytes = Encoding.UTF8.GetBytes("SYNTHETIC_FILE_BYTES");
        public int Reads, Writes, Deletes;

        public Task<byte[]?> ReadAsync(string path, CancellationToken ct = default)
        {
            Reads++;
            Assert.Equal("synthetic-in-memory.txt", path);
            return Task.FromResult<byte[]?>(Bytes);
        }

        public Task<string> SaveAsync(
            string module,
            int product,
            string name,
            Func<Stream, CancellationToken, Task> write,
            CancellationToken ct = default)
        {
            Writes++;
            throw new InvalidOperationException("No test may save a file");
        }

        public Task DeleteIfExistsAsync(string path, CancellationToken ct = default)
        {
            Deletes++;
            throw new InvalidOperationException("Denied deletion must not touch storage");
        }
    }
}
