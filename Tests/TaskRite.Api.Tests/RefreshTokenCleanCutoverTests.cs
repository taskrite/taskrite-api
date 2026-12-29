using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Configuration;
using TaskRite.Api.Application.Auth;
using TaskRite.Api.Infrastructure.Auth;
using Xunit;

namespace TaskRite.Api.Tests;

// Offline contracts only. These tests never create a connection or execute SQL.
public sealed class RefreshTokenCleanCutoverTests
{
    private static Type Contract => typeof(AuthRepository).Assembly.GetType(
        "TaskRite.Api.Infrastructure.Auth.RefreshTokenStorageContract", throwOnError: true)!;

    private static string Trigger => ((string)Contract.GetField("TriggerDefinition", BindingFlags.Static | BindingFlags.NonPublic)!.GetRawConstantValue()!).Replace("\r\n", "\n");

    private static bool Accepts(string? body) => (bool)typeof(AuthRepository).Assembly
        .GetType("TaskRite.Api.Infrastructure.Auth.RefreshTokenStorageSchema", true)!
        .GetMethod("IsExpectedTriggerDefinition", BindingFlags.Static | BindingFlags.NonPublic)!
        .Invoke(null, new object?[] { body })!;

    [Fact]
    public void ExactCanonicalTriggerAndCrlfAreAccepted()
    {
        Assert.True(Accepts(Trigger));
        Assert.True(Accepts(Trigger.Replace("\n", "\r\n")));
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("version")]
    [InlineData("disabled-body")]
    [InlineData("weaken-hex")]
    [InlineData("weaken-length")]
    [InlineData("parent")]
    [InlineData("instead")]
    [InlineData("replication")]
    public void CorrectNameOrVersionMarkerDoesNotAuthorizeAnotherTriggerBody(string variant)
    {
        string? body = variant switch
        {
            "missing" => null,
            "version" => Trigger.Replace("ContractVersion=2", "ContractVersion=1"),
            "disabled-body" => Trigger.Replace("IF NOT UPDATE(Token) RETURN;", "RETURN;"),
            "weaken-hex" => Trigger.Replace("[^0-9a-f]", "[^0-9a-fA-F]"),
            "weaken-length" => Trigger.Replace("+64)", "+63)"),
            "parent" => Trigger.Replace("ON dbo.RefreshTokens", "ON dbo.Users"),
            "instead" => Trigger.Replace("AFTER INSERT", "INSTEAD OF INSERT"),
            _ => Trigger.Replace("AS\nBEGIN", "NOT FOR REPLICATION AS\nBEGIN")
        };
        Assert.NotEqual(Trigger, body);
        Assert.False(Accepts(body));
    }

    [Fact]
    public void StorageContractPinsSchemaIndexAndTriggerSafety_OfflineOnly()
    {
        var sql = (string)Contract.GetField("MetadataBatch", BindingFlags.Static | BindingFlags.NonPublic)!.GetRawConstantValue()!;
        foreach (var required in new[] { "ignore_dup_key=0", "is_unique=1", "has_filter=0",
            "is_not_for_replication=0", "is_instead_of_trigger=0", "is_not_trusted=0",
            "HASHBYTES('SHA2_256'", "sys.default_constraints", "UpdatedAtUtc", "CK_RTPolicy_Key" })
            Assert.Contains(required, sql);
        Assert.Equal(2, (int)Contract.GetField("Version", BindingFlags.Static | BindingFlags.NonPublic)!.GetRawConstantValue()!);
    }

    [Theory]
    [InlineData("version")]
    [InlineData("key-id")]
    [InlineData("fence-off")]
    [InlineData("metadata")]
    [InlineData("missing-definition")]
    [InlineData("legacy-deadline")]
    public void DatabaseSnapshotMismatchFailsClosed_OfflineOnly(string variant)
    {
        var method = typeof(AuthRepository).Assembly
            .GetType("TaskRite.Api.Infrastructure.Auth.RefreshTokenStorageSchema", true)!
            .GetMethod("RequireSnapshot", BindingFlags.Static | BindingFlags.NonPublic)!;
        object?[] snapshot ={variant=="version"?1:2,variant=="key-id"?"other":"v1",
            variant!="fence-off",variant!="metadata",variant=="missing-definition"?null:Trigger,
            variant=="legacy-deadline"?DateTime.UtcNow.AddDays(1):null,Policy("v1")};
        var exception = Assert.Throws<TargetInvocationException>(() => method.Invoke(null, snapshot));
        Assert.IsType<InvalidOperationException>(exception.InnerException);
    }

    [Fact]
    public void MatchingCleanSnapshotIsAccepted_OfflineOnly()
    {
        var method = typeof(AuthRepository).Assembly
            .GetType("TaskRite.Api.Infrastructure.Auth.RefreshTokenStorageSchema", true)!
            .GetMethod("RequireSnapshot", BindingFlags.Static | BindingFlags.NonPublic)!;
        method.Invoke(null, new object?[] { 2, "v1", true, true, Trigger, null, Policy("v1") });
    }

    private static RefreshTokenFingerprintPolicy Policy(string id) => new(new ConfigurationBuilder()
        .AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Auth:RefreshTokens:Mode"] = "HmacV1",
            ["Auth:RefreshTokens:ActiveKeyId"] = id,
            ["Auth:RefreshTokens:Keys:" + id] = Convert.ToBase64String(Enumerable.Repeat((byte)0x71, 32).ToArray()),
            ["Auth:RefreshTokens:LegacyReadEnabled"] = "false"
        }).Build());

    [Theory]
    [InlineData("v1")]
    [InlineData("0")]
    [InlineData("a_b-c")]
    [InlineData("abcdefghijklmnopqrstuvwx")]
    public void CanonicalKeyIdsWorkWithCleanCutover(string id)
    {
        var p = Policy(id);
        var raw = Convert.ToBase64String(Enumerable.Repeat((byte)0x62, 64).ToArray());
        Assert.StartsWith("rtf:v1:" + id + ":", p.ForWrite(raw));
        Assert.Single(p.ForLookup(raw));
        Assert.False(p.LegacyReadsAllowed);
        var sha = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(raw))).ToLowerInvariant();
        Assert.Empty(p.ForLookup(sha));
        Assert.Throws<InvalidOperationException>(() => p.RequireLookupLocator(sha));
        Assert.Throws<InvalidOperationException>(() => p.RequireLookupLocator(raw));
    }

    [Theory]
    [InlineData("_v1")]
    [InlineData("-v1")]
    [InlineData("V1")]
    [InlineData("v1 ")]
    [InlineData("v1:")]
    [InlineData("abcdefghijklmnopqrstuvwxy")]
    public void NoncanonicalSqlKeyIdsAreAlsoRejectedByCSharp(string id) =>
        Assert.Throws<InvalidOperationException>(() => Policy(id));
}
