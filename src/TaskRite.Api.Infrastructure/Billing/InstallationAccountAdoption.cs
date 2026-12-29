using System.Data.Common;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using TaskRite.Api.Application.Common;
using TaskRite.Api.Infrastructure.Common.Sql;

namespace TaskRite.Api.Infrastructure.Billing;

/// <summary>
/// Gives the products of an existing Enterprise database their installation account at startup. Not a migration: a
/// migration does not know the deployment mode, and in SaaS a product without an account must stay out of reach.
/// </summary>
public sealed class InstallationAccountAdoption(IConfiguration configuration, ILogger<InstallationAccountAdoption> logger, TimeProvider clock) : BackgroundService
{
    private static readonly TimeSpan RetryDelay = TimeSpan.FromMinutes(1);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (DeploymentSettings.IsSaaS(configuration))
            return;
        while (!await TryAdoptAsync(stoppingToken))
            await Task.Delay(RetryDelay, clock, stoppingToken);
    }

    private async Task<bool> TryAdoptAsync(CancellationToken cancellationToken)
    {
        try
        {
            await using var connection = TaskRiteDatabase.From(configuration).CreateConnection();
            await connection.OpenAsync(cancellationToken);
            var adopted = await InstallationAccount.AdoptProductsAsync(connection, cancellationToken);
            if (adopted > 0)
                logger.LogInformation("Assigned {ProductCount} products to the installation account.", adopted);
            return true;
        }
        catch (DbException ex)
        {
            return RetryLater(ex);
        }
        catch (InvalidOperationException ex) // Connection pool exhausted, or the account lock is busy.
        {
            return RetryLater(ex);
        }
    }

    private bool RetryLater(Exception ex)
    {
        logger.LogWarning("FailureType={FailureType} Assigning products to the installation account failed; retrying.", FailureCode.Of(ex));
        return false;
    }
}
