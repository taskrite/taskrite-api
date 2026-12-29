using TaskRite.Api.Application.Common;
using TaskRite.Api.Application.Security;
using TaskRite.Api.Extensions;
using TaskRite.Api.Infrastructure.Calls;

CallEnvironment.Load(Path.Combine(Directory.GetCurrentDirectory(), ".env"));
var builder = WebApplication.CreateBuilder(args);

builder.AddTaskRiteLogging();
builder.AddTaskRiteObservability();
builder.Services.AddTaskRiteLicensing(builder.Configuration);

ConfigurationGuard.Validate(builder.Configuration, builder.Environment);

builder.Services.AddTaskRiteForwardedHeaders(builder.Configuration);
builder.Services.AddTaskRiteAuthentication(builder.Configuration);
builder.Services.AddTaskRiteCorsPolicy(builder.Configuration, builder.Environment);
builder.Services.AddTaskRiteCoreServices(builder.Configuration, builder.WebHost);
builder.Services.AddTaskRiteApplicationServices(builder.Configuration);
builder.Services.AddTaskRiteCalls(builder.Configuration);

var app = builder.Build();

if (!TurkeyTime.UsesSystemZoneData)
    app.Logger.LogWarning("Host time-zone data for Türkiye is missing or wrong; using a fixed UTC+03:00 zone. Install tzdata in the runtime image.");

app.Logger.LogInformation("Installation time zone: {TimeZone}", app.Services.GetRequiredService<InstallationTimeZone>().Id);

app.UseTaskRiteApiPipeline();

app.Run();
