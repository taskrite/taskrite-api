using System.Text.Json;

namespace TaskRite.Api.Infrastructure.Messaging;

public static class MessagingJson
{
    public static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web);
}


