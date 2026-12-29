namespace TaskRite.Api.Infrastructure.SupportTickets;

/// <summary>Name expressions over an alias of <c>dbo.User_Profiles</c>.</summary>
internal static class SupportTicketUserNameSql
{
    /// <summary>First name and surname; NULL when one of them is missing.</summary>
    public static string FullName(string profile)
        => $"CASE WHEN {profile}.Name IS NOT NULL AND {profile}.Surname IS NOT NULL THEN CONCAT({profile}.Name, ' ', {profile}.Surname) END";

    /// <summary>Whatever the profile has of the name; NULL when it is blank.</summary>
    public static string AnyName(string profile)
        => $"NULLIF(LTRIM(RTRIM(CONCAT({profile}.Name, ' ', {profile}.Surname))), '')";
}
