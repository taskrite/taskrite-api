using TaskRite.Api.Application.Cdn;
using TaskRite.Api.Application.Cdn.Models;
using TaskRite.Api.Infrastructure.Cdn;
using Xunit;

namespace TaskRite.Api.Tests;

public sealed class CdnUploadPolicyTests
{
    private static CdnUploadRequest Request(string name = "report.pdf", string mimeType = "application/pdf", string module = "general", int productId = 10, long size = 5)
        => new() { ProductId = productId, Module = module, OriginalName = name, MimeType = mimeType, FileSize = size };

    [Fact]
    public void AcceptsAnAllowedFile() => Assert.Null(CdnUploadPolicy.FindProblem(Request()));

    [Fact]
    public void ReportsTheFirstProblemInAFixedOrder()
    {
        Assert.Equal("Product ID is required", CdnUploadPolicy.FindProblem(Request(name: "", module: "x", productId: 0)));
        Assert.Equal("Invalid module name", CdnUploadPolicy.FindProblem(Request(name: "", module: "customer-tickets")));
        Assert.Equal("File name is required", CdnUploadPolicy.FindProblem(Request(name: " ", size: 0)));
        Assert.Equal("No file selected", CdnUploadPolicy.FindProblem(Request(name: "run.exe", size: 0)));
        Assert.Equal("Unsupported file extension", CdnUploadPolicy.FindProblem(Request(name: "run.exe", mimeType: "text/html")));
        Assert.Equal("Invalid file type", CdnUploadPolicy.FindProblem(Request(mimeType: "text/html")));
    }

    [Theory]
    [InlineData(".jpg", "FFD8FFE0", true)]
    [InlineData(".png", "89504E470D0A1A0A", true)]
    [InlineData(".png", "89504E47", false)]
    [InlineData(".gif", "474946383961", true)]
    [InlineData(".webp", "524946460000000057454250", true)]
    [InlineData(".webp", "524946460000000057415645", false)]
    [InlineData(".pdf", "25504446", true)]
    [InlineData(".PDF", "25504446", true)]
    [InlineData(".pdf", "504B0304", false)]
    [InlineData(".docx", "504B0304", true)]
    [InlineData(".jpg", "FFD8FF", false)]
    [InlineData(".txt", "", true)]
    [InlineData(".exe", "4D5A9000", false)]
    public void ComparesTheContentWithTheExtension(string extension, string header, bool expected)
        => Assert.Equal(expected, CdnUploadPolicy.IsFileSignatureValid(extension, Convert.FromHexString(header)));

    [Theory]
    [InlineData("v1/cdn/tasks/10/a.pdf", true)]
    [InlineData("v1/logos/10/a.png", true)]
    [InlineData("v1/other/10/a.png", false)]
    [InlineData("v1/cdn/../a.png", false)]
    [InlineData("v1/cdn//a.png", false)]
    [InlineData("v1/cdn/a b.png", false)]
    [InlineData("/v1/cdn/a.png", false)]
    public void ObjectKeysStayInsideThePrivateAreas(string key, bool valid)
    {
        Assert.Equal(valid, PrivateObjectKey.IsValid(key));
        if (valid)
            Assert.Equal(key, PrivateObjectKey.Validate(key));
        else
            Assert.Throws<InvalidOperationException>(() => PrivateObjectKey.Validate(key));
    }

    [Fact]
    public void ReferencesAndKeysConvertBothWays()
    {
        var reference = PrivateObjectKey.ToReference("v1/cdn/tasks/10/a.pdf");
        Assert.Equal("r2:v1/cdn/tasks/10/a.pdf", reference);
        Assert.True(PrivateObjectKey.IsReference(reference));
        Assert.Equal("v1/cdn/tasks/10/a.pdf", PrivateObjectKey.FromReference(reference));
        Assert.False(PrivateObjectKey.IsReference("tasks/10/a.pdf"));
    }

    [Theory]
    [InlineData("tasks", "pup.Can_Delete_Tasks = 1")]
    [InlineData(" Tickets ", "pup.Can_Assign_Support_Tickets = 1")]
    [InlineData("chat", "cgm.IsAdmin = 1")]
    [InlineData("general", "p.Manager_User_ID = @UserId")]
    public void EachModuleHasItsOwnDeletePermission(string module, string condition)
        => Assert.Contains(condition, CdnDeletePermissionSql.For(module), StringComparison.Ordinal);

    [Theory]
    [InlineData(null)]
    [InlineData("customer-tickets")]
    [InlineData("unknown")]
    public void OtherModulesGiveNobodyElseTheRightToDelete(string? module) => Assert.Null(CdnDeletePermissionSql.For(module));
}
