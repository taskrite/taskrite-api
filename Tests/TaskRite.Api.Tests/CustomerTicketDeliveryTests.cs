using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using TaskRite.Api.Application.Billing;
using TaskRite.Api.Application.Billing.Models;
using TaskRite.Api.Application.Common;
using TaskRite.Api.Application.Common.Interfaces;
using TaskRite.Api.Application.CustomerTicketing;
using TaskRite.Api.Application.CustomerTicketing.Models;
using TaskRite.Api.Application.Messaging.Contracts;
using TaskRite.Api.Application.Messaging.Dispatching;
using Xunit;

namespace TaskRite.Api.Tests;

public sealed class CustomerTicketDeliveryTests
{
    private const string AccessKey = "0123456789abcdef";
    private readonly List<SendEmailMessage> _sent = [];
    private readonly List<string> _systemMessages = [];
    private Exception? _mailFailure;
    private CancellationToken _mailToken;
    private CreateTicketMessageRequest? _savedReply;
    private string _status = "open";

    [Theory]
    [InlineData("https://app.taskrite.test/customer-portal/" + AccessKey)]
    [InlineData("https://APP.taskrite.test:443/customer-portal/" + AccessKey)]
    public async Task The_portal_page_of_the_customer_is_mailed(string url)
    {
        var result = await Customers().SendPortalLinkEmailAsync(10, 20, new() { PortalUrl = url });

        Assert.True(result.Succeeded);
        Assert.Contains("https://app.taskrite.test/customer-portal/" + AccessKey, Assert.Single(_sent).Body);
    }

    [Theory]
    [InlineData("https://evil.test/customer-portal/" + AccessKey)]
    [InlineData("http://app.taskrite.test/customer-portal/" + AccessKey)]
    [InlineData("https://app.taskrite.test:8443/customer-portal/" + AccessKey)]
    [InlineData("https://app.taskrite.test@evil.test/customer-portal/" + AccessKey)]
    [InlineData("https://someone@app.taskrite.test/customer-portal/" + AccessKey)]
    [InlineData("https://app.taskrite.test/customer-portal/another-key")]
    [InlineData("https://app.taskrite.test/customer-portal/")]
    [InlineData("https://app.taskrite.test/login")]
    [InlineData("https://app.taskrite.test/customer-portal/" + AccessKey + "/more")]
    [InlineData("https://app.taskrite.test/customer-portal/" + AccessKey + "?next=https://evil.test")]
    [InlineData("https://app.taskrite.test/customer-portal/" + AccessKey + "#x")]
    [InlineData("javascript:alert(1)")]
    [InlineData("/customer-portal/" + AccessKey)]
    public async Task Any_other_address_is_refused_and_not_mailed(string url)
    {
        var result = await Customers().SendPortalLinkEmailAsync(10, 20, new() { PortalUrl = url });

        Assert.Equal(OperationErrorType.Validation, result.ErrorType);
        Assert.Empty(_sent);
    }

    [Fact]
    public async Task A_saved_reply_succeeds_when_its_mail_fails()
    {
        _mailFailure = new InvalidOperationException("Synthetic mail failure");

        var result = await Tickets().SendOperationsMessageAsync(10, 30, "agent", new() { MessageBody = "Answer" });

        Assert.True(result.Succeeded);
        Assert.True(result.Value!.EmailDeliveryFailed);
        Assert.NotNull(_savedReply);
    }

    [Fact]
    public async Task A_delivered_reply_reports_no_failure()
    {
        var result = await Tickets().SendOperationsMessageAsync(10, 30, "agent", new() { MessageBody = "Answer" });

        Assert.True(result.Succeeded);
        Assert.False(result.Value!.EmailDeliveryFailed);
        Assert.Single(_sent);
    }

    [Fact]
    public async Task A_saved_status_change_succeeds_when_its_mail_fails()
    {
        _mailFailure = new InvalidOperationException("Synthetic mail failure");

        var result = await Tickets().UpdateTicketAsync(10, 30, new() { Status = "resolved" });

        Assert.True(result.Succeeded);
        Assert.True(result.Value!.EmailDeliveryFailed);
        Assert.Equal("event:status:open:resolved", Assert.Single(_systemMessages));
    }

    [Fact]
    public async Task An_agent_who_closes_the_page_does_not_stop_the_mail()
    {
        using var request = new CancellationTokenSource();

        await Tickets().SendOperationsMessageAsync(10, 30, "agent", new() { MessageBody = "Answer" }, request.Token);

        Assert.Single(_sent);
        Assert.False(_mailToken.CanBeCanceled);
    }

    [Theory]
    [InlineData(null, "waiting-on-customer")]
    [InlineData("resolved", "resolved")]
    public async Task A_public_reply_waits_for_the_customer_unless_the_agent_chose_a_status(string? requested, string saved)
    {
        await Tickets().SendOperationsMessageAsync(10, 30, "agent", new() { MessageBody = "Answer", Status = requested });

        Assert.Equal(saved, _savedReply!.Status);
    }

    private CustomerTicketCustomerService Customers() => new(User(), Access(), CustomerRepository(), Emails(),
        new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["App:FrontendBaseUrl"] = "https://app.taskrite.test/" }).Build());

    private CustomerTicketingService Tickets() => new(User(), ProductAccess(), Access(), TicketRepository(), Emails());

    private CustomerTicketEmailNotifier Emails() => new(CustomerRepository(), RemediationProxy.Stub<IEmailDispatcher>((_, args) =>
    {
        if (_mailFailure != null)
            return Task.FromException(_mailFailure);
        _sent.Add((SendEmailMessage)args[0]!);
        _mailToken = args.OfType<CancellationToken>().Single();
        return Task.CompletedTask;
    }), NullLogger<CustomerTicketEmailNotifier>.Instance);

    private ICustomerTicketingRepository TicketRepository() => RemediationProxy.Stub<ICustomerTicketingRepository>((name, args) =>
    {
        switch (name)
        {
            case nameof(ICustomerTicketingRepository.GetTicketAsync):
                return Task.FromResult<CustomerTicketDetailDto?>(Ticket());
            case nameof(ICustomerTicketingRepository.AddOperationsMessageAsync):
                _savedReply = args.OfType<CreateTicketMessageRequest>().Single();
                _status = _savedReply.Status ?? _status;
                return Task.FromResult<CustomerTicketDetailDto?>(Ticket());
            case nameof(ICustomerTicketingRepository.UpdateTicketAsync):
                _status = args.OfType<UpdateCustomerTicketRequest>().Single().Status!;
                return Task.FromResult<CustomerTicketDetailDto?>(Ticket());
            case nameof(ICustomerTicketingRepository.AddPublicSystemMessageAsync):
                _systemMessages.Add((string)args[2]!);
                return Task.FromResult(true);
            default:
                throw new InvalidOperationException(name);
        }
    });

    private CustomerTicketDetailDto Ticket() => new() { Id = 30, CustomerId = 20, Subject = "Synthetic", Status = _status };

    private static ICustomerTicketCustomerRepository CustomerRepository() => RemediationProxy.Stub<ICustomerTicketCustomerRepository>((name, _) =>
        name == nameof(ICustomerTicketCustomerRepository.GetCustomerAsync)
            ? Task.FromResult<CustomerTicketCustomerDto?>(new()
            {
                Id = 20,
                ProductId = 10,
                ContactEmail = "customer@example.invalid",
                AccessKeyHash = CustomerPortalAccessKey.Hash(AccessKey)
            })
            : throw new InvalidOperationException(name));

    private static CustomerTicketOperationsAccess Access() => new(User(), ProductAccess(),
        RemediationProxy.Stub<IBillingService>((_, _) => Task.FromResult(new BillingFeatureCheck(true, CustomerTicketOperationsAccess.FeatureKey, null))));

    private static IProductAccessService ProductAccess() => RemediationProxy.Stub<IProductAccessService>((_, _) => Task.FromResult(true));

    private static ICurrentUserService User() => RemediationProxy.Stub<ICurrentUserService>((name, _) => name switch
    {
        "get_IsAuthenticated" => true,
        "get_UserId" => 7,
        _ => throw new InvalidOperationException(name)
    });
}
