using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using TaskRite.Api.Application.Audit.Models;
using TaskRite.Api.Application.Calendar.Models;
using TaskRite.Api.Application.Common;
using TaskRite.Api.Infrastructure.Serialization;
using Xunit;

namespace TaskRite.Api.Tests;

public sealed class BusinessTimestampTests
{
    private static JsonSerializerOptions Options()
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        BusinessTimestampJson.Configure(options);
        return options;
    }

    [Fact]
    public void Sql_business_dates_include_Turkey_offset_and_keep_the_same_instant_as_UTC()
    {
        var local = new DateTime(2026, 11, 4, 12, 0, 0);
        var utc = new DateTime(2026, 11, 4, 9, 0, 0, DateTimeKind.Utc);
        var json = JsonSerializer.Serialize(new { CreatedAt = local, Timestamp = utc, CompletedAt = (DateTime?)null }, Options());
        using var document = JsonDocument.Parse(json);
        var created = document.RootElement.GetProperty("createdAt").GetDateTimeOffset();
        var timestamp = document.RootElement.GetProperty("timestamp").GetDateTimeOffset();
        Assert.Equal(TimeSpan.FromHours(3), created.Offset);
        Assert.Equal(timestamp, created);
        Assert.Equal(JsonValueKind.Null, document.RootElement.GetProperty("completedAt").ValueKind);
    }

    [Fact]
    public void UTC_named_fields_keep_UTC_even_when_SQL_loses_DateTime_kind()
    {
        var json = JsonSerializer.Serialize(new { CreatedAtUtc = new DateTime(2026, 11, 4, 9, 0, 0) }, Options());
        using var document = JsonDocument.Parse(json);
        Assert.Equal(TimeSpan.Zero, document.RootElement.GetProperty("createdAtUtc").GetDateTimeOffset().Offset);
    }

    [Fact]
    public void UTC_stores_use_their_actual_storage_convention()
    {
        var value = new ProductAuditLogListItemDto { CreatedAt = new DateTime(2026, 11, 4, 9, 0, 0) };
        using var document = JsonDocument.Parse(JsonSerializer.Serialize(value, Options()));
        Assert.Equal(TimeSpan.Zero, document.RootElement.GetProperty("createdAt").GetDateTimeOffset().Offset);
    }

    [Fact]
    public void Calendar_wall_times_and_date_only_fields_are_not_reinterpreted()
    {
        var date = new DateTime(2026, 11, 4, 12, 0, 0);
        var value = new { StartDateTime = date, DueDate = date.Date, Date = date.Date };
        Assert.Equal(JsonSerializer.Serialize(value, new JsonSerializerOptions(JsonSerializerDefaults.Web)), JsonSerializer.Serialize(value, Options()));
    }

    [Fact]
    public void Incoming_calendar_and_timestamp_contracts_remain_compatible()
    {
        var value = JsonSerializer.Deserialize<Input>("""{"createdAt":"2026-11-04T12:00:00","startDateTime":"2026-11-04T12:00:00"}""", Options())!;
        Assert.Equal(DateTimeKind.Unspecified, value.CreatedAt.Kind);
        Assert.Equal(value.StartDateTime, value.CreatedAt);
    }

    [Fact]
    public void Nullable_timestamp_keeps_its_offset()
    {
        using var document = JsonDocument.Parse(JsonSerializer.Serialize(new { UpdatedAt = (DateTime?)new DateTime(2026, 11, 4, 12, 0, 0) }, Options()));
        Assert.Equal(TimeSpan.FromHours(3), document.RootElement.GetProperty("updatedAt").GetDateTimeOffset().Offset);
    }

    [Fact]
    public void Turkey_clock_is_independent_of_the_process_timezone()
    {
        var before = DateTimeOffset.UtcNow;
        var now = TurkeyTime.ToOffset(TurkeyTime.Now);
        Assert.InRange(now, before, DateTimeOffset.UtcNow);
        Assert.Equal(TimeSpan.FromHours(3), now.Offset);
    }

    [Fact]
    public void HTTP_and_SignalR_can_use_the_same_serialization_policy()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddControllers().AddJsonOptions(o => BusinessTimestampJson.Configure(o.JsonSerializerOptions));
        services.AddSignalR().AddJsonProtocol(o => BusinessTimestampJson.Configure(o.PayloadSerializerOptions));
        using var provider = services.BuildServiceProvider();
        var http = provider.GetRequiredService<IOptions<JsonOptions>>().Value.JsonSerializerOptions;
        var hub = provider.GetRequiredService<IOptions<JsonHubProtocolOptions>>().Value.PayloadSerializerOptions;
        var value = new { Timestamp = new DateTime(2026, 11, 4, 12, 0, 0) };
        Assert.Equal(JsonSerializer.Serialize(value, http), JsonSerializer.Serialize(value, hub));
        Assert.Contains("+03:00", JsonSerializer.Serialize(value, hub));
    }

    [Fact]
    public void An_event_with_a_time_leaves_in_utc_and_an_all_day_event_keeps_its_days()
    {
        var start = new DateTime(2026, 11, 4, 12, 0, 0);
        string Json(bool allDay) => JsonSerializer.Serialize(new CalendarAgendaItemDto { StartDateTime = start, EndDateTime = start.AddHours(1), AllDay = allDay }, Options());

        Assert.Contains("\"startDateTime\":\"2026-11-04T09:00:00Z\",\"endDateTime\":\"2026-11-04T10:00:00Z\"", Json(allDay: false));
        Assert.Contains("\"startDateTime\":\"2026-11-04T12:00:00\",\"endDateTime\":\"2026-11-04T13:00:00\"", Json(allDay: true));
    }

    public sealed class Input
    {
        public DateTime CreatedAt { get; set; }
        public DateTime StartDateTime { get; set; }
    }
}
