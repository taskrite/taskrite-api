using TaskRite.Api.Infrastructure.Admin;
using TaskRite.Api.Infrastructure.Common.Sql;

namespace TaskRite.Api.DatabaseTests;

[Collection(DatabaseCollection.Name)]
public sealed class SystemAdminTests(TestDatabase test)
{
    private static readonly DateTime Expiry = DateTime.UtcNow.AddDays(1);
    private readonly SystemAdminAuthRepository _admins = new(test.Configuration);

    [Fact]
    public async Task Admin_is_found_by_name_or_mail()
    {
        var name = TestData.Unique("Admin");
        var id = await AdminAsync(name);
        await _admins.UpdateLastLoginAsync(id, "10.0.0.1");
        Assert.Equal("10.0.0.1", await test.Data.ScalarAsync<string>("SELECT LastLoginIp FROM dbo.System_Admin_Users WHERE Id = @id AND LastLoginAtUtc IS NOT NULL", new { id }));

        foreach (var value in new[] { name.ToUpperInvariant(), $"{name}@example.test" })
        {
            var admin = (await _admins.GetByUsernameOrEmailAsync(value))!;
            Assert.Equal(
                (id, name, "Admin", "hash", true, false, false, null),
                (admin.Id, admin.Username, admin.DisplayName, admin.PasswordHash, admin.IsActive, admin.RequirePasswordChange, admin.MfaEnabled, admin.MfaSecretProtected));
        }
        await test.Data.ExecuteAsync("UPDATE dbo.System_Admin_Users SET IsDeleted = 1 WHERE Id = @id", new { id });
        Assert.Null(await _admins.GetByUsernameOrEmailAsync(name));
    }

    [Fact]
    public async Task Reusing_a_token_revokes_its_successors_and_no_other_login()
    {
        var id = await AdminAsync();
        var (first, second, third, other) = (Token(), Token(), Token(), Token());
        await _admins.CreateRefreshTokenAsync(id, first, Expiry, "ip");
        await _admins.CreateRefreshTokenAsync(id, other, Expiry, "ip");
        Assert.Equal(id, (await _admins.RotateRefreshTokenAsync(first, second, Expiry, "ip"))!.Id);
        Assert.NotNull(await _admins.RotateRefreshTokenAsync(second, third, Expiry, "ip"));
        Assert.Equal(new[] { other, third }.Order(StringComparer.Ordinal), await ActiveAsync(id));

        Assert.Null(await _admins.RotateRefreshTokenAsync(first, Token(), Expiry, "ip"));
        Assert.Equal([other], await ActiveAsync(id));
        Assert.Null(await _admins.RotateRefreshTokenAsync(Token(), Token(), Expiry, "ip"));
        await Assert.ThrowsAsync<ArgumentException>(() => _admins.RotateRefreshTokenAsync(other, other, Expiry, "ip"));
    }

    [Fact]
    public async Task Expired_token_and_inactive_admin_get_no_session()
    {
        var id = await AdminAsync();
        var expired = Token();
        await _admins.CreateRefreshTokenAsync(id, expired, DateTime.UtcNow.AddMinutes(-1), "ip");
        Assert.Null(await _admins.RotateRefreshTokenAsync(expired, Token(), Expiry, "ip"));
        var valid = Token();
        await _admins.CreateRefreshTokenAsync(id, valid, DateTime.UtcNow.AddMinutes(1), "ip");
        await test.Data.ExecuteAsync("UPDATE dbo.System_Admin_Users SET IsActive = 0 WHERE Id = @id", new { id });
        Assert.Null(await _admins.RotateRefreshTokenAsync(valid, Token(), Expiry, "ip"));
        Assert.Empty(await ActiveAsync(id));
        await Assert.ThrowsAsync<InvalidOperationException>(() => _admins.CreateRefreshTokenAsync(id, Token(), Expiry, "ip"));
    }

    [Fact]
    public async Task Logout_revokes_the_token_the_session_or_everything()
    {
        var id = await AdminAsync();
        var session = Guid.NewGuid();
        var (first, second, third, ofSession) = (Token(), Token(), Token(), session.ToString("N") + Guid.NewGuid().ToString("N"));
        foreach (var token in new[] { first, third, ofSession })
            await _admins.CreateRefreshTokenAsync(id, token, Expiry, "ip");
        await _admins.RotateRefreshTokenAsync(first, second, Expiry, "ip");

        await _admins.RevokeRefreshTokenAsync(first);
        Assert.Equal(new[] { third, ofSession }.Order(StringComparer.Ordinal), await ActiveAsync(id));
        await _admins.RevokeRefreshTokenAsync(Token());
        await _admins.RevokeSessionAsync(await AdminAsync(), session);
        await _admins.RevokeSessionAsync(id, session);
        Assert.Equal([third], await ActiveAsync(id));
        await _admins.RevokeAllRefreshTokensAsync(id);
        Assert.Empty(await ActiveAsync(id));
    }

    [Fact]
    public async Task Parallel_rotations_of_one_token_have_one_winner()
    {
        var id = await AdminAsync();
        var root = Token();
        await _admins.CreateRefreshTokenAsync(id, root, Expiry, "ip");
        var rotated = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => _admins.RotateRefreshTokenAsync(root, Token(), Expiry, "ip")));
        Assert.Single(rotated, admin => admin != null);
        // The others reused a spent token, which ends the winner's session as well.
        Assert.Empty(await ActiveAsync(id));
    }

    [Fact]
    public async Task Rotation_waits_for_the_lock_and_rolls_back_as_a_whole()
    {
        var id = await AdminAsync();
        var (root, taken) = (Token(), Token());
        await _admins.CreateRefreshTokenAsync(id, root, Expiry, "ip");
        await _admins.CreateRefreshTokenAsync(id, taken, Expiry, "ip");
        await Assert.ThrowsAnyAsync<System.Data.Common.DbException>(() => _admins.RotateRefreshTokenAsync(root, taken, Expiry, "ip"));
        Assert.Contains(root, await ActiveAsync(id));

        await using var connection = test.Database.CreateConnection();
        await connection.OpenAsync();
        await using var transaction = await connection.BeginTransactionAsync();
        Assert.True(await transaction.LockAsync($"TaskRite:AdminRefresh:{id}", TimeSpan.FromSeconds(1)));
        var logout = _admins.RevokeAllRefreshTokensAsync(id);
        await Task.Delay(300);
        Assert.False(logout.IsCompleted);
        await transaction.CommitAsync();
        await logout;
        Assert.Empty(await ActiveAsync(id));
    }

    private static string Token() => Guid.NewGuid().ToString("N") + Guid.NewGuid().ToString("N");

    private async Task<int> AdminAsync(string? name = null)
    {
        name ??= TestData.Unique("admin");
        return await test.Data.InsertAsync("""
            INSERT INTO dbo.System_Admin_Users (Username, Email, DisplayName, PasswordHash)
            VALUES (@name, @mail, 'Admin', 'hash')
            """, new { name, mail = name + "@example.test" });
    }

    private async Task<List<string>> ActiveAsync(int adminId)
    {
        await using var connection = test.Database.CreateConnection();
        var tokens = await Dapper.SqlMapper.QueryAsync<string>(
            connection,
            "SELECT TokenHash FROM dbo.System_Admin_RefreshTokens WHERE AdminUserId = @adminId AND IsRevoked = 0",
            new { adminId });
        return [.. tokens.Order(StringComparer.Ordinal)];
    }
}
