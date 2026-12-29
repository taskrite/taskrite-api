using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using TaskRite.Api.Application.Common.Interfaces;
using TaskRite.Api.Application.GitLabIntegrations;
using TaskRite.Api.Application.Products.Models;
using TaskRite.Api.Application.Tasks.Models;
using TaskRite.Api.Infrastructure.Products;
using TaskRite.Api.Infrastructure.Tasks;
using Xunit;

namespace TaskRite.Api.Tests;

public sealed class ProductSummaryTests(Xunit.Abstractions.ITestOutputHelper output)
{
    [Theory]
    [InlineData(0, 0, 0)]
    [InlineData(10, 20, 4)]
    [InlineData(100, 20, 4)]
    [InlineData(1000, 20, 4)]
    [InlineData(10, 500, 200)]
    public void Same_task_fixture_preserves_summary_metadata_without_detail_payload(int n, int comments, int attachments)
    {
        var legacy = Enumerable.Range(1, n).Select(i => new TaskDetailResponseReturnDto
        {
            Id = i,
            ProductId = 10,
            Title = "Task " + i,
            Description = new string('D', 4096),
            Revision = "0x0000000000000001",
            SprintRevision = 3,
            ProductColumnId = 2,
            Priority = "medium",
            Assignee = "Developer",
            DueDate = new DateTime(2026, 11, 5),
            Tags = "[\"one\"]",
            SprintIds = [1],
            Comments = Enumerable.Range(1, comments).Select(c => new TaskCommentRawDto { Id = c, Author = "User", Text = new string('C', 256) }).ToList(),
            Attachments = Enumerable.Range(1, attachments).Select(a => new TaskAttachmentDto { Id = a, Name = "File", Url = "/private-file/" + a, Size = "1 KB" }).ToList()
        }).ToArray();
        var summary = legacy.Select(t => new TaskSummaryDto
        {
            Id = t.Id,
            ProductId = t.ProductId,
            Title = t.Title,
            DescriptionPreview = t.Description![..512],
            Revision = t.Revision,
            SprintRevision = t.SprintRevision,
            ProductColumnId = t.ProductColumnId,
            Priority = t.Priority,
            Assignee = t.Assignee,
            DueDate = t.DueDate,
            Tags = t.Tags,
            SprintIds = t.SprintIds,
            CommentCount = t.Comments.Count,
            AttachmentCount = t.Attachments.Count
        }).ToArray();
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        var before = JsonSerializer.SerializeToUtf8Bytes(legacy, options);
        var after = JsonSerializer.SerializeToUtf8Bytes(summary, options);
        JsonSerializer.Deserialize<TaskDetailResponseReturnDto[]>(before, options);
        JsonSerializer.Deserialize<TaskSummaryDto[]>(after, options);
        var start = GC.GetAllocatedBytesForCurrentThread();
        var oldParsed = JsonSerializer.Deserialize<TaskDetailResponseReturnDto[]>(before, options)!;
        var oldAllocated = GC.GetAllocatedBytesForCurrentThread() - start;
        start = GC.GetAllocatedBytesForCurrentThread();
        var newParsed = JsonSerializer.Deserialize<TaskSummaryDto[]>(after, options)!;
        var newAllocated = GC.GetAllocatedBytesForCurrentThread() - start;
        Assert.Equal(n, newParsed.Length);
        if (n > 0)
        {
            Assert.True(after.Length < before.Length);
            Assert.True(newAllocated < oldAllocated);
            Assert.Equal(comments, newParsed[0].CommentCount);
            Assert.Equal(attachments, newParsed[0].AttachmentCount);
            Assert.Equal(oldParsed[0].Revision, newParsed[0].Revision);
        }
        using var document = JsonDocument.Parse(after);
        foreach (var item in document.RootElement.EnumerateArray())
        {
            Assert.False(item.TryGetProperty("description", out _));
            Assert.False(item.TryGetProperty("comments", out _));
            Assert.False(item.TryGetProperty("attachments", out _));
        }
        output.WriteLine(
            $"TASK_PAYLOAD n={n} comments={comments} attachments={attachments} before_bytes={before.Length} after_bytes={after.Length} parse_before_alloc={oldAllocated} parse_after_alloc={newAllocated}");
    }

    [Theory]
    [InlineData(1, false)]
    [InlineData(8, false)]
    [InlineData(50, false)]
    [InlineData(1, true)]
    [InlineData(8, true)]
    [InlineData(50, true)]
    public void Product_card_body_and_parse_comparison_includes_empty_and_populated_cards(int count, bool populated)
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        var oldBodies = new List<byte[]>();
        var products = new List<ProductCardSummaryService.ProductRow>();
        var configs = new List<ProductCardSummaryService.ConfigRow>();
        for (var id = 1; id <= count; id++)
        {
            var invitations = Enumerable.Range(1, populated ? 10 : 0).Select(i => new
            {
                id = i,
                productId = id,
                invitedUserId = 100 + i,
                invitedUserEmail = $"person{i}@example.test",
                invitedUserName = "Invited User",
                invitedByUserId = 7,
                invitedBy = "Manager",
                status = 0,
                roleName = "Developer",
                invitedDate = "2026-11-05",
                responseDate = (string?)null,
                productName = "",
                deliveryStatus = "sent"
            }).ToArray();
            oldBodies.Add(JsonSerializer.SerializeToUtf8Bytes(new { invitations }, options));
            var connections = Enumerable.Range(0, populated ? 2 : 0)
                .Select(i => new
                {
                    id = id * 10 + i,
                    productId = id,
                    provider = "gitlab",
                    baseUrl = "https://gitlab.example.test",
                    projectName = "Repository " + i,
                    projectId = i.ToString(),
                    defaultBranch = "main",
                    isActive = true,
                    hasToken = true
                })
                .ToArray();
            // The existing zero-config endpoint returns 204: no JSON body to parse.
            if (connections.Length > 0)
                oldBodies.Add(JsonSerializer.SerializeToUtf8Bytes(new { configs = connections }, options));
            configs.AddRange(connections.Select(c => new ProductCardSummaryService.ConfigRow { Id = c.id, ProductId = id, ProjectName = c.projectName, ProjectId = c.projectId }));
            products.Add(new() { Id = id, IsManager = true, IsAdmin = true, PendingInvitations = invitations.Length });
        }
        var result = new ProductCardSummaryResult(10, ProductCardSummaryService.Compose(products, configs, []));
        var after = JsonSerializer.SerializeToUtf8Bytes(result, options);
        var beforeBytes = oldBodies.Sum(body => body.Length);
        JsonElement[] OldParse() => oldBodies.Select(body => JsonSerializer.Deserialize<JsonElement>(body, options)).ToArray();
        OldParse();
        JsonSerializer.Deserialize<JsonElement>(after, options);
        var start = GC.GetAllocatedBytesForCurrentThread();
        var oldParsed = OldParse();
        var beforeAllocated = GC.GetAllocatedBytesForCurrentThread() - start;
        start = GC.GetAllocatedBytesForCurrentThread();
        var newParsed = JsonSerializer.Deserialize<JsonElement>(after, options);
        var afterAllocated = GC.GetAllocatedBytesForCurrentThread() - start;
        Assert.Equal(count, newParsed.GetProperty("items").GetArrayLength());
        Assert.Equal(populated ? 10 : 0, result.Items[0].PendingInvitations);
        Assert.Equal(populated ? 2 : 0, result.Items[0].GitlabConnections);
        var json = Encoding.UTF8.GetString(after).ToLowerInvariant();
        Assert.DoesNotContain("email", json);
        Assert.DoesNotContain("token", json);
        if (populated)
            Assert.True(after.Length < beforeBytes);
        else
            Assert.True(after.Length > beforeBytes);
        GC.KeepAlive(oldParsed);
        GC.KeepAlive(newParsed);
        output.WriteLine(
            $"PRODUCT_BODY n={count} populated={populated} before_bytes={beforeBytes} after_bytes={after.Length} parse_before_alloc={beforeAllocated} parse_after_alloc={afterAllocated}");
    }

    [Theory]
    [InlineData(0, 10, 1, 100)]
    [InlineData(7, 0, 1, 100)]
    [InlineData(7, 10, 0, 100)]
    [InlineData(7, 10, 1, 251)]
    public async Task Task_summary_rejects_invalid_scope_and_limits_before_any_connection(int user, int product, int page, int size)
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["ConnectionStrings:Default"] = "Server=unused" }).Build();
        var service = new TaskListQueryService(config, NullLogger<TaskListQueryService>.Instance);
        Assert.False((await service.GetSummaryAsync(product, false, null, page, size, user)).Succeeded);
    }

    [Theory]
    [InlineData(true, null, null, true)]
    [InlineData(false, null, null, false)]
    [InlineData(false, "allow", null, true)]
    [InlineData(false, "allow", "deny", false)]
    [InlineData(false, "deny", "allow", true)]
    [InlineData(false, "allow", "inherit", true)]
    public void Product_summary_reuses_gitlab_permission_precedence(bool admin, string? productState, string? repositoryState, bool expected)
    {
        var products = new[] { new ProductCardSummaryService.ProductRow { Id = 1, IsAdmin = admin, IsManager = admin, PendingInvitations = 3 } };
        var configs = new[]
        {
            new ProductCardSummaryService.ConfigRow { Id = 5, ProductId = 1, ProjectName = "Visible repository" },
            new ProductCardSummaryService.ConfigRow { Id = 6, ProductId = 2, ProjectName = "FOREIGN SECRET" }
        };
        var states = new List<ProductCardSummaryService.StateRow>();
        if (productState is not null)
            states.Add(new() { ProductId = 1, PermissionKey = GitLabPermissionKeys.RepositoryView, State = productState });
        if (repositoryState is not null)
            states.Add(new() { ProductId = 1, ConfigId = 5, PermissionKey = GitLabPermissionKeys.RepositoryView, State = repositoryState });
        var result = Assert.Single(ProductCardSummaryService.Compose(products, configs, states));
        Assert.Equal(expected ? 1 : 0, result.GitlabConnections);
        Assert.Equal(admin ? 3 : 0, result.PendingInvitations);
        Assert.Equal(admin, result.InvitationsLoaded);
        Assert.DoesNotContain("FOREIGN", JsonSerializer.Serialize(result));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(8)]
    [InlineData(50)]
    public void Product_snapshot_composes_same_name_products_by_id_without_secret_fields(int count)
    {
        var products = Enumerable.Range(1, count)
            .Select(i => new ProductCardSummaryService.ProductRow { Id = i, IsManager = i % 2 == 0, IsAdmin = i % 2 == 0, PendingInvitations = i })
            .ToArray();
        var configs = Enumerable.Range(1, count)
            .Select(i => new ProductCardSummaryService.ConfigRow { Id = i, ProductId = i, ProjectName = "same-name", ProjectId = "repo" })
            .ToArray();
        var result = ProductCardSummaryService.Compose(products, configs, []);
        Assert.Equal(count, result.Count);
        Assert.Equal(count, result.Select(r => r.ProductId).Distinct().Count());
        Assert.All(result.Where(r => !r.InvitationsLoaded), r => Assert.Equal(0, r.PendingInvitations));
        var json = JsonSerializer.Serialize(result).ToLowerInvariant();
        Assert.DoesNotContain("token", json);
        Assert.DoesNotContain("email", json);
        Assert.DoesNotContain("billing", json);
    }

    [Fact]
    public void Inactive_product_manager_retains_invitation_count_without_gitlab_access()
    {
        var products = new[] { new ProductCardSummaryService.ProductRow { Id = 1, IsManager = true, IsAdmin = true, CanReadGitlab = false, PendingInvitations = 3 } };
        var configs = new[] { new ProductCardSummaryService.ConfigRow { Id = 5, ProductId = 1, ProjectName = "HIDDEN" } };
        var result = Assert.Single(ProductCardSummaryService.Compose(products, configs, []));
        Assert.True(result.InvitationsLoaded);
        Assert.Equal(3, result.PendingInvitations);
        Assert.False(result.GitlabLoaded);
        Assert.Empty(result.GitlabProjectNames);
    }

    [Fact]
    public void Ambiguous_permissions_fail_closed_for_only_the_affected_product()
    {
        var products = new[]
        {
            new ProductCardSummaryService.ProductRow { Id = 1, IsManager = true, PendingInvitations = 3 },
            new ProductCardSummaryService.ProductRow { Id = 2, IsAdmin = true }
        };
        var configs = new[]
        {
            new ProductCardSummaryService.ConfigRow { Id = 5, ProductId = 1, ProjectName = "HIDDEN" },
            new ProductCardSummaryService.ConfigRow { Id = 6, ProductId = 2, ProjectName = "Visible" }
        };
        var permissions = new[]
        {
            new ProductCardSummaryService.StateRow { ProductId = 1, PermissionKey = GitLabPermissionKeys.RepositoryView, State = "allow" },
            new ProductCardSummaryService.StateRow { ProductId = 1, PermissionKey = GitLabPermissionKeys.RepositoryView, State = "deny" }
        };
        var result = ProductCardSummaryService.Compose(products, configs, permissions);
        Assert.False(result[0].GitlabLoaded);
        Assert.Equal(3, result[0].PendingInvitations);
        Assert.Empty(result[0].GitlabProjectNames);
        Assert.True(result[1].GitlabLoaded);
        Assert.Single(result[1].GitlabProjectNames);
    }

    [Fact]
    public async Task Product_batch_enforces_auth_and_raw_input_bounds_without_sql()
    {
        var config = new ConfigurationBuilder().Build();
        var denied = RemediationProxy.Stub<ICurrentUserService>((name, _) => name == "get_IsAuthenticated" ? false : 0);
        Assert.False((await new ProductCardSummaryService(config, denied).ReadAsync(new(10, [1]), default)).Succeeded);
        var user = RemediationProxy.Stub<ICurrentUserService>((name, _) => name == "get_IsAuthenticated" ? true : 7);
        var service = new ProductCardSummaryService(config, user);
        foreach (var request in new[] { new ProductCardSummaryRequest(0, [1]), new(10, [0]), new(10, Enumerable.Range(1, 101).ToArray()) })
            Assert.False((await service.ReadAsync(request, default)).Succeeded);
    }
}
