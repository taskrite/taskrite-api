using TaskRite.Api.Application.Cdn;
using TaskRite.Api.Application.CustomerTicketing.Attachments;
using Xunit;

namespace TaskRite.Api.Tests;

public sealed class CustomerTicketAttachmentRulesTests
{
    [Fact]
    public void Keys_AreOpaqueTwentyFourCharacterCodes()
    {
        var keys = Enumerable.Range(0, 300).Select(_ => CustomerTicketAttachmentRules.NewKey()).ToList();
        Assert.All(keys, key => Assert.True(CustomerTicketAttachmentRules.IsKey(key)));
        Assert.Equal(keys.Count, keys.Distinct().Count());
        Assert.False(CustomerTicketAttachmentRules.IsKey("123"));
        Assert.False(CustomerTicketAttachmentRules.IsKey("../../etc/passwd-aaaaaaaaa"));
    }

    [Fact]
    public void NormalizeKeys_TrimsUppercasesAndDeduplicates()
    {
        var keys = CustomerTicketAttachmentRules.NormalizeKeys(new[] { " abc ", "ABC", "", "def" });
        Assert.Equal(new[] { "ABC", "DEF" }, keys);
    }

    [Theory]
    [InlineData(".html")]
    [InlineData(".svg")]
    [InlineData(".exe")]
    [InlineData(".js")]
    public void ActiveContentTypesAreNeverAccepted(string extension)
    {
        Assert.False(CustomerTicketAttachmentRules.AllowedTypes.ContainsKey(extension));
    }

    [Fact]
    public void TicketFilesAreNotServedByTheGenericCdnEndpoints()
    {
        // The generic /api/cdn endpoints authorize by module; ticket files must stay reachable only through
        // the customer-ticketing endpoints, which check ticket ownership and the internal flag.
        Assert.False(CdnModules.IsCdnApiModule(CustomerTicketAttachmentRules.Module));
    }

    [Fact]
    public void DeletionPolicyAcceptsTheTicketModuleOnlyUnderItsOwnProduct()
    {
        var job = new CdnObjectDeletionJob
        {
            JobId = Guid.NewGuid(),
            FileId = 42,
            ProductId = 17,
            Module = CustomerTicketAttachmentRules.Module,
            StorageProvider = "R2",
            BucketName = "taskrite-private",
            ObjectReference = "r2:v1/cdn/customer-tickets/17/0123456789abcdef0123456789abcdef.pdf",
            AttemptCount = 1,
            LeaseId = Guid.NewGuid()
        };
        Assert.True(CdnDeletionReferencePolicy.TryGetKey(job, "taskrite-private", out _));
        job.ObjectReference = "r2:v1/cdn/customer-tickets/18/0123456789abcdef0123456789abcdef.pdf";
        Assert.False(CdnDeletionReferencePolicy.TryGetKey(job, "taskrite-private", out _));
    }
}
