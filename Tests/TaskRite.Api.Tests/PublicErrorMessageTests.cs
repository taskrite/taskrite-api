using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using TaskRite.Api.Application.DeliveryControl;
using TaskRite.Api.Application.DeliveryControl.Models;
using TaskRite.Api.Controllers;
using TaskRite.Api.Extensions;
using Xunit;

namespace TaskRite.Api.Tests;

public sealed class PublicErrorMessageTests
{
    [Fact]
    public void JsonBindingSuppressesFormatterExceptionDetails()
    {
        var services = new ServiceCollection();
        services.AddTaskRiteControllers();
        using var provider = services.BuildServiceProvider();
        Assert.False(provider.GetRequiredService<IOptions<JsonOptions>>().Value.AllowInputFormatterExceptionMessages);
    }

    [Fact]
    public async Task DeliveryValidationKeepsItsCodeAndUsesPublicCopy()
    {
        var controller = new DeliveryControlController(new FailingDelivery(new ArgumentException("fixture diagnostic")));
        var result = Assert.IsType<BadRequestObjectResult>(await controller.Get(1, new()));
        var body = JsonSerializer.SerializeToElement(result.Value);
        Assert.Equal("invalid_delivery_filter", body.GetProperty("code").GetString());
        Assert.Equal("Invalid delivery filter.", body.GetProperty("message").GetString());
    }

    [Fact]
    public async Task UnsupportedDeliveryDecisionKeepsItsPublicCode()
    {
        var controller = new DeliveryControlController(new FailingDelivery(new NotSupportedException("decision_tracking_unavailable")));
        var result = Assert.IsType<UnprocessableEntityObjectResult>(await controller.Get(1, new()));
        Assert.Equal("decision_tracking_unavailable", JsonSerializer.SerializeToElement(result.Value).GetProperty("code").GetString());
    }

    private sealed class FailingDelivery(Exception failure) : IDeliveryControlService
    {
        public Task<DeliveryControlResponse> GetAsync(int productId, DeliveryControlRequest request, CancellationToken cancellationToken = default) =>
            Task.FromException<DeliveryControlResponse>(failure);
    }
}
