using Microsoft.Extensions.Logging;
using TaskRite.Api.Application.Common;
using TaskRite.Api.Application.CustomerTicketing.Models;
using TaskRite.Api.Application.Messaging.Contracts;
using TaskRite.Api.Application.Messaging.Dispatching;

namespace TaskRite.Api.Application.CustomerTicketing;

/// <summary>E-mails to the external customer of a ticket. Customers without a contact address are skipped.</summary>
public sealed class CustomerTicketEmailNotifier
{
    private readonly ICustomerTicketCustomerRepository _customers;
    private readonly IEmailDispatcher _emailDispatcher;
    private readonly ILogger<CustomerTicketEmailNotifier> _logger;

    public CustomerTicketEmailNotifier(ICustomerTicketCustomerRepository customers, IEmailDispatcher emailDispatcher, ILogger<CustomerTicketEmailNotifier> logger)
    {
        _customers = customers;
        _emailDispatcher = emailDispatcher;
        _logger = logger;
    }

    public Task SendPortalLinkAsync(CustomerTicketCustomerDto customer, string portalUrl, CancellationToken cancellationToken)
        => SendAsync(customer, "Your TaskRite support portal access is ready", CustomerTicketEmailTemplates.PortalLink(customer, portalUrl), cancellationToken);

    public Task AnnounceOperationsReplyAsync(int productId, CustomerTicketDetailDto ticket, string responderName, string messageBody)
        => AnnounceAsync(productId, ticket, "New reply to your support ticket",
            customer => CustomerTicketEmailTemplates.OperationsReply(customer, ticket, responderName, messageBody));

    public Task AnnounceStatusChangeAsync(int productId, CustomerTicketDetailDto ticket, string? oldStatus)
        => AnnounceAsync(productId, ticket, "The status of your support ticket changed",
            customer => CustomerTicketEmailTemplates.StatusChanged(customer, ticket, oldStatus, ticket.Status));

    /// <summary>
    /// Mails a change that is already saved. A failure is logged and marked on the ticket instead of thrown: an error
    /// response would make the agent send the same reply again. An agent who closes the page does not stop the mail.
    /// </summary>
    private async Task AnnounceAsync(int productId, CustomerTicketDetailDto ticket, string title, Func<CustomerTicketCustomerDto, string> buildBody)
    {
        try
        {
            var customer = await FindReachableCustomerAsync(productId, ticket, CancellationToken.None);
            if (customer != null)
                await SendAsync(customer, $"{title} - {CustomerTicketReference.WithSubject(ticket.Reference, ticket.Subject)}", buildBody(customer), CancellationToken.None);
        }
        catch (Exception error)
        {
            ticket.EmailDeliveryFailed = true;
            _logger.LogWarning("Customer ticket email failed. ProductId={ProductId} TicketId={TicketId} FailureType={FailureType}", productId, ticket.Id, FailureCode.Of(error));
        }
    }

    private async Task<CustomerTicketCustomerDto?> FindReachableCustomerAsync(int productId, CustomerTicketDetailDto ticket, CancellationToken cancellationToken)
    {
        var customer = await _customers.GetCustomerAsync(productId, ticket.CustomerId, cancellationToken);
        return string.IsNullOrWhiteSpace(customer?.ContactEmail) ? null : customer;
    }

    private Task SendAsync(CustomerTicketCustomerDto customer, string subject, string body, CancellationToken cancellationToken)
        => _emailDispatcher.DispatchAsync(new SendEmailMessage
        {
            To = customer.ContactEmail,
            Subject = subject,
            Body = body,
            IsHtml = true
        }, cancellationToken);
}
