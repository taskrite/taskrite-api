using TaskRite.Api.Application.Billing;
using TaskRite.Api.Application.Billing.Models;
using TaskRite.Api.Application.Common;
using TaskRite.Api.Application.CustomerTicketing;
using TaskRite.Api.Application.CustomerTicketing.Models;
using TaskRite.Api.Infrastructure.CustomerTicketing;
using Xunit;

namespace TaskRite.Api.Tests;

public sealed class CustomerPortalAccessTests
{
    [Fact]
    public void AccessKeysAreRandomAndStoredAsAnUppercaseSha256()
    {
        var key = CustomerPortalAccessKey.Create();
        Assert.Matches("^[0-9a-f]{48}$", key);
        Assert.NotEqual(key, CustomerPortalAccessKey.Create());
        Assert.Equal("BA7816BF8F01CFEA414140DE5DAE2223B00361A396177A9CB410FF61F20015AD", CustomerPortalAccessKey.Hash("abc"));
    }

    [Fact]
    public async Task AnUnknownKeyIsRefusedBeforeThePlanIsChecked()
    {
        var access = new CustomerPortalAccess(Repository(null), InterfaceStub.Deny<IBillingService>());
        var result = await access.AuthorizeAsync("abc", CancellationToken.None);
        Assert.Equal(OperationErrorType.NotFound, result.ErrorType);
        Assert.Equal("Access key is invalid.", result.Message);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AKnownKeyStillNeedsAPlanWithCustomerTickets(bool allowed)
    {
        var customer = new CustomerTicketCustomerDto { Id = 5, ProductId = 20 };
        var billing = InterfaceStub.Make<IBillingService>((name, args) =>
        {
            Assert.Equal("CheckProductAccountFeatureAsync", name);
            Assert.Equal(20, args![0]);
            Assert.Equal("Customer_Ticket", args[1]);
            return Task.FromResult(new BillingFeatureCheck(allowed, "Customer_Ticket", "Not in plan"));
        });
        var result = await new CustomerPortalAccess(Repository(customer), billing).AuthorizeAsync("abc", CancellationToken.None);
        Assert.Equal(allowed, result.Succeeded);
        if (allowed)
            Assert.Same(customer, result.Value);
        else
            Assert.Equal((OperationErrorType.Forbidden, "Not in plan"), (result.ErrorType, result.Message));
    }

    private static ICustomerTicketPortalRepository Repository(CustomerTicketCustomerDto? customer)
        => InterfaceStub.Make<ICustomerTicketPortalRepository>((name, args) =>
        {
            Assert.Equal("GetPortalCustomerAsync", name);
            Assert.Equal(CustomerPortalAccessKey.Hash("abc"), args![0]);
            return Task.FromResult(customer);
        });

    [Theory]
    [InlineData("42", 42)]
    [InlineData("0", null)]
    [InlineData("-1", null)]
    [InlineData(" 42", null)]
    [InlineData("7KQ2M9XD", null)]
    public void OnlyPlainPositiveNumbersAreLegacyTicketIds(string key, int? expected)
        => Assert.Equal(expected, CustomerTicketReference.TryParseLegacyId(key));

    [Fact]
    public void ATicketWithoutReferenceIsNamedByItsSubjectOnly()
    {
        Assert.Equal("CT-7KQ2-M9XD Printer", CustomerTicketReference.WithSubject("CT-7KQ2-M9XD", "Printer"));
        Assert.Equal("Printer", CustomerTicketReference.WithSubject(null, "Printer"));
    }

    [Fact]
    public void OptionalStatusAndPriorityAreEitherAbsentKnownOrRefused()
    {
        Assert.True(CustomerTicketRules.TryNormalizeOptionalStatus(" ", out var status));
        Assert.Null(status);
        Assert.True(CustomerTicketRules.TryNormalizeOptionalStatus(" Closed ", out status));
        Assert.Equal("closed", status);
        Assert.False(CustomerTicketRules.TryNormalizeOptionalStatus("done", out _));
        Assert.True(CustomerTicketRules.TryNormalizeOptionalPriority("HIGH", out var priority));
        Assert.Equal("high", priority);
        Assert.False(CustomerTicketRules.TryNormalizeOptionalPriority("urgent", out _));
    }

    [Fact]
    public void AMessageNeedsTextOrAFileAndHasALimit()
    {
        Assert.Equal("MessageBody is required.", CustomerTicketRules.FindMessageProblem(" ", 0));
        Assert.Null(CustomerTicketRules.FindMessageProblem("", 1));
        Assert.Null(CustomerTicketRules.FindMessageProblem(new string('a', CustomerTicketRules.BodyMax), 0));
        Assert.Equal("MessageBody must be at most 8000 characters.", CustomerTicketRules.FindMessageProblem(new string('a', 8001), 1));
    }

    [Fact]
    public void SearchTextIsTrimmedShortenedAndNeverAWildcard()
    {
        Assert.Null(CustomerTicketRules.NormalizeSearch("  "));
        Assert.Equal(CustomerTicketRules.SearchMax, CustomerTicketRules.NormalizeSearch(new string('a', 500))!.Length);
        Assert.Equal(@"%50\%\_\[a\\%", CustomerTicketingSql.ContainsPattern(@"50%_[a\"));
    }

    [Theory]
    [InlineData("all", "")]
    [InlineData(null, " AND t.Status NOT IN ('resolved', 'closed')")]
    [InlineData("unknown", " AND t.Status NOT IN ('resolved', 'closed')")]
    [InlineData("mine", " AND t.AssignedUserId = @UserId AND t.Status NOT IN ('resolved', 'closed')")]
    public void DeskViewsSelectTheirTickets(string? view, string expected)
    {
        var filter = new CustomerDeskTicketFilter(productId: 20, userId: 7);
        filter.AddView(view);
        Assert.Equal(expected, filter.Sql);
    }

    [Fact]
    public void DeskFiltersKeepUserInputInParameters()
    {
        var filter = new CustomerDeskTicketFilter(productId: 20, userId: 7);
        filter.AddProperties(new CustomerDeskTicketQuery { Status = "open", Priority = "not-a-priority", CustomerId = 3 });
        filter.AddSearch("#42", "7KQ2M9XD");
        Assert.StartsWith(" AND t.Status = @Status AND t.CustomerId = @CustomerId AND (", filter.Sql);
        Assert.Contains("(t.PublicCode = @SearchCode) OR ", filter.Sql);
        Assert.Equal(42, filter.Parameters.Get<int>("SearchId"));
        Assert.Equal("%#42%", filter.Parameters.Get<string>("Search"));
        Assert.DoesNotContain("42", filter.Sql);
    }

    [Fact]
    public async Task FilesAreLinkedOnlyToMessagesThatHaveSomeAndOnlyFromTheirUploader()
    {
        // Without files there is nothing to run, so the missing transaction does not matter.
        await CustomerTicketAttachmentSql.LinkPendingAsync(null!, [], 1, 2, 3, CustomerTicketSenderTypes.Customer, 4, isInternal: false, CancellationToken.None);
        var customer = CustomerTicketAttachmentSql.LinkPendingSql(CustomerTicketSenderTypes.Customer, isInternal: false);
        Assert.Contains("UploadedByType = 'customer'", customer);
        Assert.Contains("AND CustomerId = @UploaderId", customer);
        Assert.Contains("IsInternal = 0", customer);
        var note = CustomerTicketAttachmentSql.LinkPendingSql(CustomerTicketSenderTypes.Operations, isInternal: true);
        Assert.Contains("AND UploadedByUserId = @UploaderId", note);
        Assert.Contains("IsInternal = 1", note);
    }
}
