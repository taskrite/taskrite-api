namespace TaskRite.Api.Application.Cdn;

/// <summary>The kinds of records files belong to. The name is stored with the file and is the first folder of its path.</summary>
public static class CdnModules
{
    public const string Tasks = "tasks";
    public const string Tickets = "tickets";
    public const string Chat = "chat";
    public const string General = "general";
    /// <summary>Files of customer tickets have their own endpoints; <c>/api/cdn</c> never accepts or serves them.</summary>
    public const string CustomerTickets = "customer-tickets";

    /// <summary>Every module that owns files in storage.</summary>
    public static readonly IReadOnlyList<string> All = new[] { Tasks, Tickets, Chat, General, CustomerTickets };

    private static readonly HashSet<string> CdnApiModules = new(StringComparer.OrdinalIgnoreCase) { Tasks, Tickets, Chat, General };

    /// <summary>Whether <c>/api/cdn</c> works with this module.</summary>
    public static bool IsCdnApiModule(string? module) => module != null && CdnApiModules.Contains(module);
}
