using System.Security.Claims;
using TaskRite.Api.Application.Auth;
using TaskRite.Api.Application.Common;
using TaskRite.Api.Application.Security;
using TaskRite.Api.Application.Security.RateLimiting;
using Xunit;

namespace TaskRite.Api.Tests;

public sealed class AccountSecurityServiceTests
{
    private sealed class RecordingSessions : IAuthSessionValidator
    {
        public List<(int UserId, Guid[] Sessions)> Revoked { get; } = new();
        public int Result { get; set; } = 1;
        public Task<bool> IsActiveAsync(ClaimsPrincipal? principal, CancellationToken cancellationToken = default) => Task.FromResult(true);
        public Task RevokeAsync(ClaimsPrincipal principal, CancellationToken cancellationToken = default) => Task.CompletedTask;

        public Task<int> RevokeUserSessionsAsync(int userId, IReadOnlyCollection<Guid> sessionIds, CancellationToken cancellationToken = default)
        {
            Revoked.Add((userId, sessionIds.ToArray()));
            return Task.FromResult(Math.Min(Result, sessionIds.Count));
        }
    }

    private static readonly Guid Current = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid Other = Guid.Parse("22222222-2222-2222-2222-222222222222");

    private static (AccountSecurityService Service, RecordingSessions Sessions, List<string> HashUpdates) Create(
        string currentPassword = "Current-Password1", bool allowRate = true, bool casSucceeds = true, IReadOnlyList<AccountSessionDto>? sessions = null)
    {
        var storedHash = PasswordHasher.HashPassword(currentPassword);
        var updates = new List<string>();
        var auth = RemediationProxy.Stub<IAuthRepository>((method, args) => method switch
        {
            "GetPasswordVerificationUserAsync" => Task.FromResult<(string PasswordHash, bool IsActive)?>((storedHash, true)),
            "UpdatePasswordHashAsync" => Record(args),
            _ => throw new InvalidOperationException($"Unexpected auth call {method}."),
        });
        Task<bool> Record(object?[] args)
        {
            Assert.Equal(storedHash, (string)args[1]!);
            updates.Add((string)args[2]!);
            return Task.FromResult(casSucceeds);
        }
        var repository = RemediationProxy.Stub<IAccountSecurityRepository>((method, _) => method == "ListActiveSessionsAsync"
            ? Task.FromResult<IReadOnlyList<AccountSessionDto>>(
                sessions?.Select(s => new AccountSessionDto { Id = s.Id, LastActiveAt = s.LastActiveAt }).ToList() ?? new List<AccountSessionDto>())
            : throw new InvalidOperationException(method));
        var limiter = RemediationProxy.Stub<IDistributedRateLimiter>((_, args) => Task.FromResult(allowRate
            ? RateLimitDecision.Allowed((string)args[0]!, "fixture")
            : RateLimitDecision.Denied((string)args[0]!, "fixture", 120)));
        var recording = new RecordingSessions();
        return (new AccountSecurityService(auth, repository, recording, limiter), recording, updates);
    }

    [Fact]
    public async Task Changing_the_password_requires_the_current_password_and_stores_a_new_hash()
    {
        var (service, _, updates) = Create();
        var wrong = await service.ChangePasswordAsync(
            7,
            new ChangePasswordRequest { CurrentPassword = "nope-nope-1", NewPassword = "New-Password-22", ConfirmPassword = "New-Password-22" },
            "192.0.2.1");
        Assert.Equal(OperationErrorType.Validation, wrong.ErrorType);
        Assert.Empty(updates);

        var ok = await service.ChangePasswordAsync(
            7,
            new ChangePasswordRequest { CurrentPassword = "Current-Password1", NewPassword = "New-Password-22", ConfirmPassword = "New-Password-22" },
            "192.0.2.1");
        Assert.True(ok.Succeeded);
        var stored = Assert.Single(updates);
        Assert.True(PasswordHasher.VerifyPassword("New-Password-22", stored, out _));
    }

    [Theory]
    [InlineData("short1", "short1")]
    [InlineData("New-Password-22", "Different-22")]
    [InlineData("Current-Password1", "Current-Password1")]
    public async Task Invalid_new_passwords_are_rejected_before_any_write(string next, string confirm)
    {
        var (service, _, updates) = Create();
        var result = await service.ChangePasswordAsync(
            7,
            new ChangePasswordRequest { CurrentPassword = "Current-Password1", NewPassword = next, ConfirmPassword = confirm },
            "192.0.2.1");
        Assert.Equal(OperationErrorType.Validation, result.ErrorType);
        Assert.Empty(updates);
    }

    [Fact]
    public async Task Rate_limited_and_concurrently_changed_passwords_fail_without_success()
    {
        var limited = await Create(allowRate: false).Service.ChangePasswordAsync(
            7,
            new ChangePasswordRequest { CurrentPassword = "Current-Password1", NewPassword = "New-Password-22", ConfirmPassword = "New-Password-22" },
            "192.0.2.1");
        Assert.Equal(OperationErrorType.TooManyRequests, limited.ErrorType);
        var raced = await Create(casSucceeds: false).Service.ChangePasswordAsync(
            7,
            new ChangePasswordRequest { CurrentPassword = "Current-Password1", NewPassword = "New-Password-22", ConfirmPassword = "New-Password-22" },
            "192.0.2.1");
        Assert.Equal(OperationErrorType.Conflict, raced.ErrorType);
    }

    [Fact]
    public async Task Sessions_mark_the_current_one_and_list_it_first()
    {
        var (service, _, _) = Create(sessions: new[]
        {
            new AccountSessionDto { Id = Other, LastActiveAt = new DateTime(2026, 11, 29, 12, 0, 0) },
            new AccountSessionDto { Id = Current, LastActiveAt = new DateTime(2026, 11, 28, 12, 0, 0) },
        });
        var result = await service.ListSessionsAsync(7, Current);
        Assert.True(result.Succeeded);
        Assert.Equal(Current, result.Value![0].Id);
        Assert.True(result.Value[0].IsCurrent);
        Assert.False(result.Value[1].IsCurrent);
    }

    [Fact]
    public async Task The_current_session_is_never_revoked_from_the_session_list()
    {
        var (service, sessions, _) = Create(sessions: new[] { new AccountSessionDto { Id = Current }, new AccountSessionDto { Id = Other } });
        var self = await service.RevokeSessionAsync(7, Current, Current);
        Assert.Equal(OperationErrorType.Validation, self.ErrorType);
        Assert.Empty(sessions.Revoked);

        var others = await service.RevokeOtherSessionsAsync(7, Current);
        Assert.True(others.Succeeded);
        var call = Assert.Single(sessions.Revoked);
        Assert.Equal(7, call.UserId);
        Assert.Equal(new[] { Other }, call.Sessions);
    }

    [Fact]
    public async Task Revoking_an_unknown_or_already_closed_session_reports_not_found()
    {
        var (service, sessions, _) = Create();
        sessions.Result = 0;
        var result = await service.RevokeSessionAsync(7, Other, Current);
        Assert.Equal(OperationErrorType.NotFound, result.ErrorType);
    }
}
