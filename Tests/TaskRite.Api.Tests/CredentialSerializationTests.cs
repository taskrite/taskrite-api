using System.Text.Json;
using TaskRite.Api.Application.CustomerTicketing.Models;
using Xunit;

namespace TaskRite.Api.Tests;

public sealed class CredentialSerializationTests
{
    [Fact]
    public void Report_customer_does_not_serialize_opaque_access_credential_fingerprint()
    {
        var json = JsonSerializer.Serialize(
            new CustomerTicketCustomerDto { AccessKeyHash = "CREDENTIAL_CANARY", CompanyName = "Visible" },
            new JsonSerializerOptions(JsonSerializerDefaults.Web));
        Assert.DoesNotContain("CREDENTIAL_CANARY", json);
        Assert.DoesNotContain("accessKeyHash", json);
        Assert.Contains("Visible", json);
    }
}
