namespace TaskRite.Api.Application.CustomerTicketing;

/// <summary>Who wrote a ticket message or uploaded a ticket file, as stored in the database.</summary>
public static class CustomerTicketSenderTypes
{
    public const string Operations = "operations";
    public const string Customer = "customer";
    public const string System = "system";
}
