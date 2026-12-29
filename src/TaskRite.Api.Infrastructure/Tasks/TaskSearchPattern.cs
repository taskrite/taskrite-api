namespace TaskRite.Api.Infrastructure.Tasks;

public static class TaskSearchPattern
{
    public static string LiteralContains(string term) => "%" + term.Replace("~", "~~")
        .Replace("%", "~%").Replace("_", "~_").Replace("[", "~[") + "%";
}
