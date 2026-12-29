using System.Collections.Concurrent;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using TaskRite.Api.Application.GitLabIntegrations;
using TaskRite.Api.Application.Security;
using TaskRite.Api.Infrastructure.Common;
using TaskRite.Api.Infrastructure.GitLabIntegrations;
using Xunit;

namespace TaskRite.Api.Tests;

public sealed class GitLabEgressSecurityTests
{
    [Theory]
    [InlineData("http://127.0.0.1")]
    [InlineData("https://localhost")]
    [InlineData("https://localhost.")]
    [InlineData("https://a.localhost")]
    [InlineData("https://127.1")]
    [InlineData("https://2130706433")]
    [InlineData("https://0x7f000001")]
    [InlineData("https://0177.0.0.1")]
    [InlineData("https://10.0.0.1")]
    [InlineData("https://192.168.1.10")]
    [InlineData("https://[::1]")]
    [InlineData("https://[fc00::1]")]
    [InlineData("https://169.254.169.254")]
    [InlineData("https://[fd00:ec2::254]")]
    [InlineData("https://userinfo:credential@gitlab.fixture.test")]
    [InlineData("https://gitlab.fixture.test:8443")]
    [InlineData("file:///etc/passwd")]
    [InlineData("https://gitlab.fixture.test/#fragment")]
    [InlineData("https://gitlab.fixture.test/?token=synthetic")]
    public async Task Saas_rejects_unsafe_base_urls_before_any_socket(string url)
    {
        var dns = new FixtureDns(IPAddress.Parse("93.184.216.34"));
        var policy = new GitLabEgressPolicy(Config(), dns);
        Assert.False((await policy.ValidateAsync(url, baseUrl: true)).IsAllowed);
    }

    [Theory]
    [InlineData("10.1.2.3")]
    [InlineData("172.16.0.1")]
    [InlineData("192.168.1.1")]
    [InlineData("169.254.169.254")]
    [InlineData("100.100.100.200")]
    [InlineData("127.0.0.1")]
    [InlineData("::1")]
    [InlineData("fc00::1")]
    [InlineData("fe80::1")]
    [InlineData("fd00:ec2::254")]
    [InlineData("::ffff:10.0.0.1")]
    [InlineData("::127.0.0.1")]
    [InlineData("64:ff9b::a9fe:a9fe")]
    [InlineData("2002:7f00:1::")]
    [InlineData("2001:db8::1")]
    public async Task Saas_rejects_public_host_resolving_to_nonpublic_ipv4_ipv6_or_transition_address(string address)
    {
        var policy = new GitLabEgressPolicy(Config(("GitLab:Egress:AllowPrivateNetworks", "true")), new FixtureDns(IPAddress.Parse(address)));
        Assert.False((await policy.ValidateAsync("https://gitlab.fixture.test")).IsAllowed);
    }

    [Fact]
    public async Task Dns_rebinding_is_rejected_at_connection_time_with_no_socket_attempt()
    {
        var dns = new FixtureDns(new[] { IPAddress.Parse("93.184.216.34") }, new[] { IPAddress.Parse("10.0.0.7") });
        var policy = new GitLabEgressPolicy(Config(), dns);
        var sockets = 0;
        using var transport = OutboundHttpMessageHandlerFactory.Create(() => policy.NetworkOptions, dns, (_, _) =>
        {
            sockets++;
            throw new InvalidOperationException("Socket must not be reached.");
        });
        using var client = new HttpClient(new GitLabEgressHandler(policy) { InnerHandler = transport });
        var exception = await Assert.ThrowsAsync<HttpRequestException>(() => client.GetAsync("https://gitlab.fixture.test/api/v4/projects/1"));
        Assert.Equal(0, sockets);
        Assert.Equal(2, dns.Calls);
        Assert.DoesNotContain("10.0.0.7", exception.ToString());
    }

    [Fact]
    public async Task Mixed_connection_time_dns_answer_is_rejected_instead_of_filtering_private_addresses()
    {
        var dns = new FixtureDns(new[] { IPAddress.Parse("93.184.216.34") }, new[] { IPAddress.Parse("93.184.216.34"), IPAddress.Parse("10.0.0.7") });
        var policy = new GitLabEgressPolicy(Config(), dns);
        var sockets = 0;
        using var transport = OutboundHttpMessageHandlerFactory.Create(() => policy.NetworkOptions, dns, (_, _) =>
        {
            sockets++;
            throw new InvalidOperationException();
        });
        using var client = new HttpClient(new GitLabEgressHandler(policy) { InnerHandler = transport });
        await Assert.ThrowsAsync<HttpRequestException>(() => client.GetAsync("https://gitlab.fixture.test/api/v4/projects/1"));
        Assert.Equal(0, sockets);
    }

    [Fact]
    public async Task Real_https_request_uses_checked_ip_and_delivers_token_only_to_approved_fixture()
    {
        await using var fixture = new GitLabTlsFixture();
        var dns = new FixtureDns(new[] { IPAddress.Parse("93.184.216.34") }, new[] { IPAddress.Parse("93.184.216.35") });
        var policy = new GitLabEgressPolicy(Config(), dns);
        using var transport = fixture.Transport(policy, dns);
        Assert.False(transport.AllowAutoRedirect);
        Assert.False(transport.UseProxy);
        using var client = new HttpClient(new GitLabEgressHandler(policy) { InnerHandler = transport });
        client.DefaultRequestHeaders.Add("PRIVATE-TOKEN", "synthetic-public-token");
        using var response = await client.GetAsync("https://gitlab.fixture.test/api/v4/projects/1/repository/branches");
        Assert.True(response.IsSuccessStatusCode);
        Assert.Equal("93.184.216.35", fixture.CheckedEndpoints.Single().Address.ToString());
        Assert.Equal(443, fixture.CheckedEndpoints.Single().Port);
        Assert.Contains("PRIVATE-TOKEN: synthetic-public-token", fixture.Requests.Single(), StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("https://private.fixture.test/metadata")]
    [InlineData("https://different-public.fixture.test/collect")]
    public async Task Real_redirect_is_rejected_without_second_connection_or_token_in_exception(string redirect)
    {
        await using var fixture = new GitLabTlsFixture(redirect);
        var dns = new FixtureDns(IPAddress.Parse("93.184.216.34"));
        var policy = new GitLabEgressPolicy(Config(), dns);
        using var transport = fixture.Transport(policy, dns);
        using var client = new HttpClient(new GitLabEgressHandler(policy) { InnerHandler = transport });
        client.DefaultRequestHeaders.Add("PRIVATE-TOKEN", "synthetic-redirect-token");
        var exception = await Assert.ThrowsAsync<OutboundEgressPolicyException>(() => client.GetAsync("https://gitlab.fixture.test/api/v4/projects/1"));
        Assert.Single(fixture.CheckedEndpoints);
        Assert.Single(fixture.Requests);
        Assert.DoesNotContain("synthetic-redirect-token", exception.ToString());
        Assert.DoesNotContain(redirect, exception.ToString());
    }

    [Fact]
    public async Task Enterprise_private_gitlab_requires_deployment_opt_in_and_keeps_metadata_blocked()
    {
        await using var fixture = new GitLabTlsFixture();
        var dns = new FixtureDns(IPAddress.Parse("10.20.30.40"));
        var denied = new GitLabEgressPolicy(Config(("Deployment:Mode", "Enterprise")), dns);
        Assert.False((await denied.ValidateAsync("https://gitlab.fixture.test")).IsAllowed);
        var config = Config(("Deployment:Mode", "Enterprise"), ("GitLab:Egress:AllowPrivateNetworks", "true"));
        var allowed = new GitLabEgressPolicy(config, dns);
        using var transport = fixture.Transport(allowed, dns);
        using var client = new HttpClient(new GitLabEgressHandler(allowed) { InnerHandler = transport });
        using var response = await client.GetAsync("https://gitlab.fixture.test/api/v4/projects/1");
        Assert.True(response.IsSuccessStatusCode);
        Assert.Equal("10.20.30.40", fixture.CheckedEndpoints.Single().Address.ToString());
        Assert.True((await allowed.ValidateAsync("https://10.20.30.40")).IsAllowed);
        Assert.False((await new GitLabEgressPolicy(config, new FixtureDns(IPAddress.Parse("fd00:ec2::254"))).ValidateAsync("https://gitlab.fixture.test")).IsAllowed);
        Assert.False((await new GitLabEgressPolicy(config, new FixtureDns(IPAddress.Parse("169.254.169.254"))).ValidateAsync("https://gitlab.fixture.test")).IsAllowed);
    }

    [Fact]
    public async Task Enterprise_custom_port_and_http_require_explicit_server_config_and_cannot_enable_SaaS_http()
    {
        var dns = new FixtureDns(IPAddress.Parse("10.20.30.40"));
        var enterprise = Config(
            ("Deployment:Mode", "Enterprise"),
            ("GitLab:Egress:AllowPrivateNetworks", "true"),
            ("GitLab:Egress:AllowHttp", "true"),
            ("GitLab:Egress:AllowedPorts:0", "8080"));
        Assert.True((await new GitLabEgressPolicy(enterprise, dns).ValidateAsync("http://gitlab.fixture.test:8080")).IsAllowed);
        var saas = Config(("GitLab:Egress:AllowPrivateNetworks", "true"), ("GitLab:Egress:AllowHttp", "true"), ("GitLab:Egress:AllowedPorts:0", "8080"));
        Assert.False((await new GitLabEgressPolicy(saas, dns).ValidateAsync("http://gitlab.fixture.test:8080")).IsAllowed);
    }

    [Fact]
    public async Task Named_client_does_not_log_tokens_and_sanitizes_transport_exception_details()
    {
        var token = "synthetic-exception-token";
        var logs = new CapturedLogs();
        var services = new ServiceCollection();
        services.AddLogging(builder => builder.AddProvider(logs).SetMinimumLevel(LogLevel.Trace));
        services.AddSingleton<IGitLabEgressPolicy>(new GitLabEgressPolicy(Config(), new FixtureDns(IPAddress.Parse("93.184.216.34"))));
        services.AddSingleton<IOutboundDnsResolver>(new FixtureDns(IPAddress.Parse("93.184.216.34")));
        services.AddTaskRiteGitLabHttpClient();
        services.AddHttpClient("GitLab").ConfigurePrimaryHttpMessageHandler(() => new ExplodingHandler(token));
        await using var provider = services.BuildServiceProvider();
        using var client = provider.GetRequiredService<IHttpClientFactory>().CreateClient("GitLab");
        client.DefaultRequestHeaders.Add("PRIVATE-TOKEN", token);
        client.DefaultRequestHeaders.Authorization = new("Bearer", token);
        var exception = await Assert.ThrowsAsync<HttpRequestException>(() => client.GetAsync("https://gitlab.fixture.test/api/v4/projects/1"));
        Assert.DoesNotContain(token, exception.ToString());
        Assert.DoesNotContain(logs.Messages, message => message.Contains(token, StringComparison.Ordinal));
        Assert.Empty(logs.Messages.Where(message => message.Contains("Start processing HTTP request", StringComparison.Ordinal)));
    }

    [Theory]
    [InlineData("https://gitlab.fixture.test/a", "https://gitlab.fixture.test/b", true)]
    [InlineData("https://gitlab.fixture.test", "https://attacker.fixture.test", false)]
    [InlineData("https://gitlab.fixture.test", "https://gitlab.fixture.test:8443", false)]
    public void Stored_token_origin_binding_includes_scheme_host_and_port(string previous, string next, bool same)
        => Assert.Equal(same, GitLabEgressPolicy.SameOrigin(previous, next));

    private static IConfiguration Config(params (string Key, string Value)[] values)
    {
        var data = new Dictionary<string, string?> { ["Deployment:Mode"] = "SaaS" };
        foreach (var pair in values)
            data[pair.Key] = pair.Value;
        return new ConfigurationBuilder().AddInMemoryCollection(data).Build();
    }

    private sealed class FixtureDns : IOutboundDnsResolver
    {
        private readonly IPAddress[][] _answers;
        private int _calls;
        public int Calls => _calls;
        public FixtureDns(params IPAddress[] addresses) => _answers = new[] { addresses };
        public FixtureDns(params IPAddress[][] answers) => _answers = answers;

        public Task<IPAddress[]> GetHostAddressesAsync(string host, CancellationToken cancellationToken = default)
            => Task.FromResult(_answers[Math.Min(Interlocked.Increment(ref _calls) - 1, _answers.Length - 1)]);
    }

    private sealed class ExplodingHandler(string secret) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => throw new HttpRequestException("Untrusted transport diagnostic: " + secret);
    }

    private sealed class CapturedLogs : ILoggerProvider
    {
        public ConcurrentQueue<string> Messages { get; } = new();
        public ILogger CreateLogger(string categoryName) => new Capture(Messages);
        public void Dispose() { }

        private sealed class Capture(ConcurrentQueue<string> messages) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
            public bool IsEnabled(LogLevel logLevel) => true;

            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
                => messages.Enqueue(formatter(state, exception));
        }
    }
}

internal sealed class GitLabTlsFixture : IAsyncDisposable
{
    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    private readonly CancellationTokenSource _stop = new();
    private readonly X509Certificate2 _certificate;
    private readonly Task _server;
    private readonly string? _redirect;
    public ConcurrentQueue<string> Requests { get; } = new();
    public ConcurrentQueue<IPEndPoint> CheckedEndpoints { get; } = new();

    public GitLabTlsFixture(string? redirect = null)
    {
        _redirect = redirect;
        using var rsa = RSA.Create(2048);
        var request = new CertificateRequest("CN=gitlab.fixture.test", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        var names = new SubjectAlternativeNameBuilder();
        names.AddDnsName("gitlab.fixture.test");
        request.CertificateExtensions.Add(names.Build());
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
        using var generated = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-1), DateTimeOffset.UtcNow.AddHours(1));
        // Schannel on Windows requires an imported key handle for server TLS.
        // This synthetic test key is not installed in a certificate store.
        _certificate = new X509Certificate2(generated.Export(X509ContentType.Pfx), (string?)null, X509KeyStorageFlags.DefaultKeySet);
        _listener.Start();
        _server = ServeAsync();
    }

    public SocketsHttpHandler Transport(IGitLabEgressPolicy policy, IOutboundDnsResolver resolver)
    {
        var handler = OutboundHttpMessageHandlerFactory.Create(() => policy.NetworkOptions, resolver, ConnectAsync);
        handler.SslOptions.CertificateChainPolicy = new X509ChainPolicy { TrustMode = X509ChainTrustMode.CustomRootTrust, RevocationMode = X509RevocationMode.NoCheck };
        handler.SslOptions.CertificateChainPolicy.CustomTrustStore.Add(_certificate);
        return handler;
    }

    private async ValueTask<Stream> ConnectAsync(IPEndPoint checkedEndpoint, CancellationToken cancellationToken)
    {
        CheckedEndpoints.Enqueue(checkedEndpoint);
        var socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
        try
        {
            await socket.ConnectAsync((IPEndPoint)_listener.LocalEndpoint, cancellationToken);
            return new NetworkStream(socket, ownsSocket: true);
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }

    private async Task ServeAsync()
    {
        try
        {
            while (!_stop.IsCancellationRequested)
            {
                using var client = await _listener.AcceptTcpClientAsync(_stop.Token);
                await using var tls = new SslStream(client.GetStream());
                await tls.AuthenticateAsServerAsync(
                    new SslServerAuthenticationOptions { ServerCertificate = _certificate, EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13 },
                    _stop.Token);
                var header = new List<byte>();
                var buffer = new byte[1];
                while (header.Count < 32768)
                {
                    if (await tls.ReadAsync(buffer, _stop.Token) == 0)
                        break;
                    header.Add(buffer[0]);
                    if (header.Count >= 4 && Encoding.ASCII.GetString(header.TakeLast(4).ToArray()) == "\r\n\r\n")
                        break;
                }
                Requests.Enqueue(Encoding.ASCII.GetString(header.ToArray()));
                var response = _redirect == null ? "HTTP/1.1 200 OK\r\nContent-Type: application/json\r\nContent-Length: 2\r\nConnection: close\r\n\r\n[]"
                    : $"HTTP/1.1 302 Found\r\nLocation: {_redirect}\r\nContent-Length: 0\r\nConnection: close\r\n\r\n";
                await tls.WriteAsync(Encoding.ASCII.GetBytes(response), _stop.Token);
            }
        }
        catch (Exception error) when (_stop.IsCancellationRequested && error is OperationCanceledException or SocketException or ObjectDisposedException) { }
    }

    public async ValueTask DisposeAsync()
    {
        _stop.Cancel();
        _listener.Stop();
        await _server;
        _certificate.Dispose();
        _stop.Dispose();
    }
}
