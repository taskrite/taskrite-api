using System.Text.Json;
using Microsoft.Extensions.Configuration;
using TaskRite.Api.Infrastructure.Common.Sql;
using TaskRite.Api.Infrastructure.GitLabIntegrations;

if (args.Length != 1 || args[0] is not ("--verify" or "--apply"))
{
    Console.Error.WriteLine("Usage: TaskRite.GitLabTokenMigrator --verify|--apply. Environment-only configuration; verify performs no writes.");
    return 2;
}
using var stop = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) =>
{
    e.Cancel = true;
    stop.Cancel();
};
try
{
    // Deliberately no JSON, dotenv, user secrets or command-line credentials.
    var configuration = new ConfigurationBuilder().AddEnvironmentVariables().Build();
    var protector = new GitLabTokenProtector(configuration);
    var migration = new GitLabTokenBackfill(protector, new SqlGitLabTokenBackfillStore(TaskRiteDatabase.From(configuration)));
    var result = await migration.RunAsync(args[0] == "--apply", ct: stop.Token);
    Console.WriteLine(JsonSerializer.Serialize(result));
    // Apply success still requires a separate read-only verification after all writers have drained.
    return result.Complete ? 0 : 1;
}
catch (OperationCanceledException)
{
    Console.Error.WriteLine("Cancelled; rerun from the beginning safely.");
    return 3;
}
catch
{
    Console.Error.WriteLine("GitLab credential migration unavailable. Check configuration/schema/connectivity securely; no secrets printed.");
    return 1;
}
