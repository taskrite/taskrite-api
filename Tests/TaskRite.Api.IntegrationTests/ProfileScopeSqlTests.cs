using Dapper;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.FileProviders;
using TaskRite.Api.Application.TimeEntries.Models;
using TaskRite.Api.Infrastructure.TimeEntries;
using TaskRite.Api.Infrastructure.UserProfiles;
using Xunit;

namespace TaskRite.Api.IntegrationTests;

// Requires the existing native SQL admission and an already provisioned, isolated schema.
// No migration/schema bootstrap, fallback connection string or Skip attribute.
public sealed class ProfileScopeSqlTests(SqlServerIntegrationFixture fixture) : IClassFixture<SqlServerIntegrationFixture>
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    [Trait("Category", "Sql")]
    public async Task ProfileCountersStayInRequestedProductAndInactiveMembershipMetadataIsHidden(bool revokeB)
    {
        await using var tenant = await TenantIsolationSqlFixture.CreateAsync(fixture);
        await tenant.AddProductMembershipAsync(tenant.ProductBId, tenant.ManagerAUserId);
        var entries = new TimeEntryRepository(fixture.Configuration);
        async Task<int> Add(int product, decimal hours) => await entries.CreateTimeEntryAsync(new TimeEntryCreateData
        {
            ProductId = product,
            Project = "Synthetic project",
            Task = "Synthetic scope proof",
            Category = "Development",
            Hours = hours,
            StartTime = TimeSpan.FromHours(8),
            EndTime = TimeSpan.FromHours(8 + (double)hours),
            Date = DateTime.UtcNow.AddHours(3).Date,
            Notes = "Synthetic",
            Developer = "Fixture",
            DeveloperId = tenant.ManagerAUserId,
            CreatedBy = tenant.ManagerAUserId
        });
        var ids = new List<int>();
        try
        {
            ids.Add(await Add(tenant.ProductAId, 2));
            ids.Add(await Add(tenant.ProductBId, 9));
            Assert.All(ids, id => Assert.True(id > 0));
            await using var connection = await fixture.OpenConnectionAsync();
            if (revokeB)
                await connection.ExecuteAsync(
                    "UPDATE dbo.Product_Users SET Status=0 WHERE Product_ID=@product AND User_ID=@user",
                    new { product = tenant.ProductBId, user = tenant.ManagerAUserId });
            var environment = new SqlProfileEnvironment();
            var profile = await new UserProfileRepository(fixture.Configuration, environment).GetProfileAsync(
                tenant.ProductAId,
                tenant.ManagerAUserId);
            Assert.Equal(2d, profile.HoursLogged);
            if (revokeB)
                Assert.DoesNotContain(profile.Products, p => p.Id == tenant.ProductBId);
            else
                Assert.Contains(profile.Products, p => p.Id == tenant.ProductBId);
            Assert.Equal(2, await connection.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM dbo.TimeEntries WHERE Id IN @ids", new { ids }));
        }
        finally
        {
            if (ids.Count > 0)
            {
                await using var connection = await fixture.OpenConnectionAsync();
                await connection.ExecuteAsync("DELETE dbo.TimeEntries WHERE Id IN @ids", new { ids });
            }
        }
    }

    [Fact]
    [Trait("Category", "Sql")]
    public async Task DepartmentAndResolvedTicketCountersStayInSelectedProduct()
    {
        await using var tenant = await TenantIsolationSqlFixture.CreateAsync(fixture);
        await tenant.AddProductMembershipAsync(tenant.ProductBId, tenant.ManagerAUserId);
        await using var connection = await fixture.OpenConnectionAsync();
        var departments = new List<int>();
        var tickets = new List<int>();
        try
        {
            async Task<int> Department(int product, string name)
            {
                var id = await connection.ExecuteScalarAsync<int>("""
                    INSERT dbo.Departments(Product_ID,Name,Is_Deleted) OUTPUT INSERTED.ID
                    VALUES(@product,@name,0)
                    """, new { product, name });
                departments.Add(id);
                await connection.ExecuteAsync(
                    "INSERT dbo.Department_Users(Department_ID,User_ID,Is_Deleted) VALUES(@id,@user,0)",
                    new { id, user = tenant.ManagerAUserId });
                return id;
            }
            await Department(tenant.ProductBId, tenant.RunKey + "-foreign-department");
            var selected = await Department(tenant.ProductAId, tenant.RunKey + "-selected-department");
            for (var i = 0; i < 4; i++)
                tickets.Add(await connection.ExecuteScalarAsync<int>("""
                    INSERT dbo.Support_Tickets_Interactive(Product_ID,Title,Created_By,Assigned_To,Status,Completed_At,Is_Deleted)
                    OUTPUT INSERTED.ID VALUES(@product,@title,@user,@user,'resolved',@completed,0)
                    """,
                    new
                    {
                        product = i == 0 ? tenant.ProductAId : tenant.ProductBId,
                        title = tenant.RunKey + "-profile-ticket",
                        user = tenant.ManagerAUserId,
                        completed = DateTime.UtcNow.AddHours(3)
                    }));
            var repository = new UserProfileRepository(fixture.Configuration, new SqlProfileEnvironment());
            var profile = await repository.GetProfileAsync(tenant.ProductAId, tenant.ManagerAUserId);
            Assert.Equal(1, profile.ResolvedTickets);
            Assert.Equal(tenant.RunKey + "-selected-department", profile.Department);
            await connection.ExecuteAsync("UPDATE dbo.Departments SET Is_Deleted=1 WHERE ID=@selected", new { selected });
            profile = await repository.GetProfileAsync(tenant.ProductAId, tenant.ManagerAUserId);
            Assert.True(string.IsNullOrEmpty(profile.Department));
            Assert.Equal(1, profile.ResolvedTickets);
            Assert.Equal(
                4,
                await connection.ExecuteScalarAsync<int>(
                    "SELECT COUNT(*) FROM dbo.Support_Tickets_Interactive WHERE ID IN @tickets",
                    new { tickets }));
        }
        finally
        {
            if (tickets.Count > 0)
                await connection.ExecuteAsync("DELETE dbo.Support_Tickets_Interactive WHERE ID IN @tickets", new { tickets });
            if (departments.Count > 0)
                await connection.ExecuteAsync("""
                    DELETE dbo.Department_Users
                    WHERE Department_ID IN @departments;
                    DELETE dbo.Departments
                    WHERE ID IN @departments
                    """, new { departments });
        }
    }

    private sealed class SqlProfileEnvironment : IWebHostEnvironment
    {
        public string ApplicationName { get; set; } = "TaskRite.Tests";
        public string EnvironmentName { get; set; } = "Testing";
        public string ContentRootPath { get; set; } = Path.GetTempPath();
        public string WebRootPath { get; set; } = Path.GetTempPath();
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
        public IFileProvider WebRootFileProvider { get; set; } = new NullFileProvider();
    }
}
