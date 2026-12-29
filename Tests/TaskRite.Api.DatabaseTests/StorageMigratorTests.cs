using Dapper;
using TaskRite.StorageMigrator;

namespace TaskRite.Api.DatabaseTests;

[Collection(DatabaseCollection.Name)]
public sealed class StorageMigratorTests(TestDatabase test)
{
    private const string OldLogo = "/uploads/logo.png";
    private const string OldAvatar = "/uploads/avatar.png";

    [Fact]
    public async Task References_move_to_the_copies_and_back()
    {
        var product = await test.Data.ProductAsync();
        var oldAvatar = $"{OldAvatar}?{product.OwnerUserId}";
        await test.Data.ExecuteAsync("UPDATE dbo.Products SET ProductImageUrl=@OldLogo WHERE ID=@Id", new { OldLogo, product.Id });
        await test.Data.ExecuteAsync("DELETE FROM dbo.User_Profiles WHERE User_ID=@OwnerUserId", new { product.OwnerUserId });
        await test.Data.ExecuteAsync(
            "INSERT INTO dbo.User_Profiles (User_ID, Name, Surname, AvatarUrl) VALUES (@OwnerUserId, 'a', 'b', @oldAvatar)",
            new { product.OwnerUserId, oldAvatar });
        await using var connection = await test.OpenAsync();

        var stored = (await connection.QueryAsync<(string EntityId, string Source)>(StorageMigration.InventorySql(ReferenceColumn.ByArea["logos"]))).ToArray();
        Assert.Contains((product.Id.ToString(), OldLogo), stored);

        var manifest = new Manifest(Guid.NewGuid(), DateTime.UtcNow,
        [
            new Item("logos", product.Id.ToString(), OldLogo, ".png", 1, "x", null),
            new Item("avatars", product.OwnerUserId.ToString(), oldAvatar, ".png", 1, "x", null)
        ]);
        foreach (var item in manifest.Items)
            await test.Data.ExecuteAsync("""
                INSERT INTO dbo.PrivateStorageMigration (RunId, Area, EntityId, OriginalReference, NewReference, ContentSha256, FileSize)
                VALUES (@RunId, @Area, @EntityId, @Source, @reference, 'x', 1)
                """, new { manifest.RunId, item.Area, item.EntityId, item.Source, reference = "r2:" + item.Area });

        await new ReferenceSwitch(connection, isRollback: false).RunAsync(manifest, await ReceiptsAsync(), default);
        Assert.Equal("r2:logos", await LogoAsync());
        Assert.Equal(1, await MappingsAsync());

        await new ReferenceSwitch(connection, isRollback: true).RunAsync(manifest, await ReceiptsAsync(), default);
        Assert.Equal(OldLogo, await LogoAsync());
        Assert.Equal(0, await MappingsAsync());
        Assert.All((await ReceiptsAsync()).Values, receipt => Assert.NotNull(receipt.RolledBackAtUtc));

        // A logo that changed since the inventory stops the whole switch.
        await test.Data.ExecuteAsync("UPDATE dbo.Products SET ProductImageUrl='/uploads/new.png' WHERE ID=@Id", new { product.Id });
        await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await new ReferenceSwitch(connection, isRollback: false).RunAsync(manifest, await ReceiptsAsync(), default));
        Assert.Equal(0, await MappingsAsync());

        async Task<Dictionary<(string, string), Receipt>> ReceiptsAsync() => (await connection.QueryAsync<Receipt>(
            "SELECT * FROM dbo.PrivateStorageMigration WHERE RunId=@RunId", new { manifest.RunId })).ToDictionary(receipt => (receipt.Area, receipt.EntityId));
        Task<string?> LogoAsync() => connection.ExecuteScalarAsync<string?>("SELECT ProductImageUrl FROM dbo.Products WHERE ID=@Id", new { product.Id });
        Task<int> MappingsAsync() => connection.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM dbo.PrivateAvatarObjects WHERE PublicPath=@oldAvatar", new { oldAvatar });
    }
}
