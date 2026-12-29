using TaskRite.Api.Infrastructure.Common.Sql;

namespace TaskRite.Api.Infrastructure.Tasks;

/// <summary>
/// Select-list expressions shared by the task read queries. They expect the aliases <c>p</c> (Principals),
/// <c>up</c> (User_Profiles) and, for comments, <c>tc</c> (TaskComments).
/// </summary>
internal static class TaskSqlFragments
{
    /// <summary>First and last name joined by one space; empty when the profile has neither.</summary>
    public const string UserFullName = @"
                            LTRIM(RTRIM(CONCAT(
                                COALESCE(NULLIF(up.Name, ''), ''),
                                CASE
                                    WHEN ISNULL(up.Name, '') <> '' AND ISNULL(up.Surname, '') <> '' THEN ' '
                                    ELSE ''
                                END,
                                COALESCE(NULLIF(up.Surname, ''), '')
                            )))";

    /// <summary>Name of the assigned principal: the user's profile name, or the display name of any other principal.</summary>
    public const string AssigneeName = @"
                    CASE
                        WHEN p.Principal_Type = 'USER' THEN" + UserFullName + @"
                        ELSE p.Display_Name
                    END";

    /// <summary>Comment columns with the author resolved from the principal; comments without one come from automation.</summary>
    public const string CommentColumns = @"
                tc.Id,
                COALESCE(
                    CASE
                        WHEN tc.Principal_ID IS NULL THEN NULL
                        WHEN p.Principal_Type = 'USER' THEN" + UserFullName + @"
                        ELSE p.Display_Name
                    END,
                    NULLIF(tc.Author, ''),
                    'Automation'
                ) AS Author,
                tc.Principal_ID AS AuthorId,
                CASE
                    WHEN tc.Principal_ID IS NULL THEN 'AUTOMATION'
                    ELSE ISNULL(p.Principal_Type, 'UNKNOWN')
                END AS AuthorType,
                p.User_ID AS AuthorUserId,
                up.AvatarUrl AS AvatarUrl,
                up.AvatarUrl AS ProfileImageUrl,
                tc.Text,
                tc.CreatedAt";
}
