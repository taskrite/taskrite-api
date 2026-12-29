namespace TaskRite.Api.Application.Common;

public static class SignalRGroupNames
{
    public static string Product(int productId) => $"product_{productId}";

    public static string Chat(int groupId) => $"group_{groupId}";
}

