using System.Data.Common;

namespace TaskRite.Api.Application.Common;

/// <summary>
/// Log-safe failure identifier: the exception type, plus the provider error number for database errors
/// (e.g. "SqlException:207" = invalid column, the usual sign of schema drift; "SqlException:208" = missing
/// table). Never the message, which can contain data values. Lives in Application so every layer can use it;
/// the SQL Server number is read without a SqlClient dependency.
/// </summary>
public static class FailureCode
{
    public static string Of(Exception exception)
    {
        ArgumentNullException.ThrowIfNull(exception);
        var name = exception.GetType().Name;
        if (exception is DbException
            && exception.GetType().GetProperty("Number")?.GetValue(exception) is int number)
        {
            return $"{name}:{number}";
        }
        return name;
    }
}
