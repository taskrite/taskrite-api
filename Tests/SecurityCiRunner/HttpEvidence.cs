using System.Diagnostics;
using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Controllers;

// Passive observation of HTTP requests made by existing tests. No requests,
// middleware, auth bypass, response changes, or new assertions are introduced.
internal sealed class HttpEvidence : IObserver<DiagnosticListener>, IDisposable
{
    private readonly List<IDisposable> subscriptions = new();
    private readonly IDisposable all;
    public string CurrentTest = "";

    public HttpEvidence()
    {
        all = DiagnosticListener.AllListeners.Subscribe(this);
    }

    public void OnNext(DiagnosticListener listener)
    {
        if (listener.Name == "Microsoft.AspNetCore")
            subscriptions.Add(listener.Subscribe(new Events(this)));
    }

    public void OnCompleted() { }
    public void OnError(Exception error) { }

    public void Dispose()
    {
        all.Dispose();
        foreach (var s in subscriptions)
            s.Dispose();
    }

    private sealed class Events(HttpEvidence owner) : IObserver<KeyValuePair<string, object?>>
    {
        public void OnNext(KeyValuePair<string, object?> item)
        {
            if (!item.Key.EndsWith("HttpRequestIn.Stop", StringComparison.Ordinal)
                && !item.Key.EndsWith("HttpRequestIn.Start", StringComparison.Ordinal))
                return;
            var payload = item.Value;
            var context = payload as HttpContext ?? payload?.GetType().GetProperty("HttpContext")?.GetValue(payload) as HttpContext
                ?? payload?.GetType().GetProperty("httpContext")?.GetValue(payload) as HttpContext;
            if (context is null)
                return;
            if (item.Key.EndsWith("HttpRequestIn.Start", StringComparison.Ordinal))
            {
                context.Items["TaskRite.TestInfrastructure.TestName"] = owner.CurrentTest;
                return;
            }
            var action = context.GetEndpoint()?.Metadata.GetMetadata<ControllerActionDescriptor>();
            if (context is null || action is null || context.Connection.RemotePort == 0)
                return;
            Console.WriteLine("HTTP_OBSERVATION:" + JsonSerializer.Serialize(new
            {
                test = context.Items["TaskRite.TestInfrastructure.TestName"] as string ?? "",
                method = context.Request.Method,
                route = action.AttributeRouteInfo?.Template,
                operation = action.ControllerName + "." + action.ActionName,
                statusCode = context.Response.StatusCode,
                localPort = context.Connection.LocalPort,
                remoteLoopback = IPAddress.IsLoopback(context.Connection.RemoteIpAddress!)
            }));
        }

        public void OnCompleted() { }
        public void OnError(Exception error) { }
    }
}
