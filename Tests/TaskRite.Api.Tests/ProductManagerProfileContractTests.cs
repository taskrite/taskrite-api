using System.Text.Json;
using TaskRite.Api.Application.Products.Models;
using Xunit;

namespace TaskRite.Api.Tests;

public sealed class ProductManagerProfileContractTests
{
    [Fact]
    public void ProfileFieldsAreAdditiveAndDoNotReplaceManagerIdentityOrLegacyUsername()
    {
        var value = new ProductSummaryDto
        {
            managerUserId = 7,
            Manager_UserName = "legacy.username",
            managerName = "Ada",
            managerSurname = "Lovelace",
            managerAvatarUrl = "/api/UserProfiles/avatar/7"
        };
        using var json = JsonDocument.Parse(JsonSerializer.Serialize(value));
        Assert.Equal(7, json.RootElement.GetProperty("managerUserId").GetInt32());
        Assert.Equal("legacy.username", json.RootElement.GetProperty("Manager_UserName").GetString());
        Assert.Equal("Ada", json.RootElement.GetProperty("managerName").GetString());
        Assert.Equal("Lovelace", json.RootElement.GetProperty("managerSurname").GetString());
    }
}
