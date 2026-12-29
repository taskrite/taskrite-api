using System.Text.Json;
using Microsoft.Extensions.Configuration;
using TaskRite.Api.Infrastructure.GitLabIntegrations;

// Standalone process-restart acceptance. Only fixed synthetic keys/secrets are supported.
if (args.Length != 2 || args[0] is not ("write" or "read" or "rotate"))
    return 2;
var rotated = args[0] == "rotate";
var settings = new Dictionary<string, string?>
{
    ["GitLab:TokenProtection:EncryptionKeyId"] = rotated ? "probe-new" : "probe-old",
    ["GitLab:TokenProtection:EncryptionKey"] = Convert.ToBase64String(Enumerable.Repeat(rotated ? (byte)92 : (byte)91, 32).ToArray())
};
if (rotated)
    settings["GitLab:TokenProtection:PreviousKeys:probe-old"] = Convert.ToBase64String(Enumerable.Repeat((byte)91, 32).ToArray());
var protector = new GitLabTokenProtector(new ConfigurationBuilder().AddInMemoryCollection(settings).Build());
const string secret = "synthetic-process-restart-secret";
if (args[0] == "write")
    await File.WriteAllTextAsync(
        args[1],
        JsonSerializer.Serialize(new[] { protector.Protect(secret, 17, 1, "https://gitlab.fixture.test") }));
else
{
    var values = JsonSerializer.Deserialize<string[]>(await File.ReadAllTextAsync(args[1]))!;
    if (values.Any(value => protector.Unprotect(value, 17, 1, "https://gitlab.fixture.test", 3) != secret))
        return 1;
}
Console.WriteLine(JsonSerializer.Serialize(new { step = args[0], status = "PASS" }));
return 0;
