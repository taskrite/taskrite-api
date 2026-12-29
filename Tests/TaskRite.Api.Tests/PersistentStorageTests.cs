using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.FileProviders;
using TaskRite.Api.Infrastructure.Cdn;
using TaskRite.Api.Infrastructure.Common;
using Xunit;

namespace TaskRite.Api.Tests;

public sealed class PersistentStorageTests : IDisposable
{
    private readonly string _temporary = Path.Combine(Path.GetTempPath(), "taskrite-storage-test-" + Guid.NewGuid().ToString("N"));

    private IConfiguration Config(string root) => new ConfigurationBuilder().AddInMemoryCollection(
        new Dictionary<string, string?> { ["FileStorage:RootPath"] = root }).Build();

    private CdnStorage CreateCdnStorage(string release, string root) => new(new PrivateStorageRouter(
        Config(root), new TestEnvironment(Path.Combine(_temporary, release)), new DeferredR2Storage(Config(root))));

    [Theory]
    [InlineData("tasks")]
    [InlineData("tickets")]
    [InlineData("chat")]
    [InlineData("general")]
    public async Task Cdn_reconstructed_application_reads_same_reference_after_content_root_changes(string module)
    {
        var root = Path.Combine(_temporary, "persistent");
        var before = CreateCdnStorage("release-a", root);
        var payload = "test attachment"u8.ToArray();
        var reference = await before.SaveAsync(module, 10, "test.txt", (s, ct) => s.WriteAsync(payload, ct).AsTask());
        var after = CreateCdnStorage("release-b", root);
        Assert.Equal(payload, await after.ReadAsync(reference));
        Assert.Equal($"{module}/10/test.txt", reference);
        Assert.True(File.Exists(Path.Combine(root, "uploads", module, "10", "test.txt")));
    }

    [Theory]
    [InlineData("../outside")]
    [InlineData("/absolute")]
    [InlineData("C:\\outside")]
    [InlineData("chat/../outside")]
    [InlineData("chat\\..\\outside")]
    public void Traversal_and_absolute_references_are_rejected(string value) =>
        Assert.Throws<InvalidOperationException>(() => FileStoragePaths.Resolve(_temporary, value));

    [Fact]
    public async Task Failed_write_leaves_no_partial_file_and_existing_file_cannot_be_overwritten()
    {
        var file = Path.Combine(_temporary, "uploads", "file.txt");
        await Assert.ThrowsAsync<IOException>(() => FileStoragePaths.WriteNewAsync(file, (_, _) => throw new IOException("interrupted"), default));
        Assert.Empty(Directory.GetFiles(Path.GetDirectoryName(file)!));
        await FileStoragePaths.WriteNewAsync(file, (s, ct) => s.WriteAsync("original"u8.ToArray(), ct).AsTask(), default);
        await Assert.ThrowsAsync<IOException>(() => FileStoragePaths.WriteNewAsync(file, (s, ct) => s.WriteAsync("replacement"u8.ToArray(), ct).AsTask(), default));
        Assert.Equal("original", await File.ReadAllTextAsync(file));
        Assert.Single(Directory.GetFiles(Path.GetDirectoryName(file)!));
    }

    [Fact]
    public void Legacy_roots_remain_default_and_avatar_url_layout_is_preserved()
    {
        var env = new TestEnvironment(Path.Combine(_temporary, "legacy"));
        var defaults = new FileStoragePaths(new ConfigurationBuilder().Build(), env);
        Assert.Equal(Path.Combine(env.ContentRootPath, "uploads"), defaults.CdnRoot);
        var persistent = new FileStoragePaths(Config(Path.Combine(_temporary, "persistent")), env);
        Assert.Equal(Path.Combine(_temporary, "persistent", "wwwroot", "uploads", "avatars"), persistent.AvatarRoot);
        Assert.NotEqual(persistent.AvatarRoot, persistent.CdnRoot);
    }

    public void Dispose()
    {
        // This randomly-named test-owned tree is the only deletion target.
        if (Directory.Exists(_temporary))
            Directory.Delete(_temporary, true);
    }

    private sealed class TestEnvironment(string root) : IWebHostEnvironment
    {
        public string EnvironmentName { get; set; } = "Development";
        public string ApplicationName { get; set; } = "StorageTests";
        public string ContentRootPath { get; set; } = root;
        public string WebRootPath { get; set; } = Path.Combine(root, "wwwroot");
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
        public IFileProvider WebRootFileProvider { get; set; } = new NullFileProvider();
    }
}
