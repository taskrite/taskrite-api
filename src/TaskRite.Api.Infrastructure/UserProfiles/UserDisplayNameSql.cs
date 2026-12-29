namespace TaskRite.Api.Infrastructure.UserProfiles;

internal static class UserDisplayNameSql
{
    /// <summary>Full name, else first name, else username. Expects the aliases <c>u</c> (Users) and <c>up</c> (User_Profiles).</summary>
    public const string Expression = @"COALESCE(
                NULLIF(LTRIM(RTRIM(CONCAT(up.Name, ' ', up.Surname))), ''),
                NULLIF(LTRIM(RTRIM(up.Name)), ''),
                NULLIF(LTRIM(RTRIM(u.Username)), ''),
                N'User'
            )";
}
