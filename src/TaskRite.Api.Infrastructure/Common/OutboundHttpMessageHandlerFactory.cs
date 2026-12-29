using System.Net;
using System.Net.Sockets;
using TaskRite.Api.Application.Security;

namespace TaskRite.Api.Infrastructure.Common;

public static class OutboundHttpMessageHandlerFactory
{
    // The optional connector is a test
    // seam for isolated TLS fixtures, never a request/config-controlled setting.
    public static SocketsHttpHandler Create(Func<OutboundEgressOptions> options, IOutboundDnsResolver resolver,
        Func<IPEndPoint, CancellationToken, ValueTask<Stream>>? connector = null)
    {
        return new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            UseProxy = false,
            ConnectTimeout = TimeSpan.FromSeconds(options().NormalizedConnectTimeoutSeconds),
            ConnectCallback = async (context, cancellationToken) =>
            {
                var currentOptions = options();
                var addresses = await resolver.GetHostAddressesAsync(context.DnsEndPoint.Host, cancellationToken);
                if (addresses.Length == 0 || addresses.Any(address => !OutboundUrlGuard.IsAddressAllowed(address, currentOptions)))
                    throw new OutboundEgressPolicyException();
                Exception? lastError = null;

                foreach (var address in addresses.Where(address => OutboundUrlGuard.IsAddressAllowed(address, currentOptions)))
                {
                    // Exactly the checked address is used for the socket; no second
                    // DNS lookup can replace it between validation and connection.
                    if (connector != null)
                        return await connector(new IPEndPoint(address, context.DnsEndPoint.Port), cancellationToken);
                    var socket = new Socket(address.AddressFamily, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
                    try
                    {
                        await socket.ConnectAsync(new IPEndPoint(address, context.DnsEndPoint.Port), cancellationToken);
                        return new NetworkStream(socket, ownsSocket: true);
                    }
                    catch (Exception ex)
                    {
                        lastError = ex;
                        socket.Dispose();
                    }
                }

                throw new HttpRequestException("Could not connect to an allowed destination address.", lastError);
            }
        };
    }
}
