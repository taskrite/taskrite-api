using System.Text.Json;
using Dapper;
using TaskRite.Api.Application.Billing;
using TaskRite.Api.Application.Common;
using TaskRite.Api.Application.CustomerTicketing;
using TaskRite.Api.Application.CustomerTicketing.Attachments;
using TaskRite.Api.Application.CustomerTicketing.Models;
using TaskRite.Api.Infrastructure.Billing;
using TaskRite.Api.Infrastructure.Common.Sql;
using TaskRite.Api.Infrastructure.CustomerTicketing;
using TaskRite.Api.Infrastructure.Licensing;

namespace TaskRite.Api.DatabaseTests;

[Collection(DatabaseCollection.Name)]
public sealed class CustomerTicketingTests(TestDatabase test)
{
    private readonly CustomerTicketCustomerRepository _customers = new(test.Configuration);
    private readonly CustomerTicketPortalRepository _portal = new(test.Configuration);
    private readonly CustomerTicketingRepository _desk = new(test.Configuration);
    private readonly CustomerTicketAttachmentRepository _files = new(test.Configuration);

    private sealed record Customer(int Id, string AccessKey)
    {
        public string Hash => CustomerPortalAccessKey.Hash(AccessKey);
    }

    private async Task<Customer> CustomerAsync(TestProduct product, string company = "Acme", string contact = "Grace Hopper")
    {
        var key = CustomerPortalAccessKey.Create();
        var id = await _customers.CreateCustomerAsync(product.Id, product.OwnerUserId,
            new() { CompanyName = company, ContactName = contact, ContactEmail = "customer@example.test" }, CustomerPortalAccessKey.Hash(key));
        return new(id, key);
    }

    private async Task<CustomerTicketDetailDto> TicketAsync(Customer customer, string subject = "Broken", string priority = "medium", params string[] files)
        => (await _portal.CreatePortalTicketAsync(
            customer.Hash,
            new() { Subject = subject, Description = "Details of " + subject, Priority = priority, AttachmentKeys = [.. files] }))!;

    private async Task<string> FileAsync(TestProduct product, Customer customer, int? ticketId = null, int? operationsUser = null)
    {
        var key = CustomerTicketAttachmentRules.NewKey();
        await _files.InsertAsync(new()
        {
            Key = key,
            ProductId = product.Id,
            CustomerId = customer.Id,
            TicketId = ticketId,
            CdnFileId = 1,
            Name = "a.pdf",
            MimeType = "application/pdf",
            Size = 3_000_000_000,
            UploadedByType = operationsUser == null ? CustomerTicketSenderTypes.Customer : CustomerTicketSenderTypes.Operations,
            UploadedByUserId = operationsUser
        });
        return key;
    }

    private Task<string?> StatusAsync(int ticketId) => test.Data.ScalarAsync<string>("SELECT Status FROM dbo.CustomerTickets WHERE Id = @ticketId", new { ticketId });

    private Task<int> MessagesAsync(int ticketId) => test.Data.ScalarAsync<int>("SELECT COUNT(*) FROM dbo.CustomerTicketMessages WHERE TicketId = @ticketId", new { ticketId });

    [Fact]
    public async Task Customer_never_reaches_the_tickets_of_another_customer()
    {
        var product = await test.Data.ProductAsync();
        var mine = await CustomerAsync(product, "Mine");
        var theirs = await CustomerAsync(product, "Theirs");
        var elsewhere = await CustomerAsync(await test.Data.ProductAsync(), "Elsewhere");
        var own = await TicketAsync(mine, "Own");
        var hidden = await TicketAsync(theirs, "Hidden");
        var foreign = await TicketAsync(elsewhere, "Foreign");

        Assert.Equal([own.Id], (await _portal.GetPortalSessionAsync(mine.Hash))!.tickets.Select(ticket => ticket.Id));
        Assert.Equal(1, (await _portal.GetPortalCustomerAsync(mine.Hash))!.TotalTicketCount);
        Assert.Equal(own.Id, await _portal.FindPortalTicketIdByCodeAsync(mine.Hash, CustomerTicketReference.TryExtractCode(own.Reference)!));
        foreach (var other in new[] { hidden, foreign })
        {
            Assert.Null(await _portal.GetPortalTicketAsync(mine.Hash, other.Id));
            Assert.Null(await _portal.FindPortalTicketIdByCodeAsync(mine.Hash, CustomerTicketReference.TryExtractCode(other.Reference)!));
            Assert.Null(await _portal.AddPortalMessageAsync(mine.Hash, other.Id, new() { MessageBody = "Intruder" }));
            Assert.Null(await _portal.SetPortalTicketStatusAsync(mine.Hash, other.Id, "resolved", "event:customer-resolved"));
            Assert.Equal("open", await StatusAsync(other.Id));
            Assert.Equal(1, await MessagesAsync(other.Id));
        }
        // An operator of one product does not reach the other product either.
        Assert.Null(await _desk.GetTicketAsync(product.Id, foreign.Id));
        Assert.Null(await _desk.GetDeskTicketAsync(product.Id, foreign.Id));
        Assert.Null(await _desk.AddOperationsMessageAsync(product.Id, foreign.Id, product.OwnerUserId, "x", new() { MessageBody = "x", Status = "open" }));
        Assert.False(await _desk.AddInternalMessageAsync(product.Id, foreign.Id, product.OwnerUserId, "x", "operations", "x"));
        Assert.False(await _desk.AddPublicSystemMessageAsync(product.Id, foreign.Id, "x"));
        Assert.False(await _desk.AssignTicketAsync(product.Id, foreign.Id, product.OwnerUserId, product.OwnerUserId));
        Assert.False(await _desk.MarkTicketReadAsync(product.Id, foreign.Id));
        Assert.Null(await _desk.UpdateTicketAsync(product.Id, foreign.Id, product.OwnerUserId, new() { Status = "closed" }));
        Assert.Equal(1, await MessagesAsync(foreign.Id));
    }

    [Fact]
    public async Task Customer_never_sees_internal_notes_and_files()
    {
        var product = await test.Data.ProductAsync();
        var customer = await CustomerAsync(product);
        var ticket = await TicketAsync(customer);
        var secret = await FileAsync(product, customer, ticket.Id, product.OwnerUserId);
        var shared = await FileAsync(product, customer, ticket.Id, product.OwnerUserId);
        Assert.True(await _desk.AddInternalMessageAsync(product.Id, ticket.Id, product.OwnerUserId, "x", "operations", "SECRET note", attachmentKeys: [secret]));
        var answered = (await _desk.AddOperationsMessageAsync(
            product.Id,
            ticket.Id,
            product.OwnerUserId,
            "x",
            new() { MessageBody = "Public answer", Status = "waiting-on-customer", AttachmentKeys = [shared] }))!;
        Assert.Equal(3, answered.Messages.Count);

        var session = (await _portal.GetPortalSessionAsync(customer.Hash))!;
        var opened = (await _portal.GetPortalTicketAsync(customer.Hash, ticket.Id))!;
        var replied = (await _portal.AddPortalMessageAsync(customer.Hash, ticket.Id, new() { MessageBody = "Thanks" }))!;
        Assert.Equal(["Details of Broken", "Public answer"], opened.Messages.Select(message => message.MessageBody));
        Assert.Equal((2, 3), (opened.MessageCount, replied.MessageCount));
        foreach (var seen in new[] { session.tickets.Single(), opened, replied })
        {
            Assert.DoesNotContain("SECRET", JsonSerializer.Serialize(seen));
            Assert.Equal([shared], seen.Messages.SelectMany(message => message.Attachments).Select(file => file.Key));
        }
        // The time of a note would also tell the customer that there is one.
        await test.Data.ExecuteAsync("UPDATE dbo.CustomerTicketMessages SET CreatedAt = '2090-01-01' WHERE TicketId = @Id AND IsInternal = 1", new { ticket.Id });
        Assert.True((await _portal.GetPortalCustomerAsync(customer.Hash))!.LastMessageAt < new DateTime(2090, 1, 1));

        var desk = (await _desk.GetDeskTicketAsync(product.Id, ticket.Id))!;
        Assert.Equal([secret], desk.Messages.Single(message => message.IsInternal).Attachments.Select(file => file.Key));
        Assert.Equal("Ada Lovelace", desk.Messages.Single(message => message.IsInternal).SenderName);
        Assert.Equal("Acme", desk.Customer!.CompanyName);
    }

    [Fact]
    public async Task Files_are_linked_only_for_their_uploader_and_only_once()
    {
        var product = await test.Data.ProductAsync();
        var mine = await CustomerAsync(product);
        var theirs = await CustomerAsync(product);
        var own = await FileAsync(product, mine);
        var foreign = await FileAsync(product, theirs);
        Assert.True(await _files.IsAvailableAsync());
        Assert.Equal(product.OwnerUserId, await _files.GetProductActorUserIdAsync(product.Id));
        AttachmentLinkScope Scope(Customer customer) => new(product.Id, customer.Id, 0, CustomerTicketSenderTypes.Customer, null);
        Assert.Equal(1, await _files.CountLinkableAsync([own, foreign], Scope(mine)));
        Assert.Equal(1, await _files.CountPendingAsync(product.Id, mine.Id, CustomerTicketSenderTypes.Customer));

        var tickets = await Task.WhenAll(Enumerable.Range(0, 4).Select(i => Task.Run(() => TicketAsync(mine, "Parallel " + i, "medium", own, foreign))));
        Assert.Equal([own], tickets.SelectMany(ticket => ticket.Messages).SelectMany(message => message.Attachments).Select(file => file.Key));
        Assert.Equal(4, tickets.Select(ticket => ticket.Reference).Distinct().Count());
        Assert.Null((await _files.GetByKeyAsync(foreign))!.MessageId);
        var linked = (await _files.GetByKeyAsync(own))!;
        Assert.Equal((mine.Id, 3_000_000_000L, false), (linked.CustomerId, linked.Size, linked.IsInternal));
        Assert.Equal(0, await _files.CountLinkableAsync([own], Scope(mine)));
        await _files.SoftDeleteAsync(linked.Id);
        Assert.Null(await _files.GetByKeyAsync(own));
        // Uploads older than a day no longer count as pending.
        await test.Data.ExecuteAsync("UPDATE dbo.CustomerTicketAttachments SET CreatedAt = '2020-01-01' WHERE PublicKey = @foreign", new { foreign });
        Assert.Equal(0, await _files.CountPendingAsync(product.Id, theirs.Id, CustomerTicketSenderTypes.Customer));
    }

    [Theory]
    [InlineData("renewed")]
    [InlineData("disabled")]
    [InlineData("product deleted")]
    public async Task Withdrawn_portal_link_stops_a_waiting_write(string change)
    {
        var product = await test.Data.ProductAsync();
        var customer = await CustomerAsync(product);
        var ticket = await TicketAsync(customer);
        await using var connection = await test.OpenAsync();
        await using var transaction = await connection.BeginTransactionAsync();
        await connection.ExecuteAsync(change switch
        {
            "renewed" => "UPDATE dbo.CustomerTicketCustomers SET AccessKeyHash = @hash WHERE Id = @customerId",
            "disabled" => "UPDATE dbo.CustomerTicketCustomers SET IsActive = 0 WHERE Id = @customerId",
            _ => "UPDATE dbo.Products SET Deleted_At = '2026-01-01' WHERE ID = @productId"
        }, new { hash = CustomerPortalAccessKey.Hash(CustomerPortalAccessKey.Create()), customerId = customer.Id, productId = product.Id }, transaction);

        var pending = _portal.AddPortalMessageAsync(customer.Hash, ticket.Id, new() { MessageBody = "Late" });
        Assert.NotSame(pending, await Task.WhenAny(pending, Task.Delay(300)));
        await transaction.CommitAsync();
        Assert.Null(await pending.WaitAsync(TimeSpan.FromSeconds(15)));
        Assert.Equal(1, await MessagesAsync(ticket.Id));
    }

    [Fact]
    public async Task Portal_link_cannot_be_renewed_during_a_write()
    {
        var product = await test.Data.ProductAsync();
        var customer = await CustomerAsync(product);
        var ticket = await TicketAsync(customer);
        await using var connection = await test.OpenAsync();
        await using var transaction = await connection.BeginTransactionAsync();
        await connection.ExecuteAsync("UPDATE dbo.CustomerTickets SET UpdatedAt = UpdatedAt WHERE Id = @Id", new { ticket.Id }, transaction);

        var write = _portal.AddPortalMessageAsync(customer.Hash, ticket.Id, new() { MessageBody = "In time" });
        Assert.NotSame(write, await Task.WhenAny(write, Task.Delay(300)));
        var renewal = _customers.UpdateCustomerAccessKeyAsync(product.Id, customer.Id, product.OwnerUserId, CustomerPortalAccessKey.Hash(CustomerPortalAccessKey.Create()));
        Assert.NotSame(renewal, await Task.WhenAny(renewal, Task.Delay(300)));
        await transaction.CommitAsync();
        Assert.NotNull(await write);
        Assert.True(await renewal);
        Assert.Null(await _portal.GetPortalCustomerAsync(customer.Hash));
    }

    [Theory]
    [InlineData("answer")]
    [InlineData("note")]
    [InlineData("customer")]
    [InlineData("status")]
    public async Task Messages_wait_for_the_removal_of_their_ticket(string kind)
    {
        var product = await test.Data.ProductAsync();
        var customer = await CustomerAsync(product);
        var ticket = await TicketAsync(customer);
        await using var connection = await test.OpenAsync();
        await using var transaction = await connection.BeginTransactionAsync();
        await connection.ExecuteAsync("UPDATE dbo.CustomerTickets SET IsDeleted = 1 WHERE Id = @Id", new { ticket.Id }, transaction);
        async Task<bool> Write() => kind switch
        {
            "answer" => await _desk.AddOperationsMessageAsync(product.Id, ticket.Id, product.OwnerUserId, "x", new() { MessageBody = "x", Status = "open" }) != null,
            "note" => await _desk.AddInternalMessageAsync(product.Id, ticket.Id, product.OwnerUserId, "x", "operations", "x"),
            "customer" => await _portal.AddPortalMessageAsync(customer.Hash, ticket.Id, new() { MessageBody = "x" }) != null,
            _ => await _portal.SetPortalTicketStatusAsync(customer.Hash, ticket.Id, "resolved", "event:customer-resolved") != null
        };
        var pending = Write();
        Assert.NotSame(pending, await Task.WhenAny(pending, Task.Delay(300)));
        await transaction.CommitAsync();
        Assert.False(await pending.WaitAsync(TimeSpan.FromSeconds(15)));
        Assert.Equal(1, await MessagesAsync(ticket.Id));
    }

    [Fact]
    public async Task Parallel_messages_are_all_counted_and_status_changes_happen_once()
    {
        var product = await test.Data.ProductAsync();
        var customer = await CustomerAsync(product);
        var ticket = await TicketAsync(customer);
        await Task.WhenAll(Enumerable.Range(0, 8).Select(i => Task.Run(() => _portal.AddPortalMessageAsync(customer.Hash, ticket.Id, new() { MessageBody = "m" + i }))));
        var detail = (await _desk.GetTicketAsync(product.Id, ticket.Id))!;
        Assert.Equal((9, 9, "waiting-on-operations"), (detail.Messages.Count, detail.UnreadForOperationsCount, detail.Status));

        await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => Task.Run(() => _portal.SetPortalTicketStatusAsync(customer.Hash, ticket.Id, "resolved", "event:customer-resolved"))));
        Assert.Equal(10, await MessagesAsync(ticket.Id));
        Assert.Equal("resolved", await StatusAsync(ticket.Id));
        Assert.Equal("open", (await _portal.AddPortalMessageAsync(customer.Hash, ticket.Id, new() { MessageBody = "Again" }))!.Status);
    }

    [Fact]
    public async Task Session_shows_the_latest_messages_of_each_ticket()
    {
        var customer = await CustomerAsync(await test.Data.ProductAsync());
        var busy = await TicketAsync(customer, "Busy");
        var quiet = await TicketAsync(customer, "Quiet");
        await test.Data.ExecuteAsync($"""
            INSERT INTO dbo.CustomerTicketMessages (TicketId, SenderType, SenderName, MessageBody, IsDeleted, CreatedAt)
            VALUES {string.Join(",", Enumerable.Range(1, 40).Select(i => $"(@Id, 'customer', 'Grace', 'm{i}', 0, '2090-01-01')"))}
            """, new { busy.Id });
        var tickets = (await _portal.GetPortalSessionAsync(customer.Hash))!.tickets.ToDictionary(ticket => ticket.Id);
        Assert.Equal(Enumerable.Range(11, 30).Select(i => "m" + i), tickets[busy.Id].Messages.Select(message => message.MessageBody));
        Assert.Equal(41, tickets[busy.Id].MessageCount);
        Assert.Equal("Details of Quiet", Assert.Single(tickets[quiet.Id].Messages).MessageBody);
    }

    [Fact]
    public async Task Desk_counts_lists_and_report_match_hand_computed_values()
    {
        var product = await test.Data.ProductAsync();
        var first = await CustomerAsync(product, "100%_Co", "İpek Şen");
        var second = await CustomerAsync(product, "Beta");
        Assert.True(await _customers.SetCustomerActiveAsync(product.Id, second.Id, product.OwnerUserId, true));
        var open = await TicketAsync(first, "One", "critical");
        var waiting = await TicketAsync(first, "Two", "low");
        var done = await TicketAsync(second, "Three", "high");
        await _desk.AddOperationsMessageAsync(product.Id, waiting.Id, product.OwnerUserId, "x", new() { MessageBody = "An\nanswer", Status = "waiting-on-customer" });
        await _desk.AddInternalMessageAsync(product.Id, waiting.Id, product.OwnerUserId, "x", "operations", "note");
        await _desk.AssignTicketAsync(product.Id, waiting.Id, product.OwnerUserId, product.OwnerUserId);
        Assert.Equal(
            ("closed", "critical"),
            await _desk.UpdateTicketAsync(product.Id, done.Id, product.OwnerUserId, new() { Status = "closed", Priority = "critical" }) is { } closed
                ? (closed.Status, closed.Priority)
                : default);
        await _desk.MarkTicketReadAsync(product.Id, done.Id);
        foreach (var (ticket, day) in new[] { (open, 1), (waiting, 2), (done, 3) })
            await test.Data.ExecuteAsync("UPDATE dbo.CustomerTickets SET LastMessageAt = @at WHERE Id = @Id", new { ticket.Id, at = new DateTime(2026, 5, day) });
        Assert.Equal(product.OwnerUserId, await _portal.GetTicketAssigneeAsync(product.Id, waiting.Id));

        var summary = await _desk.GetDeskSummaryAsync(product.Id, product.OwnerUserId);
        Assert.Equal((2, 3, 1, 1, 1, 1, 1), (summary.Open, summary.All, summary.Mine, summary.Unassigned, summary.NeedsReply, summary.WaitingOnCustomer, summary.Resolved));
        Assert.Equal((1, 1, 2, 2), (summary.Unread, summary.CriticalOpen, summary.Customers, summary.ActiveCustomers));
        Assert.Equal(0, (await _desk.GetDeskSummaryAsync((await test.Data.ProductAsync()).Id, product.OwnerUserId)).Open);

        async Task<List<int>> List(string view = "all", string? search = null, string? sort = null, string? priority = null, int? customer = null)
            => (await _desk.ListDeskTicketsAsync(
                product.Id,
                product.OwnerUserId,
                new() { View = view, Search = search, Sort = sort, Priority = priority, CustomerId = customer })).Items
                .Select(item => item.Id)
                .ToList();
        Assert.Equal([done.Id, waiting.Id, open.Id], await List());
        Assert.Equal([open.Id, waiting.Id, done.Id], await List(sort: "oldest"));
        Assert.Equal([done.Id, open.Id, waiting.Id], await List(sort: "priority"));
        Assert.Equal([waiting.Id], await List("mine"));
        Assert.Equal([open.Id], await List("unassigned"));
        Assert.Equal([open.Id], await List("needs-reply"));
        Assert.Equal([waiting.Id], await List("waiting-on-customer"));
        Assert.Equal([done.Id], await List("resolved"));
        Assert.Equal([done.Id, open.Id], await List(priority: "critical"));
        Assert.Equal([done.Id], await List(customer: second.Id));
        Assert.Equal([waiting.Id, open.Id], await List(search: "0%_co"));
        Assert.Equal([waiting.Id, open.Id], await List(search: "ŞEN"));
        Assert.Equal([open.Id], await List(search: open.Reference!.ToLowerInvariant()));
        Assert.Equal([waiting.Id], await List(search: "ANSWER"));

        var page = await _desk.ListDeskTicketsAsync(product.Id, product.OwnerUserId, new() { View = "all", Page = 2, PageSize = 1 });
        var item = Assert.Single(page.Items);
        Assert.Equal((3, waiting.Id, "An answer", "operations", 3), (page.Total, item.Id, item.Preview, item.LastSenderType, item.MessageCount));
        Assert.Equal(waiting.Id, await _desk.FindDeskTicketIdByCodeAsync(product.Id, CustomerTicketReference.TryExtractCode(waiting.Reference)!));

        var report = await _desk.GetReportAsync(product.Id);
        Assert.Equal([done.Id, waiting.Id, open.Id], report.Tickets.Select(ticket => ticket.Id));
        Assert.Equal([1, 3, 1], report.Tickets.Select(ticket => ticket.Messages.Count));
        Assert.Equal(
            "{\"TotalCustomers\":2,\"ActiveCustomers\":2,\"OpenTickets\":2,\"WaitingOnOperations\":0,\"WaitingOnCustomer\":1,\"ResolvedTickets\":0}",
            JsonSerializer.Serialize(report.Totals));

        Assert.True(await _customers.UpdateCustomerAsync(
            product.Id,
            second.Id,
            product.OwnerUserId,
            new() { CompanyName = "Gamma", ContactName = "Lin", ContactEmail = "lin@example.test", Notes = "n" }));
        Assert.True(await _customers.SetCustomerActiveAsync(product.Id, second.Id, product.OwnerUserId, false));
        Assert.Equal([first.Id, second.Id], (await _customers.ListDeskCustomersAsync(product.Id, new())).Select(customer => customer.Id));
        Assert.Equal([first.Id], (await _customers.ListDeskCustomersAsync(product.Id, new() { IncludeInactive = false })).Select(customer => customer.Id));
        Assert.Equal([second.Id], (await _customers.ListDeskCustomersAsync(product.Id, new() { Search = "GAMMA" })).Select(customer => customer.Id));
        Assert.Equal(
            ("Gamma", "n", 1, 0),
            await _customers.GetCustomerAsync(product.Id, second.Id) is { } saved ? (saved.CompanyName, saved.Notes!, saved.TotalTicketCount, saved.OpenTicketCount) : default);
        Assert.Null(await _portal.GetPortalSessionAsync(second.Hash));
    }

    [Fact]
    public async Task First_prefix_saved_by_parallel_requests_is_one_row_and_changes_references()
    {
        var product = await test.Data.ProductAsync();
        Assert.Equal(CustomerTicketReference.DefaultPrefix, (await _desk.GetSettingsAsync(product.Id)).TicketPrefix);
        await Task.WhenAll(Enumerable.Range(0, 8).Select(i => Task.Run(() => _desk.SaveTicketPrefixAsync(product.Id, product.OwnerUserId, "AB" + i))));
        Assert.StartsWith("AB", (await _desk.GetSettingsAsync(product.Id)).TicketPrefix);
        await _desk.SaveTicketPrefixAsync(product.Id, product.OwnerUserId, "HELP");
        Assert.StartsWith("HELP", (await TicketAsync(await CustomerAsync(product))).Reference);
        Assert.StartsWith("HELP", (await _desk.GetSettingsAsync(product.Id)).SampleReference);
    }

    [Fact]
    public async Task Portal_needs_the_plan_feature_of_the_products_account()
    {
        var product = await test.Data.ProductAsync();
        var customer = await CustomerAsync(product);
        var billing = new BillingService(null!, new SaasEntitlementService(test.Configuration), new BillingRepository(test.Configuration), test.Configuration);
        var portal = new CustomerTicketPortalService(_portal, new CustomerPortalAccess(_portal, billing), null, _files);
        Assert.False((await portal.CreateTicketAsync(customer.AccessKey, new() { Subject = "a", Description = "b" })).Succeeded);

        await test.Data.SubscribeAsync(product.AccountId, (CustomerTicketOperationsAccess.FeatureKey, null));
        var other = await CustomerAsync(product);
        var ticket = (await portal.CreateTicketAsync(customer.AccessKey, new() { Subject = "a", Description = "b" })).Value!;
        Assert.True((await portal.SendMessageAsync(customer.AccessKey, ticket.Id, new() { MessageBody = "c" })).Succeeded);
        Assert.Equal(OperationErrorType.NotFound, (await portal.SendMessageAsync(other.AccessKey, ticket.Id, new() { MessageBody = "c" })).ErrorType);
        Assert.Equal(OperationErrorType.NotFound, (await portal.GetTicketAsync(other.AccessKey, ticket.Id)).ErrorType);
        Assert.Equal(OperationErrorType.NotFound, (await portal.ResolveTicketAsync(other.AccessKey, ticket.Id)).ErrorType);
        var foreignFile = await FileAsync(product, customer);
        Assert.False((await portal.CreateTicketAsync(other.AccessKey, new() { Subject = "a", Description = "b", AttachmentKeys = [foreignFile] })).Succeeded);
    }
}
