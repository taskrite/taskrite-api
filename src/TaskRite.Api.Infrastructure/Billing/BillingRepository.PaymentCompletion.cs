using System.Data.Common;
using System.Text.Json;
using Dapper;
using TaskRite.Api.Application.Billing;
using TaskRite.Api.Application.Billing.Models;
using TaskRite.Api.Infrastructure.Common.Sql;

namespace TaskRite.Api.Infrastructure.Billing;

// Payment callback: the order row stays locked from the checks to the commit, and the unique
// provider event id makes a repeated callback a duplicate instead of a second payment.
public sealed partial class BillingRepository
{
    private const string PaymentEventSavepoint = "payment_event";

    public async Task<BillingPaymentCompletionResult> CompleteOrderPaymentAsync(BillingPaymentCallbackCommand command, CancellationToken cancellationToken = default)
    {
        await using var connection = _database.CreateConnection();
        await connection.OpenAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);

        try
        {
            var order = await LockOrderAsync(connection, transaction, command, cancellationToken);
            if (order == null)
            {
                await transaction.RollbackAsync(cancellationToken);
                return new BillingPaymentCompletionResult { Outcome = BillingPaymentCompletionOutcome.UnknownOrder };
            }

            if (order.FindRejection(command) is { } rejection)
            {
                await transaction.RollbackAsync(cancellationToken);
                return order.ToResult(rejection);
            }

            var entry = order.IsPaid ? PaymentEventEntry.RepeatedPayment : PaymentEventEntry.FirstPayment;
            var isNewEvent = await TryInsertPaymentEventAsync(connection, transaction, order.Id, command, entry, cancellationToken);
            if (!isNewEvent && !await ExistingPaymentEventMatchesOrderAsync(connection, transaction, order.Id, command, cancellationToken))
            {
                await transaction.RollbackAsync(cancellationToken);
                return order.ToResult(BillingPaymentCompletionOutcome.ProviderMismatch);
            }

            var outcome = BillingPaymentCompletionOutcome.Duplicate;
            if (isNewEvent && !order.IsPaid)
            {
                await ApplyPaymentAsync(connection, transaction, order, command, cancellationToken);
                outcome = BillingPaymentCompletionOutcome.Applied;
            }

            await transaction.CommitAsync(cancellationToken);
            return order.ToResult(outcome);
        }
        catch
        {
            await transaction.RollbackAsync(cancellationToken);
            throw;
        }
    }

    private static Task<OrderPaymentRow?> LockOrderAsync(DbConnection connection, DbTransaction transaction, BillingPaymentCallbackCommand command, CancellationToken cancellationToken)
    {
        var d = connection.Dialect();
        return connection.QueryFirstOrDefaultAsync<OrderPaymentRow>(new CommandDefinition($@"
            SELECT
                o.Id,
                o.AccountId,
                o.OrderNumber,
                o.Status,
                o.Currency,
                o.GrandTotal,
                o.ProviderCode,
                o.ProviderReference,
                oi.PlanId,
                COALESCE(NULLIF(oi.PlanCode, ''), p.Code) AS PlanCode,
                COALESCE(p.Name, oi.ItemName) AS PlanName,
                COALESCE(NULLIF(oi.BillingInterval, ''), 'monthly') AS BillingInterval
            FROM dbo.Orders o{d.Hint("UPDLOCK, HOLDLOCK")}
            LEFT JOIN dbo.OrderItems oi ON oi.Id = (SELECT MIN(Id) FROM dbo.OrderItems WHERE OrderId = o.Id)
            LEFT JOIN dbo.Plans p ON p.Id = oi.PlanId OR (oi.PlanId IS NULL AND p.Code = oi.PlanCode)
            WHERE (@OrderId IS NOT NULL AND o.Id = @OrderId)
               OR (@OrderId IS NULL AND o.OrderNumber = @OrderNumber){d.ForUpdate("o")};",
            new { command.OrderId, command.OrderNumber }, transaction, cancellationToken: cancellationToken));
    }

    /// <summary>Marks the order paid, activates its plan and records the payment.</summary>
    private static async Task ApplyPaymentAsync(DbConnection connection, DbTransaction transaction, OrderPaymentRow order, BillingPaymentCallbackCommand command, CancellationToken cancellationToken)
    {
        var planId = order.PlanId!.Value;
        await connection.ExecuteAsync(new CommandDefinition(@"
            UPDATE dbo.Orders
            SET Status = 'paid',
                ProviderReference = @ProviderReference,
                PaidAtUtc = SYSUTCDATETIME(),
                UpdatedAt = SYSUTCDATETIME()
            WHERE Id = @OrderId AND Status IN ('pending_payment', 'payment_prepared');",
            new { OrderId = order.Id, command.ProviderReference }, transaction, cancellationToken: cancellationToken));

        var subscriptionId = await ReplaceActiveSubscriptionAsync(connection, transaction, order.AccountId, planId, cancellationToken);

        var payloadJson = JsonSerializer.Serialize(new
        {
            orderId = order.Id,
            provider = command.Provider,
            providerEventId = command.ProviderEventId
        });

        await connection.ExecuteAsync(new CommandDefinition(@"
            INSERT INTO dbo.SubscriptionEvents (SubscriptionId, AccountId, EventType, PayloadJson)
            VALUES (@SubscriptionId, @AccountId, 'payment_completed', @PayloadJson);",
            new
            {
                SubscriptionId = subscriptionId,
                order.AccountId,
                PayloadJson = payloadJson
            }, transaction, cancellationToken: cancellationToken));

        await connection.ExecuteAsync(new CommandDefinition(@"
            INSERT INTO dbo.BillingPayments
                (AccountId, PlanId, PlanName, BillingPeriod, Amount, Currency, Status, ProviderReference, InvoiceId, InvoiceAvailable, InvoiceUrl)
            VALUES
                (@AccountId, @PlanId, @PlanName, @BillingPeriod, @Amount, @Currency, 'paid', @ProviderReference, @ProviderReference, 0, NULL);",
            new
            {
                order.AccountId,
                PlanId = planId,
                order.PlanName,
                BillingPeriod = order.BillingPeriod,
                Amount = order.GrandTotal,
                Currency = BillingCurrency.Normalize(order.Currency),
                command.ProviderReference
            }, transaction, cancellationToken: cancellationToken));

        await connection.ExecuteAsync(new CommandDefinition(@"
            UPDATE dbo.PaymentCallbackEvents
            SET ProcessedAtUtc = SYSUTCDATETIME(),
                Result = 'applied'
            WHERE Provider = @Provider AND ProviderEventId = @ProviderEventId;",
            new { command.Provider, command.ProviderEventId }, transaction, cancellationToken: cancellationToken));
    }

    private static async Task<bool> TryInsertPaymentEventAsync(
        DbConnection connection,
        DbTransaction transaction,
        Guid orderId,
        BillingPaymentCallbackCommand command,
        PaymentEventEntry entry,
        CancellationToken cancellationToken)
    {
        // PostgreSQL ends the whole transaction after an error, so a duplicate goes back to this point.
        await transaction.SaveAsync(PaymentEventSavepoint, cancellationToken);
        try
        {
            await connection.ExecuteAsync(new CommandDefinition(@"
                INSERT INTO dbo.PaymentCallbackEvents
                    (Provider, ProviderEventId, ProviderReference, OrderId, EventType, Amount, Currency, Result, ProcessedAtUtc)
                VALUES
                    (@Provider, @ProviderEventId, @ProviderReference, @OrderId, @EventType, @Amount, @Currency, @Result, CASE WHEN @MarkProcessed = 1 THEN SYSUTCDATETIME() ELSE NULL END);",
                new
                {
                    command.Provider,
                    command.ProviderEventId,
                    command.ProviderReference,
                    OrderId = orderId,
                    entry.EventType,
                    command.Amount,
                    Currency = BillingCurrency.Normalize(command.Currency),
                    entry.Result,
                    entry.MarkProcessed
                }, transaction, cancellationToken: cancellationToken));
            return true;
        }
        catch (DbException ex) when (ex.IsUniqueViolation())
        {
            await transaction.RollbackAsync(PaymentEventSavepoint, cancellationToken);
            return false;
        }
    }

    private static async Task<bool> ExistingPaymentEventMatchesOrderAsync(
        DbConnection connection,
        DbTransaction transaction,
        Guid orderId,
        BillingPaymentCallbackCommand command,
        CancellationToken cancellationToken)
    {
        var d = connection.Dialect();
        var existing = await connection.QueryFirstOrDefaultAsync<PaymentCallbackEventRow>(new CommandDefinition($@"
            SELECT OrderId, ProviderReference
            FROM dbo.PaymentCallbackEvents{d.Hint("UPDLOCK, HOLDLOCK")}
            WHERE Provider = @Provider AND ProviderEventId = @ProviderEventId{d.ForUpdate()};",
            new { command.Provider, command.ProviderEventId }, transaction, cancellationToken: cancellationToken));

        return existing?.OrderId == orderId
            && string.Equals(existing.ProviderReference, command.ProviderReference, StringComparison.Ordinal);
    }

    private sealed record PaymentEventEntry(string EventType, string Result, bool MarkProcessed)
    {
        public static readonly PaymentEventEntry FirstPayment = new("payment_paid", "processing", false);
        public static readonly PaymentEventEntry RepeatedPayment = new("already_paid", "duplicate", true);
    }

    private sealed class PaymentCallbackEventRow
    {
        public Guid? OrderId { get; set; }
        public string ProviderReference { get; set; } = string.Empty;
    }
}
