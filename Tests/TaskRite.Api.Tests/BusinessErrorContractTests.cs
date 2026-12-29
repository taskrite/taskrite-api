using System.Reflection;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using TaskRite.Api.Application.Common;
using TaskRite.Api.Controllers;
using TaskRite.Api.Infrastructure.Tasks;
using Xunit;

namespace TaskRite.Api.Tests;

public sealed class BusinessErrorContractTests
{
    [Theory]
    [InlineData(409, "task_revision_conflict", "task_revision_conflict")]
    [InlineData(409, "task_deleted", "task_deleted")]
    [InlineData(409, "operation_changed", null)]
    [InlineData(409, "SQL password secret", null)]
    [InlineData(428, "task_revision_required", "task_revision_required")]
    [InlineData(403, "SQL password secret", null)]
    [InlineData(404, "task_deleted", null)]
    [InlineData(401, "task_deleted", null)]
    [InlineData(503, "SQL password secret", null)]
    public void TaskFailureRetainsStatusAndOnlyPublicCodes(int status, string internalCode, string? publicCode)
    {
        var result = TaskConcurrency.Failure<string>(new TaskConcurrencyException(status, internalCode));
        Assert.False(result.Succeeded);
        Assert.Equal(publicCode, result.Code);
        var action = Map(result);
        if (status == 401)
        {
            Assert.Equal(401, Assert.IsType<UnauthorizedResult>(action).StatusCode);
            return;
        }
        var wire = Assert.IsAssignableFrom<ObjectResult>(action);
        Assert.Equal(status, wire.StatusCode);
        var json = JsonSerializer.Serialize(wire.Value);
        Assert.DoesNotContain("SQL", json);
        Assert.DoesNotContain("password", json);
        if (publicCode is null)
            Assert.DoesNotContain("\"code\"", json);
        else
            Assert.Equal(publicCode, JsonDocument.Parse(json).RootElement.GetProperty("code").GetString());
    }

    [Theory]
    [InlineData("sprint_not_planned")]
    [InlineData("sprint_already_active")]
    [InlineData("sprint_state_conflict")]
    public void BothLegacyBodyShapesRetainMessageAndOptionalCode(string code)
    {
        foreach (var shape in new[] { "Message", "Error" })
        {
            var wire = Assert.IsAssignableFrom<ObjectResult>(Map(OperationResult.Conflict("Existing public text", code), shape));
            Assert.Equal(409, wire.StatusCode);
            var body = JsonDocument.Parse(JsonSerializer.Serialize(wire.Value)).RootElement;
            Assert.Equal("Existing public text", body.GetProperty(shape == "Message" ? "message" : "error").GetString());
            Assert.Equal(code, body.GetProperty("code").GetString());
        }
    }

    [Fact]
    public void UncodedConflictIsProblemDetailsWithLegacyMessageAndSuccessIsUnchanged()
    {
        var conflict = Assert.IsAssignableFrom<ObjectResult>(Map(OperationResult.Conflict("Existing public text")));
        Assert.Contains("application/problem+json", conflict.ContentTypes);
        var body = JsonDocument.Parse(JsonSerializer.Serialize(conflict.Value)).RootElement;
        Assert.Equal("Existing public text", body.GetProperty("message").GetString());
        Assert.Equal("Existing public text", body.GetProperty("detail").GetString());
        Assert.Equal(409, body.GetProperty("status").GetInt32());
        Assert.Equal("urn:taskrite:problem:conflict", body.GetProperty("type").GetString());
        Assert.False(body.TryGetProperty("code", out _));
        Assert.False(body.TryGetProperty("error", out _));
        Assert.IsType<NoContentResult>(Map(OperationResult.Success()));
        var success = Assert.IsType<OkObjectResult>(Map(OperationResult<string>.Success("unchanged")));
        Assert.Equal("unchanged", success.Value);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ActualTaskControllerRetainsCodesAndReloadFlagWithoutChangingDenials(bool generic)
    {
        var type = typeof(TasksController);
        var controller = Activator.CreateInstance(type, type.GetConstructors().Single().GetParameters().Select(_ => (object?)null).ToArray())!;
        var method = type.GetMethods(BindingFlags.NonPublic | BindingFlags.Instance).Single(m => m.Name == "ToTaskOperationErrorResult" && m.IsGenericMethodDefinition == generic);
        if (generic)
            method = method.MakeGenericMethod(typeof(string));
        IActionResult Send(object result) => (IActionResult)method.Invoke(controller, new[] { result, "Public fallback" })!;
        object Conflict(string? code) => generic ? OperationResult<string>.Conflict("Existing text", code) : OperationResult.Conflict("Existing text", code);
        var wire = Assert.IsAssignableFrom<ObjectResult>(Send(Conflict("task_revision_conflict")));
        Assert.Equal(409, wire.StatusCode);
        var body = JsonDocument.Parse(JsonSerializer.Serialize(wire.Value)).RootElement;
        Assert.Equal("task_revision_conflict", body.GetProperty("code").GetString());
        Assert.True(body.GetProperty("reloadRequired").GetBoolean());
        Assert.Equal("Existing text", body.GetProperty("message").GetString());
        var old = Assert.IsAssignableFrom<ObjectResult>(Send(Conflict(null)));
        Assert.DoesNotContain("\"code\"", JsonSerializer.Serialize(old.Value));
        var precondition = generic
            ? (object)OperationResult<string>.PreconditionRequired("Reload", "task_revision_required")
            : OperationResult.PreconditionRequired("Reload", "task_revision_required");
        var required = Assert.IsAssignableFrom<ObjectResult>(Send(precondition));
        Assert.Equal(428, required.StatusCode);
        Assert.Contains("task_revision_required", JsonSerializer.Serialize(required.Value));
        var denied = generic ? (object)OperationResult<string>.Forbidden() : OperationResult.Forbidden();
        var hidden = generic ? (object)OperationResult<string>.NotFound() : OperationResult.NotFound();
        Assert.IsType<ForbidResult>(Send(denied));
        Assert.IsType<NotFoundResult>(Send(hidden));
    }

    // The production mapper is intentionally internal. Exercise its actual wire result without widening its API.
    private static IActionResult Map(object result, string shape = "Message")
    {
        var mapper = typeof(TasksController).Assembly.GetType("TaskRite.Api.Controllers.ApiResultMapper")!;
        var generic = result.GetType().IsGenericType;
        var method = mapper.GetMethods().Single(m => m.Name == "ToActionResult" && m.IsGenericMethodDefinition == generic);
        if (generic)
            method = method.MakeGenericMethod(typeof(string));
        var parameters = method.GetParameters();
        var args = parameters.Select(p => p.DefaultValue).ToArray();
        args[0] = new ProbeController();
        args[1] = result;
        var shapeIndex = Array.FindIndex(parameters, p => p.Name == "errorShape");
        args[shapeIndex] = Enum.Parse(parameters[shapeIndex].ParameterType, shape);
        return (IActionResult)method.Invoke(null, args)!;
    }

    private sealed class ProbeController : ControllerBase { }
}
