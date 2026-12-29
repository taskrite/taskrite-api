using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using TaskRite.Api.Application.Common;
using TaskRite.Api.Application.Common.Interfaces;
using TaskRite.Api.Application.ProductColumns;
using TaskRite.Api.Application.ProductColumns.Models;
using TaskRite.Api.Controllers;
using TaskRite.Api.Infrastructure.ProductColumns;
using TaskRite.Api.Infrastructure.Realtime;
using TaskRite.Api.Infrastructure.Serialization;
using TaskRite.Api.Tests.TenantRemediation;
using Xunit;

namespace TaskRite.Api.Tests;

public sealed class ProductColumnDeletionTests
{
    [Theory]
    [InlineData(ProductColumnDeleteStatus.DestinationRequired, OperationErrorType.Conflict, "product_column_not_empty")]
    [InlineData(ProductColumnDeleteStatus.DestinationInvalid, OperationErrorType.Validation, "product_column_destination_invalid")]
    [InlineData(ProductColumnDeleteStatus.Denied, OperationErrorType.Forbidden, null)]
    public async Task A_refused_deletion_says_why_and_is_not_published(ProductColumnDeleteStatus status, OperationErrorType error, string? code)
    {
        var result = await Service(new ProductColumnDeleteOutcome(status), Proxy.Forbid<IProductColumnRealtimeNotifier>()).DeleteAsync(1);

        Assert.Equal(error, result.ErrorType);
        Assert.Equal(code, result.Code);
        Assert.Equal(code == null, string.IsNullOrEmpty(result.Message));
    }

    [Fact]
    public async Task The_destination_of_the_request_reaches_the_repository_and_the_result_is_published()
    {
        ProductColumnDeletion? published = null;
        var notifier = Proxy.Create<IProductColumnRealtimeNotifier>((_, args) =>
        {
            published = (ProductColumnDeletion)args![0]!;
            return Task.CompletedTask;
        });
        var deletion = new ProductColumnDeletion(1, 20, 2, [7], []);
        int? destination = null;

        var result = await Service(new(ProductColumnDeleteStatus.Deleted, deletion), notifier, id => destination = id)
            .DeleteAsync(1, new() { DestinationColumnId = 2 });

        Assert.True(result.Succeeded);
        Assert.Equal(2, destination);
        Assert.Same(deletion, published);
    }

    [Theory]
    [InlineData(null, null)]
    [InlineData("""{"destinationColumnId":2}""", 2)]
    [InlineData("{}", null)]
    public async Task The_body_of_the_request_is_optional(string? body, int? expected)
    {
        int? destination = -1;
        var service = Service(new(ProductColumnDeleteStatus.DestinationRequired), Proxy.Forbid<IProductColumnRealtimeNotifier>(), id => destination = id);
        await using var app = await StartAsync(service);
        using var client = new HttpClient(new HttpClientHandler { UseProxy = false }) { BaseAddress = new Uri(app.Urls.Single()) };
        using var request = new HttpRequestMessage(HttpMethod.Delete, "/api/productcolumns/1");
        if (body != null)
            request.Content = new StringContent(body, Encoding.UTF8, "application/json");

        using var response = await client.SendAsync(request);

        Assert.Equal(expected, destination);
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal("product_column_not_empty", json.RootElement.GetProperty("code").GetString());
        Assert.Equal("The column contains tasks. Choose a column to move them to.", json.RootElement.GetProperty("message").GetString());
    }

    [Fact]
    public async Task Column_events_are_readable_for_the_web_client_through_the_hub_serializer()
    {
        var hub = new RecordingClient();
        var notifier = new ProductColumnRealtimeNotifier(hub, NullLogger<ProductColumnRealtimeNotifier>.Instance);

        await notifier.ProductColumnUpdatedAsync(new()
        {
            Id = 1,
            ProductId = 20,
            ColumnName = "todo",
            ColumnLabel = "Todo",
            ColumnOrder = 3,
            Icon = "i",
            Color = "blue",
            Status = "todo",
            IsDefault = true
        });
        await notifier.ProductColumnsReorderedAsync(new() { ProductId = 20, ColumnOrders = [new() { ColumnId = 1, Order = 0 }] });
        await notifier.ProductColumnDeletedAsync(new(1, 20, 2, [7, 8], [new() { TaskId = 7, Rank = 1 }, new() { TaskId = 8, Rank = 2 }]));
        await notifier.ProductColumnDeletedAsync(new(3, 20, null, [], []));

        Assert.All(hub.Sent, message => Assert.Equal(SignalRGroupNames.Product(20), message.Group));
        Assert.Equal(
        [
            ("ProductColumnUpdated", """{"id":1,"productId":20,"columnName":"todo","columnLabel":"Todo","columnOrder":3,"icon":"i","color":"blue","status":"todo","isDefault":true}"""),
            ("ProductColumnsReordered", """[{"columnId":1,"order":0}]"""),
            ("ProductColumnDeleted", """{"id":1,"productId":20,"destinationColumnId":2,"affectedTaskIds":[7,8]}"""),
            ("TaskOrderChanged", """{"productId":20,"scope":"board","ranks":[{"taskId":7,"rank":1},{"taskId":8,"rank":2}]}"""),
            ("ProductColumnDeleted", """{"id":3,"productId":20,"destinationColumnId":null,"affectedTaskIds":[]}""")
        ], hub.Sent.Select(message => (message.Method, message.Json)));
    }

    private static async Task<WebApplication> StartAsync(IProductColumnService service)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Testing" });
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(options => options.Listen(IPAddress.Loopback, 0));
        builder.Services.AddAuthorization();
        builder.Services.AddSingleton(service);
        builder.Services.AddControllers().AddApplicationPart(typeof(ProductColumnsController).Assembly);
        var app = builder.Build();
        app.UseAuthorization();
        app.MapControllers().AllowAnonymous();
        await app.StartAsync();
        return app;
    }

    private static ProductColumnService Service(ProductColumnDeleteOutcome outcome, IProductColumnRealtimeNotifier notifier, Action<int?>? onDelete = null)
    {
        var repository = Proxy.Create<IProductColumnRepository>((method, args) =>
        {
            switch (method.Name)
            {
                case "GetProductIdAsync":
                    return Task.FromResult<int?>(20);
                case "HasProductAccessAsync":
                    return Task.FromResult(true);
                case "DeleteAsync":
                    onDelete?.Invoke((int?)args![2]);
                    return Task.FromResult(outcome);
                default:
                    throw new InvalidOperationException(method.Name);
            }
        });
        var user = Proxy.Create<ICurrentUserService>((method, _) => method.Name == "get_UserId" ? 5 : (object)true);
        return new ProductColumnService(user, repository, notifier, new MemoryCache(new MemoryCacheOptions()));
    }

    private sealed record SentMessage(string Group, string Method, string Json);

    // Serializes like the hub does, so a payload the hub cannot write fails here too.
    private sealed class RecordingClient : IRealtimeNotifier, IHubClients, IClientProxy
    {
        private static readonly JsonSerializerOptions HubJson = HubJsonOptions();
        private string _group = "";

        public List<SentMessage> Sent { get; } = [];
        public IHubClients Clients => this;

        public IClientProxy Group(string groupName)
        {
            _group = groupName;
            return this;
        }

        public Task SendCoreAsync(string method, object?[] args, CancellationToken cancellationToken = default)
        {
            Sent.Add(new(_group, method, JsonSerializer.Serialize(Assert.Single(args), HubJson)));
            return Task.CompletedTask;
        }

        private static JsonSerializerOptions HubJsonOptions()
        {
            var options = new JsonHubProtocolOptions();
            BusinessTimestampJson.Configure(options.PayloadSerializerOptions);
            return options.PayloadSerializerOptions;
        }

        IClientProxy IHubClients<IClientProxy>.All => throw new NotSupportedException();
        IClientProxy IHubClients<IClientProxy>.AllExcept(IReadOnlyList<string> excludedConnectionIds) => throw new NotSupportedException();
        IClientProxy IHubClients<IClientProxy>.Client(string connectionId) => throw new NotSupportedException();
        IClientProxy IHubClients<IClientProxy>.Clients(IReadOnlyList<string> connectionIds) => throw new NotSupportedException();
        IClientProxy IHubClients<IClientProxy>.GroupExcept(string groupName, IReadOnlyList<string> excludedConnectionIds) => throw new NotSupportedException();
        IClientProxy IHubClients<IClientProxy>.Groups(IReadOnlyList<string> groupNames) => throw new NotSupportedException();
        IClientProxy IHubClients<IClientProxy>.User(string userId) => throw new NotSupportedException();
        IClientProxy IHubClients<IClientProxy>.Users(IReadOnlyList<string> userIds) => throw new NotSupportedException();
    }
}
