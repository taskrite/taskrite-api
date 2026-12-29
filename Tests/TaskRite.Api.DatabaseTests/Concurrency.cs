using System.Data.Common;
using Dapper;
using TaskRite.Api.Infrastructure.Common.Sql;

namespace TaskRite.Api.DatabaseTests;

/// <summary>Helpers for tests in which requests meet: started at the same moment, or while somebody else holds a lock.</summary>
internal static class Concurrency
{
    /// <summary>Starts all calls at once and returns their results in order.</summary>
    public static async Task<T[]> TogetherAsync<T>(int count, Func<int, Task<T>> call)
    {
        var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = Enumerable.Range(0, count).Select(async index =>
        {
            await start.Task;
            return await call(index);
        }).ToArray();
        start.SetResult();
        return await Task.WhenAll(calls);
    }

    /// <summary>Starts all calls at once and returns how many succeeded. Only the expected exception counts as a refusal.</summary>
    public static async Task<int> CountSuccessesAsync<TRefusal>(int count, Func<int, Task> call) where TRefusal : Exception
        => (await TogetherAsync(count, async index =>
        {
            try
            {
                await call(index);
                return true;
            }
            catch (TRefusal)
            {
                return false;
            }
        })).Count(succeeded => succeeded);

    /// <summary>Checks that the call waits while <paramref name="hold"/>'s transaction is open, and returns its result.</summary>
    public static async Task<T> WaitsForAsync<T>(this TestDatabase test, Func<DbConnection, DbTransaction, Task> hold, Func<Task<T>> call)
    {
        await using var connection = await test.OpenAsync();
        await using var transaction = await connection.BeginTransactionAsync();
        await hold(connection, transaction);
        var waiting = Task.Run(call);
        Assert.NotSame(waiting, await Task.WhenAny(waiting, Task.Delay(400)));
        await transaction.CommitAsync();
        return await waiting;
    }

    public static Func<DbConnection, DbTransaction, Task> UserRow(int userId) => Row("dbo.Users", userId);

    public static Func<DbConnection, DbTransaction, Task> ProductRow(int productId) => Row("dbo.Products", productId);

    private static Func<DbConnection, DbTransaction, Task> Row(string table, int id) => (connection, transaction) =>
        connection.ExecuteScalarAsync<int>(
            $"SELECT ID FROM {table}{connection.Dialect().Hint("UPDLOCK,HOLDLOCK")}WHERE ID=@id{connection.Dialect().ForUpdate()}", new { id }, transaction);
}
