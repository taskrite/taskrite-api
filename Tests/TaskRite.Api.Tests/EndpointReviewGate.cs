using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using TaskRite.Api.Application.Common.Interfaces;
using TaskRite.Api.Infrastructure.Authorization;
using Xunit;

namespace TaskRite.Api.Tests;

public static class EndpointReviewGate
{
    public static string Manifest()
    {
        var assembly = typeof(EndpointReviewGate).Assembly;
        using var stream = assembly.GetManifestResourceStream(assembly.GetManifestResourceNames().Single(n => n.EndsWith(
            "endpoint-review-baseline.json",
            StringComparison.Ordinal)))!;
        return new StreamReader(stream).ReadToEnd();
    }

    public static string Id(JsonElement e)
        => string.Join(",", e.GetProperty("Verbs").EnumerateArray().Select(v => v.GetString()!).Order(StringComparer.Ordinal))
            + "|"
            + e.GetProperty("Path").GetString()!.TrimStart('/')
            + "|"
            + e.GetProperty("Controller").GetString()
            + "|"
            + e.GetProperty("Handler").GetString();

    private static string Value(JsonElement e, string key) => e.GetProperty(key).ValueKind == JsonValueKind.Null ? "" : e.GetProperty(key).GetString() ?? "";

    public static string Signature(JsonElement e) => "anonymous=" + e.GetProperty("AllowAnonymous").GetBoolean().ToString().ToLowerInvariant() + ";auth=" +
        string.Join(
            ";",
            e.GetProperty("Authorization")
                .EnumerateArray()
                .Select(a => string.Join("|", Value(a, "Policy"), Value(a, "Roles"), Value(a, "AuthenticationSchemes")))
                .Order(StringComparer.Ordinal))
            + ";mvc="
            +
        string.Join(";", e.GetProperty("MvcAuthorizationFilters").EnumerateArray().Select(a => a.GetString()!).Order(StringComparer.Ordinal));

    public static string[] Validate(string actual, string manifest)
    {
        using var routes = JsonDocument.Parse(actual);
        using var review = JsonDocument.Parse(manifest);
        var records = review.RootElement.GetProperty("records").EnumerateArray().ToDictionary(e => e.GetProperty("id").GetString()!, StringComparer.Ordinal);
        var errors = new List<string>();
        var found = new HashSet<string>();
        foreach (var e in routes.RootElement.EnumerateArray())
        {
            var id = Id(e);
            found.Add(id);
            if (e.GetProperty("Controller").GetString()!.Contains(".Infrastructure.", StringComparison.Ordinal))
                errors.Add("SERVICE_DISCOVERED_AS_CONTROLLER:" + id);
            if (!records.TryGetValue(id, out var r))
            {
                errors.Add("NEW_ROUTE_REQUIRES_REVIEW:" + id);
                continue;
            }
            if (!r.TryGetProperty("identityRealm", out var realm) || string.IsNullOrWhiteSpace(realm.GetString()))
                errors.Add("IDENTITY_REALM_REQUIRED:" + id);
            if (Signature(e) != r.GetProperty("authorizationSignature").GetString())
                errors.Add("AUTHORIZATION_OR_REALM_DRIFT:" + id);
            if (r.GetProperty("productScoped").GetBoolean()
                && r.GetProperty("ownershipEvidence").GetArrayLength() == 0
                && string.IsNullOrWhiteSpace(r.GetProperty("trackedGap").GetString()))
                errors.Add("OWNERSHIP_EVIDENCE_OR_TRACKED_GAP_REQUIRED:" + id);
        }
        foreach (var id in records.Keys.Except(found))
            errors.Add("REMOVED_ROUTE_REQUIRES_REVIEW:" + id);
        return errors.ToArray();
    }
}

public sealed class EndpointReviewGateTests
{
    [Fact]
    public void Ownership_evidence_names_code_that_exists()
    {
        const BindingFlags anyMember = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance;
        var types = new[] { typeof(Program).Assembly, typeof(TaskAccessPolicy).Assembly, typeof(ICurrentUserService).Assembly }
            .SelectMany(assembly => assembly.GetTypes())
            .ToLookup(type => type.Name, StringComparer.Ordinal);
        var missing = JsonNode.Parse(EndpointReviewGate.Manifest())!["records"]!.AsArray()
            .SelectMany(record => record!["ownershipEvidence"]!.AsArray())
            .Select(evidence => evidence!.GetValue<string>().Split(' ')[0])
            .Distinct(StringComparer.Ordinal)
            .Where(name => name.Split('.') is not [var type, var method]
                || !types[type].Any(candidate => candidate.GetMethods(anyMember).Any(member => member.Name == method)))
            .ToArray();
        Assert.Empty(missing);
    }

    // Real routing is passed to this same gate by RouteAuthorizationTests.
    [Theory]
    [InlineData("new-route", "NEW_ROUTE_REQUIRES_REVIEW")]
    [InlineData("anonymous", "AUTHORIZATION_OR_REALM_DRIFT")]
    [InlineData("realm", "AUTHORIZATION_OR_REALM_DRIFT")]
    [InlineData("service-controller", "SERVICE_DISCOVERED_AS_CONTROLLER")]
    [InlineData("missing-realm", "IDENTITY_REALM_REQUIRED")]
    [InlineData("missing-ownership", "OWNERSHIP_EVIDENCE_OR_TRACKED_GAP_REQUIRED")]
    public void Route_and_auth_expansion_never_auto_approve(string mutation, string expected)
    {
        var manifest = EndpointReviewGate.Manifest();
        var records = JsonNode.Parse(manifest)!["records"]!.AsArray();
        // Build the existing reviewed metadata row without needing a server for
        // policy mutation tests. The actual runtime set is checked separately.
        var first = records.First(r => r!["authorizationSignature"]!.GetValue<string>().Equals("anonymous=false;auth=||;mvc=NormalUserOnly", StringComparison.Ordinal))!;
        var parts = first["id"]!.GetValue<string>().Split('|');
        var row = new JsonObject
        {
            ["Verbs"] = new JsonArray(parts[0].Split(',').Select(x => (JsonNode?)JsonValue.Create(x)).ToArray()),
            ["Path"] = parts[1],
            ["Controller"] = parts[2],
            ["Handler"] = parts[3],
            ["AllowAnonymous"] = false,
            ["Authorization"] = new JsonArray(new JsonObject { ["Policy"] = null, ["Roles"] = null, ["AuthenticationSchemes"] = null }),
            ["MvcAuthorizationFilters"] = new JsonArray("NormalUserOnly")
        };
        if (mutation == "new-route")
            row["Path"] = "unreviewed-new-route";
        if (mutation == "anonymous")
            row["AllowAnonymous"] = true;
        if (mutation == "realm")
            row["MvcAuthorizationFilters"] = new JsonArray();
        if (mutation == "service-controller")
            row["Controller"] = "TaskRite.Api.Infrastructure.NewService";
        if (mutation == "missing-realm")
            first["identityRealm"] = "";
        if (mutation == "missing-ownership")
        {
            first["productScoped"] = true;
            first["ownershipEvidence"] = new JsonArray();
            first["trackedGap"] = "";
        }
        manifest = JsonNode.Parse(manifest)!.AsObject().ToJsonString();
        var modified = JsonNode.Parse(manifest)!;
        modified["records"] = records.DeepClone();
        manifest = modified.ToJsonString();
        var errors = EndpointReviewGate.Validate(new JsonArray(row).ToJsonString(), manifest);
        Assert.Contains(errors, e => e.StartsWith(expected, StringComparison.Ordinal));
    }
}
