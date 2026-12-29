using System.Data.Common;
using Microsoft.AspNetCore.Http;
using TaskRite.Api.Application.Common;
using TaskRite.Api.Infrastructure.Common.Middleware;
using Xunit;

namespace TaskRite.Api.Tests;

public sealed class FailureDiagnosticsTests
{
    private sealed class FakeDbException(int number) : DbException("contains customer data")
    {
        public int Number { get; } = number;
    }

    [Fact]
    public void FailureCode_UsesTypeName_AndNeverTheMessage()
    {
        var code = FailureCode.Of(new InvalidOperationException("secret value"));
        Assert.Equal(nameof(InvalidOperationException), code);
    }

    [Fact]
    public void FailureCode_AddsProviderErrorNumber_ForDatabaseErrors()
    {
        Assert.Equal("FakeDbException:207", FailureCode.Of(new FakeDbException(207)));
    }

    [Fact]
    public void ExpectedUnavailable_OnlySuppressesMarked503Responses()
    {
        var context = new DefaultHttpContext();
        context.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
        Assert.False(AdminErrorEventCaptureMiddleware.IsExpectedUnavailable(context));

        AdminErrorEventCaptureMiddleware.MarkExpectedUnavailable(context);
        Assert.True(AdminErrorEventCaptureMiddleware.IsExpectedUnavailable(context));

        context.Response.StatusCode = StatusCodes.Status500InternalServerError;
        Assert.False(AdminErrorEventCaptureMiddleware.IsExpectedUnavailable(context));
    }
}
