using System.Text.Json;
using TaskRite.Api.Infrastructure.Cdn;

namespace TaskRite.Api.Hubs;

/// <summary>
/// One hub event on its way to clients. <see cref="Args"/> drive the authorization checks; <see cref="Wire"/> is what is
/// written to the connection. Locally they are the same objects; for a peer's intent, wire is the origin's protocol JSON.
/// </summary>
internal sealed class RealtimeMessage
{
    private bool _productRead;
    private int? _product;

    public RealtimeMessage(string method, object?[] args) : this(method, args, args) { }

    private RealtimeMessage(string method, object?[] args, object?[] wire)
    {
        Method = method;
        Args = args;
        Wire = wire;
    }

    public string Method { get; }
    public object?[] Args { get; }
    public object?[] Wire { get; }
    public object? Payload => Args.FirstOrDefault();

    /// <summary>The product named in the payload (0 when it is not a number). The payload is read once, not per recipient.</summary>
    public int? Product
    {
        get
        {
            if (!_productRead)
            {
                _product = PayloadProduct(Args);
                _productRead = true;
            }
            return _product;
        }
    }

    /// <summary>Task and file events must name a product, or they would reach users outside it.</summary>
    public bool RequiresProduct => Method.StartsWith("Task", StringComparison.Ordinal)
        || Method is "CdnFileUploaded" or "CdnFileDeleted";

    /// <summary>A peer's intent carries the product its origin read, so that both instances take the same decision.</summary>
    public static RealtimeMessage FromPeer(string method, object?[] args, object?[] wire, int? product)
        => new(method, args, wire) { _product = product, _productRead = true };

    public RealtimeGroupScope WithFileEvent(RealtimeGroupScope scope) => scope with { FileEvent = Payload as CdnRealtimeEvent };

    private static int? PayloadProduct(object?[] args)
    {
        if (args.FirstOrDefault() is not { } payload)
            return null;
        var json = JsonSerializer.SerializeToElement(payload);
        if (json.ValueKind != JsonValueKind.Object)
            return null;
        if (json.TryGetProperty("productId", out var id) || json.TryGetProperty("ProductId", out id))
            return id.TryGetInt32(out var value) ? value : 0;
        return null;
    }
}
