using System.Text.Json;
using TaskRite.Api.Application.Departments.Models;
using Xunit;

namespace TaskRite.Api.Tests;

// Offline contract checks; SQL execution/authorization integration is a separate acceptance gate.
public sealed class DepartmentDirectoryPreviewContractTests
{
    [Fact]
    public void PreviewIsAdditiveAndContainsNoEmailOrPermissionPayload()
    {
        var original = JsonSerializer.Deserialize<DepartmentDto>("{\"id\":12,\"productId\":1,\"name\":\"Operations\",\"userCount\":12}")!;
        Assert.Empty(original.memberPreview);
        original.memberPreview = new[]
        {
            new DepartmentMemberPreviewDto { departmentId = 12, userId = 7, userName = "Synthetic Member", avatarUrl = "/api/UserProfiles/avatar/7" }
        };
        using var json = JsonDocument.Parse(JsonSerializer.Serialize(original));
        Assert.Equal(12, json.RootElement.GetProperty("userCount").GetInt32());
        var member = json.RootElement.GetProperty("memberPreview")[0];
        Assert.False(member.TryGetProperty("email", out _));
        Assert.False(member.TryGetProperty("permissions", out _));
    }

    [Fact]
    public void PreviewQueryRemainsBoundedAndScopedToProductAndLiveMembership()
    {
        var source = Read("src/TaskRite.Api.Infrastructure/Departments/DepartmentRepository.cs");
        var start = source.IndexOf("// One bounded batch", StringComparison.Ordinal);
        Assert.True(start > 0);
        var query = source[start..source.IndexOf("Task<DepartmentDetailDto?> GetDetailAsync", start, StringComparison.Ordinal)];
        Assert.Contains("d.Product_ID = @ProductId AND d.Is_Deleted = 0", query);
        Assert.Contains("DepartmentMembershipSql.CurrentMemberPredicate + \" AND u.Is_Delete = 0\"", query);
        Assert.Contains("PARTITION BY du.Department_ID", query);
        Assert.Contains("position <= 5", query);
        Assert.Contains("COUNT(*) OVER (PARTITION BY du.Department_ID) AS MemberCount", query);
        Assert.Contains("department.memberCount =", query);
        Assert.Contains("d.ID IN @DepartmentIds", query);
        Assert.DoesNotContain("GetUsersAsync(department.id", query);
    }

    [Fact]
    public void ExistingListMembershipAuthorizationAndCreateQuotaGatesRemain()
    {
        var source = Read("src/TaskRite.Api.Application/Departments/DepartmentService.cs");
        var list = source[source.IndexOf("ListAsync(", StringComparison.Ordinal)..source.IndexOf("GetDetailAsync(", StringComparison.Ordinal)];
        Assert.True(list.IndexOf("ValidateProductAccessOrManagerAsync", StringComparison.Ordinal) < list.IndexOf("_repository.ListAsync", StringComparison.Ordinal));
        SourceText.Contains("if (!access.Succeeded) return", list);
        Assert.Contains("CheckProductAccountLimitAsync(productId, \"MaxDepartments\"", source);
        var members = Read("src/TaskRite.Api.Application/Departments/DepartmentMemberService.cs");
        Assert.Contains("ProductUserExistsAsync(productId, request.UserId", members);
    }

    private static string Read(string relative)
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory != null && !File.Exists(Path.Combine(directory.FullName, "TaskRite.Api.sln")))
            directory = directory.Parent;
        return File.ReadAllText(Path.Combine(directory!.FullName, relative));
    }
}
