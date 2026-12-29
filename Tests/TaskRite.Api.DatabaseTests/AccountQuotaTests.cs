using System.Data.Common;
using Dapper;
using TaskRite.Api.Application.Billing;
using TaskRite.Api.Infrastructure.Billing;

namespace TaskRite.Api.DatabaseTests;

[Collection(DatabaseCollection.Name)]
public sealed class AccountQuotaTests(TestDatabase test)
{
    [Fact]
    public async Task Parallel_members_never_take_more_seats_than_the_plan_has()
    {
        var product = await test.Data.ProductAsync();
        await test.Data.SubscribeAsync(product.AccountId, ("MaxUsers", 4));
        var users = new List<int>();
        for (var i = 0; i < 10; i++)
            users.Add(await test.Data.UserAsync());

        var admitted = await Task.WhenAll(users.Select(user => TryAsync(async (connection, transaction) =>
        {
            await AccountQuotaTransaction.LockAsync(connection, transaction, product.AccountId, default);
            await AccountQuotaTransaction.AdmitMemberAsync(connection, transaction, product.AccountId, user, default);
        })));

        // The owner has the first seat.
        Assert.Equal(3, admitted.Count(success => success));
        Assert.Equal(4, await SeatsAsync(product.AccountId));
    }

    [Fact]
    public async Task Members_keep_one_seat_and_come_back_into_their_old_row()
    {
        var product = await test.Data.ProductAsync();
        await test.Data.SubscribeAsync(product.AccountId, ("MaxUsers", 2));
        var member = await test.Data.UserAsync();
        Task<bool> AdmitAsync(int userId) => TryAsync(async (connection, transaction) =>
        {
            await AccountQuotaTransaction.LockAsync(connection, transaction, product.AccountId, default);
            await AccountQuotaTransaction.AdmitMemberAsync(connection, transaction, product.AccountId, userId, default);
        });

        Assert.All(await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => AdmitAsync(member))), Assert.True);
        Assert.Equal(2, await SeatsAsync(product.AccountId));
        Assert.False(await AdmitAsync(await test.Data.UserAsync()));

        await test.Data.ExecuteAsync(
            "UPDATE dbo.AccountUsers SET IsDeleted = 1, Role = 'admin' WHERE AccountId = @AccountId AND UserId = @member",
            new { product.AccountId, member });
        Assert.True(await AdmitAsync(member));
        Assert.Equal("member", await test.Data.ScalarAsync<string>("""
            SELECT Role
            FROM dbo.AccountUsers
            WHERE AccountId = @AccountId AND UserId = @member AND IsDeleted = 0
            """, new { product.AccountId, member }));
        Assert.Equal(2, await test.Data.ScalarAsync<int>("SELECT COUNT(*) FROM dbo.AccountUsers WHERE AccountId = @AccountId", new { product.AccountId }));
    }

    [Fact]
    public async Task Parallel_departments_and_products_stay_within_the_plan()
    {
        var product = await test.Data.ProductAsync();
        await test.Data.SubscribeAsync(product.AccountId, ("MaxDepartments", 3), ("MaxProducts", 3));

        var departments = await Task.WhenAll(Enumerable.Range(0, 8).Select(index => TryAsync(async (connection, transaction) =>
        {
            Assert.Equal(product.AccountId, await AccountQuotaTransaction.ProductAccountAsync(connection, transaction, product.Id, default));
            await AccountQuotaTransaction.EnsureAsync(connection, transaction, product.AccountId, "MaxDepartments", default);
            await connection.ExecuteAsync("INSERT INTO dbo.Departments (Product_ID, Name) VALUES (@Id, @name)", new { product.Id, name = "d" + index }, transaction);
        })));
        Assert.Equal(3, departments.Count(success => success));

        var products = await Task.WhenAll(Enumerable.Range(0, 8).Select(index => TryAsync(async (connection, transaction) =>
        {
            await AccountQuotaTransaction.LockAsync(connection, transaction, product.AccountId, default);
            await AccountQuotaTransaction.EnsureAsync(connection, transaction, product.AccountId, "MaxProducts", default);
            await connection.ExecuteAsync("""
                INSERT INTO dbo.Products (Name, Description, Owner_User_ID, Manager_User_ID, Status, AccountId)
                VALUES (@name, '', @OwnerUserId, @OwnerUserId, 1, @AccountId)
                """,
                new { name = "p" + index, product.OwnerUserId, product.AccountId }, transaction);
        })));
        Assert.Equal(2, products.Count(success => success));
    }

    [Fact]
    public async Task Parallel_uploads_stay_within_the_storage_and_recently_deleted_files_still_count()
    {
        const long megabyte = 1048576;
        var product = await test.Data.ProductAsync();
        await test.Data.SubscribeAsync(product.AccountId, ("StorageMb", 10), ("MaxUploadFileMb", 4));
        await FileAsync(product, 2 * megabyte, deletedDaysAgo: 29);
        await FileAsync(product, 5 * megabyte, deletedDaysAgo: 31);

        var uploads = await Task.WhenAll(Enumerable.Range(0, 6).Select(_ => TryAsync(async (connection, transaction) =>
        {
            var account = await AccountQuotaTransaction.ProductAccountAsync(connection, transaction, product.Id, default);
            await AccountQuotaTransaction.EnsureStorageAsync(connection, transaction, account, 4 * megabyte, default);
            await connection.ExecuteAsync(InsertFile, new { product.Id, product.OwnerUserId, size = 4 * megabyte, deleted = 0, deletedAt = (DateTime?)null }, transaction);
        })));
        Assert.Equal(2, uploads.Count(success => success));
        Assert.False(await TryAsync((connection, transaction) => AccountQuotaTransaction.EnsureStorageAsync(connection, transaction, product.AccountId, 1, default)));

        var roomy = await test.Data.ProductAsync();
        await test.Data.SubscribeAsync(roomy.AccountId, ("StorageMb", null), ("MaxUploadFileMb", 4));
        Assert.True(await TryAsync((connection, transaction) => AccountQuotaTransaction.EnsureStorageAsync(connection, transaction, roomy.AccountId, 4 * megabyte, default)));
        Assert.False(await TryAsync((connection, transaction) => AccountQuotaTransaction.EnsureStorageAsync(connection, transaction, roomy.AccountId, 4 * megabyte + 1, default)));
    }

    [Fact]
    public async Task Product_cannot_leave_its_account_during_an_admission()
    {
        var product = await test.Data.ProductAsync();
        await using var connection = await test.OpenAsync();
        await using var transaction = await connection.BeginTransactionAsync();
        await AccountQuotaTransaction.ProductAccountAsync(connection, transaction, product.Id, default);
        var move = test.Data.ExecuteAsync("UPDATE dbo.Products SET AccountId = NULL WHERE ID = @Id", new { product.Id });
        Assert.NotSame(move, await Task.WhenAny(move, Task.Delay(400)));
        await transaction.CommitAsync();
        Assert.Equal(1, await move);
        Assert.False(await TryAsync((other, second) => AccountQuotaTransaction.ProductAccountAsync(other, second, product.Id, default)));
    }

    private const string InsertFile = """
        INSERT INTO dbo.CDN_Files (Product_ID, Uploaded_By, Original_Name, Stored_Name, File_Path, File_Size, Is_Deleted, Deleted_At)
        VALUES (@Id, @OwnerUserId, 'a', 'a', 'a', @size, @deleted, @deletedAt)
        """;

    private Task FileAsync(TestProduct product, long size, int deletedDaysAgo)
        => test.Data.ExecuteAsync(InsertFile, new { product.Id, product.OwnerUserId, size, deleted = 1, deletedAt = DateTime.UtcNow.AddDays(-deletedDaysAgo) });

    private Task<int> SeatsAsync(int accountId)
        => test.Data.ScalarAsync<int>("SELECT COUNT(*) FROM dbo.AccountUsers WHERE AccountId = @accountId AND IsDeleted = 0", new { accountId });

    /// <summary>Runs one admission in its own transaction. False when the quota refused it.</summary>
    private async Task<bool> TryAsync(Func<DbConnection, DbTransaction, Task> admission)
    {
        await using var connection = await test.OpenAsync();
        await using var transaction = await connection.BeginTransactionAsync();
        try
        {
            await admission(connection, transaction);
            await transaction.CommitAsync();
            return true;
        }
        catch (AccountQuotaExceededException)
        {
            return false;
        }
    }
}
