using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using TaskRite.Api.Infrastructure.Common.Sql;

namespace TaskRite.Api.Infrastructure.Tasks;

public sealed class TaskConcurrencyCapabilityFilter(IConfiguration configuration) : IAsyncActionFilter
{
    public async Task OnActionExecutionAsync(ActionExecutingContext context, ActionExecutionDelegate next)
    {
        try
        {
            if (TaskConcurrency.Enabled(configuration))
            {
                await using var connection = TaskRiteDatabase.From(configuration).CreateConnection();
                await connection.OpenAsync(context.HttpContext.RequestAborted);
                if (!await TaskConcurrency.CheckSchemaAsync(connection, context.HttpContext.RequestAborted))
                {
                    context.Result = new ObjectResult(new { message = "Task concurrency capability unavailable." }) { StatusCode = 503 };
                    return;
                }
            }
        }
        catch (OperationCanceledException) when (context.HttpContext.RequestAborted.IsCancellationRequested) { throw; }
        catch
        {
            context.Result = new ObjectResult(new { message = "Task concurrency capability unavailable." }) { StatusCode = 503 };
            return;
        }
        await next();
    }
}
