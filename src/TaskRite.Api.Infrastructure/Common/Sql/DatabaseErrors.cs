using System.Data.Common;
using Microsoft.Data.SqlClient;
using Npgsql;

namespace TaskRite.Api.Infrastructure.Common.Sql;

/// <summary>What a database error means, whichever database reported it.</summary>
public static class DatabaseErrors
{
    public static bool IsUniqueViolation(this DbException error)
        => error is SqlException { Number: 2601 or 2627 } or PostgresException { SqlState: PostgresErrorCodes.UniqueViolation };

    public static bool IsForeignKeyViolation(this DbException error)
        => error is SqlException { Number: 547 } or PostgresException { SqlState: PostgresErrorCodes.ForeignKeyViolation };

    /// <summary>The database ended one of several transactions that blocked each other. Running it again is safe.</summary>
    public static bool IsDeadlock(this DbException error)
        => error is SqlException { Number: 1205 }
            or PostgresException { SqlState: PostgresErrorCodes.DeadlockDetected or PostgresErrorCodes.SerializationFailure };

    public static bool IsMissingObject(this DbException error)
        => error is SqlException { Number: 208 } or PostgresException { SqlState: PostgresErrorCodes.UndefinedTable };

    /// <summary>The values do not fit the columns or break a constraint, so trying again cannot help.</summary>
    public static bool IsRejectedValue(this DbException error)
        => error is SqlException { Number: 2628 or 8152 or 547 or 515 }
            or PostgresException
            {
                SqlState: PostgresErrorCodes.StringDataRightTruncation or PostgresErrorCodes.ForeignKeyViolation
                    or PostgresErrorCodes.CheckViolation or PostgresErrorCodes.NotNullViolation
            };

    /// <summary>True for an error a trigger or statement of TaskRite raised itself: THROW 51045, or SQLSTATE 51045.</summary>
    public static bool HasTaskRiteCode(this DbException error, int code)
        => error is SqlException sql && sql.Number == code || error is PostgresException postgres && postgres.SqlState == code.ToString();
}
