using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using TaskRite.Api.Application.Common;

namespace TaskRite.Api.Infrastructure.Serialization;

/// <summary>
/// Make SQL timestamps unambiguous on HTTP and SignalR without changing wall-clock inputs. Calendar events with a time
/// are moments and leave in UTC; all-day events keep their calendar days, without an offset.
/// </summary>
public static class BusinessTimestampJson
{
    public static void Configure(JsonSerializerOptions options)
    {
        options.TypeInfoResolver = options.TypeInfoResolver?.WithAddedModifier(ConfigureType)
            ?? new DefaultJsonTypeInfoResolver { Modifiers = { ConfigureType } };
    }

    private static void ConfigureType(JsonTypeInfo info)
    {
        // These stores explicitly write SYSUTCDATETIME/DateTime.UtcNow, unlike legacy business tables.
        var utcStore = info.Type.Namespace is string ns &&
            (ns.StartsWith("TaskRite.Api.Application.Audit", StringComparison.Ordinal)
             || ns.StartsWith("TaskRite.Api.Application.Checkout", StringComparison.Ordinal));
        SendTimedEventsInUtc(info);
        foreach (var property in info.Properties)
        {
            var name = property.Name.Replace("_", "", StringComparison.Ordinal).ToLowerInvariant();
            var isUtc = name.EndsWith("utc", StringComparison.Ordinal);
            var instant = isUtc || name.EndsWith("at", StringComparison.Ordinal)
                || name is "timestamp" or "createddate" or "updateddate" or "insertdatetime"
                    or "lastactivity" or "lasteventat";
            if (!instant || property.CustomConverter is not null)
                continue;
            var utc = isUtc || utcStore;
            if (property.PropertyType == typeof(DateTime))
                property.CustomConverter = new TimestampConverter(utc);
            if (property.PropertyType == typeof(DateTime?))
                property.CustomConverter = new NullableTimestampConverter(utc);
        }
    }

    private static void SendTimedEventsInUtc(JsonTypeInfo info)
    {
        var isAllDay = Find(info, "allday")?.Get;
        if (isAllDay is null)
            return;
        foreach (var name in (string[])["startdatetime", "enddatetime"])
        {
            if (Find(info, name) is not { Get: { } read } property)
                continue;
            property.Get = item => read(item) is DateTime moment && isAllDay(item) is false
                ? TurkeyTime.ToOffset(moment).UtcDateTime
                : read(item);
        }
    }

    private static JsonPropertyInfo? Find(JsonTypeInfo info, string name)
        => info.Properties.FirstOrDefault(property => property.Name.Equals(name, StringComparison.OrdinalIgnoreCase));

    private static DateTimeOffset Offset(DateTime value, bool utc) => utc && value.Kind == DateTimeKind.Unspecified
        ? new DateTimeOffset(DateTime.SpecifyKind(value, DateTimeKind.Utc)) : TurkeyTime.ToOffset(value);

    private sealed class TimestampConverter(bool utc) : JsonConverter<DateTime>
    {
        public override DateTime Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options) => reader.GetDateTime();
        public override void Write(Utf8JsonWriter writer, DateTime value, JsonSerializerOptions options) => writer.WriteStringValue(Offset(value, utc));
    }

    private sealed class NullableTimestampConverter(bool utc) : JsonConverter<DateTime?>
    {
        public override DateTime? Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options) => reader.TokenType == JsonTokenType.Null ? null : reader.GetDateTime();
        public override void Write(Utf8JsonWriter writer, DateTime? value, JsonSerializerOptions options)
        {
            if (value.HasValue)
                writer.WriteStringValue(Offset(value.Value, utc));
            else
                writer.WriteNullValue();
        }
    }
}
