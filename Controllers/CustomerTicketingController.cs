using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using TaskRite.Api.Application.CustomerTicketing;
using TaskRite.Api.Application.CustomerTicketing.Attachments;
using TaskRite.Api.Application.CustomerTicketing.Models;

namespace TaskRite.Api.Controllers;

/// <summary>Customer tickets, customers and ticket files for the operations team of a product.</summary>
[ApiController]
[Authorize]
[Route("api/products/{productId:int}/customer-ticketing")]
public sealed class CustomerTicketingController : ControllerBase
{
    private readonly ICustomerTicketingService _customerTicketingService;
    private readonly ICustomerTicketCustomerService _customerService;

    public CustomerTicketingController(ICustomerTicketingService customerTicketingService, ICustomerTicketCustomerService customerService)
    {
        _customerTicketingService = customerTicketingService;
        _customerService = customerService;
    }

    [HttpGet("report")]
    public async Task<IActionResult> GetReport([FromRoute] int productId, CancellationToken cancellationToken)
    {
        var result = await _customerTicketingService.GetReportAsync(productId, cancellationToken);
        return this.ToTicketingResult(result);
    }

    [HttpPost("customers")]
    public async Task<IActionResult> CreateCustomer([FromRoute] int productId, [FromBody] CreateCustomerTicketCustomerRequest request, CancellationToken cancellationToken)
    {
        var result = await _customerService.CreateCustomerAsync(productId, request, cancellationToken);
        return this.ToTicketingResult(result);
    }

    [HttpPost("customers/{customerId:int}/regenerate-link")]
    public async Task<IActionResult> RegenerateLink([FromRoute] int productId, [FromRoute] int customerId, CancellationToken cancellationToken)
    {
        var result = await _customerService.RenewPortalLinkAsync(productId, customerId, cancellationToken);
        return this.ToTicketingResult(result);
    }

    [HttpPost("customers/{customerId:int}/portal-link")]
    public async Task<IActionResult> GeneratePortalLink([FromRoute] int productId, [FromRoute] int customerId, CancellationToken cancellationToken)
    {
        var result = await _customerService.RenewPortalLinkAsync(productId, customerId, cancellationToken);
        return this.ToTicketingResult(result);
    }

    [HttpPost("customers/{customerId:int}/portal-link/email")]
    public async Task<IActionResult> SendPortalLinkEmail([FromRoute] int productId, [FromRoute] int customerId, [FromBody] SendCustomerPortalLinkEmailRequest request, CancellationToken cancellationToken)
    {
        var result = await _customerService.SendPortalLinkEmailAsync(productId, customerId, request, cancellationToken);
        return this.ToTicketingResult(result);
    }

    [HttpPost("tickets/{ticketId:int}/messages")]
    public async Task<IActionResult> SendOperationsMessage([FromRoute] int productId, [FromRoute] int ticketId, [FromBody] CreateTicketMessageRequest request, CancellationToken cancellationToken)
    {
        var result = await _customerTicketingService.SendOperationsMessageAsync(productId, ticketId, OperatorName, request, cancellationToken);
        return this.ToTicketingResult(result);
    }

    [HttpPut("tickets/{ticketId:int}")]
    public async Task<IActionResult> UpdateTicket([FromRoute] int productId, [FromRoute] int ticketId, [FromBody] UpdateCustomerTicketRequest request, CancellationToken cancellationToken)
    {
        var result = await _customerTicketingService.UpdateTicketAsync(productId, ticketId, request, cancellationToken);
        return this.ToTicketingResult(result);
    }

    [HttpGet("desk/summary")]
    public async Task<IActionResult> GetDeskSummary([FromRoute] int productId, CancellationToken cancellationToken)
    {
        var result = await _customerTicketingService.GetDeskSummaryAsync(productId, cancellationToken);
        return this.ToTicketingResult(result);
    }

    [HttpGet("desk/tickets")]
    public async Task<IActionResult> ListDeskTickets([FromRoute] int productId, [FromQuery] CustomerDeskTicketQuery query, CancellationToken cancellationToken)
    {
        var result = await _customerTicketingService.ListDeskTicketsAsync(productId, query, cancellationToken);
        return this.ToTicketingResult(result);
    }

    // Shareable desk links (?ticket=7KQ2M9XD) and notifications resolve tickets by reference, not by database id.
    [HttpGet("desk/tickets/by-key/{ticketKey}")]
    public async Task<IActionResult> GetDeskTicketByKey([FromRoute] int productId, [FromRoute] string ticketKey, CancellationToken cancellationToken)
    {
        var result = await _customerTicketingService.GetDeskTicketByKeyAsync(productId, ticketKey, cancellationToken);
        return this.ToTicketingResult(result);
    }

    [HttpGet("desk/tickets/{ticketId:int}")]
    public async Task<IActionResult> GetDeskTicket([FromRoute] int productId, [FromRoute] int ticketId, CancellationToken cancellationToken)
    {
        var result = await _customerTicketingService.GetDeskTicketAsync(productId, ticketId, cancellationToken);
        return this.ToTicketingResult(result);
    }

    [HttpGet("desk/customers")]
    public async Task<IActionResult> ListDeskCustomers([FromRoute] int productId, [FromQuery] CustomerDeskCustomerQuery query, CancellationToken cancellationToken)
    {
        var result = await _customerService.ListDeskCustomersAsync(productId, query, cancellationToken);
        return this.ToTicketingResult(result);
    }

    [HttpPut("tickets/{ticketId:int}/assignee")]
    public async Task<IActionResult> AssignTicket([FromRoute] int productId, [FromRoute] int ticketId, [FromBody] AssignCustomerTicketRequest request, CancellationToken cancellationToken)
    {
        var result = await _customerTicketingService.AssignTicketAsync(productId, ticketId, request, cancellationToken);
        return this.ToTicketingResult(result);
    }

    [HttpPost("tickets/{ticketId:int}/notes")]
    public async Task<IActionResult> AddInternalNote([FromRoute] int productId, [FromRoute] int ticketId, [FromBody] CreateInternalNoteRequest request, CancellationToken cancellationToken)
    {
        var result = await _customerTicketingService.AddInternalNoteAsync(productId, ticketId, OperatorName, request, cancellationToken);
        return this.ToTicketingResult(result);
    }

    [HttpPost("tickets/{ticketId:int}/read")]
    public async Task<IActionResult> MarkTicketRead([FromRoute] int productId, [FromRoute] int ticketId, CancellationToken cancellationToken)
    {
        var result = await _customerTicketingService.MarkTicketReadAsync(productId, ticketId, cancellationToken);
        return this.ToTicketingResult(result);
    }

    [HttpPut("customers/{customerId:int}")]
    public async Task<IActionResult> UpdateCustomer([FromRoute] int productId, [FromRoute] int customerId, [FromBody] UpdateCustomerTicketCustomerRequest request, CancellationToken cancellationToken)
    {
        var result = await _customerService.UpdateCustomerAsync(productId, customerId, request, cancellationToken);
        return this.ToTicketingResult(result);
    }

    [HttpGet("attachments/policy")]
    public async Task<IActionResult> GetAttachmentPolicy([FromRoute] int productId, [FromServices] ICustomerTicketAttachmentService attachments, CancellationToken cancellationToken)
    {
        return this.ToTicketingResult(await attachments.GetOperationsPolicyAsync(productId, cancellationToken));
    }

    [HttpPost("tickets/{ticketId:int}/attachments")]
    [Consumes("multipart/form-data")]
    [RequestSizeLimit(CustomerTicketAttachmentHttp.RequestLimit)]
    [RequestFormLimits(MultipartBodyLengthLimit = CustomerTicketAttachmentHttp.RequestLimit)]
    public async Task<IActionResult> UploadAttachment([FromRoute] int productId, [FromRoute] int ticketId, [FromForm] IFormFile? file,
        [FromServices] ICustomerTicketAttachmentService attachments, CancellationToken cancellationToken)
    {
        if (file == null || file.Length == 0)
            return BadRequest(new { message = CustomerTicketAttachmentRules.ErrorEmpty });
        var upload = await CustomerTicketAttachmentHttp.ToUploadAsync(file, cancellationToken);
        return this.ToTicketingResult(await attachments.UploadForOperationsAsync(productId, ticketId, upload, cancellationToken));
    }

    [HttpGet("attachments/{key}")]
    public async Task<IActionResult> DownloadAttachment([FromRoute] int productId, [FromRoute] string key, [FromServices] ICustomerTicketAttachmentService attachments, CancellationToken cancellationToken)
    {
        var result = await attachments.DownloadForOperationsAsync(productId, key, cancellationToken);
        return result.Succeeded && result.Value != null ? CustomerTicketAttachmentHttp.File(this, result.Value) : this.ToTicketingError(result);
    }

    [HttpDelete("attachments/{key}")]
    public async Task<IActionResult> DeleteAttachment([FromRoute] int productId, [FromRoute] string key, [FromServices] ICustomerTicketAttachmentService attachments, CancellationToken cancellationToken)
    {
        return this.ToTicketingResult(await attachments.DeleteForOperationsAsync(productId, key, cancellationToken));
    }

    [HttpGet("settings")]
    public async Task<IActionResult> GetSettings([FromRoute] int productId, CancellationToken cancellationToken)
    {
        var result = await _customerTicketingService.GetSettingsAsync(productId, cancellationToken);
        return this.ToTicketingResult(result);
    }

    [HttpPut("settings")]
    public async Task<IActionResult> UpdateSettings([FromRoute] int productId, [FromBody] UpdateCustomerTicketSettingsRequest request, CancellationToken cancellationToken)
    {
        var result = await _customerTicketingService.UpdateSettingsAsync(productId, request, cancellationToken);
        return this.ToTicketingResult(result);
    }

    [HttpPut("customers/{customerId:int}/status")]
    public async Task<IActionResult> SetCustomerStatus([FromRoute] int productId, [FromRoute] int customerId, [FromBody] SetCustomerTicketCustomerStatusRequest request, CancellationToken cancellationToken)
    {
        var result = await _customerService.SetCustomerStatusAsync(productId, customerId, request, cancellationToken);
        return this.ToTicketingResult(result);
    }

    /// <summary>Shown on replies of users without a profile name.</summary>
    private string OperatorName => User.FindFirstValue(ClaimTypes.Name) ?? User.FindFirstValue("username") ?? "Operations";
}
