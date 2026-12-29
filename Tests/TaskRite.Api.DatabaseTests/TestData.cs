using System.Data.Common;
using Dapper;
using TaskRite.Api.Infrastructure.Common.Sql;

namespace TaskRite.Api.DatabaseTests;

public sealed record TestProduct(int Id, int AccountId, int OwnerUserId, int TodoColumnId, int DoneColumnId);

/// <summary>Creates the rows most tests start from. Every call makes new ones with unique names.</summary>
public sealed class TestData(TaskRiteDatabase database)
{
    public static string Unique(string prefix) => prefix + "-" + Guid.NewGuid().ToString("N")[..10];

    /// <summary>Runs an INSERT and returns the generated key.</summary>
    public async Task<int> InsertAsync(string sql, object? parameters = null, string key = "Id")
    {
        await using var connection = database.CreateConnection();
        return await connection.ExecuteScalarAsync<int>(sql + database.Dialect.ReturnIdentity(key), parameters);
    }

    public async Task<int> ExecuteAsync(string sql, object? parameters = null)
    {
        await using var connection = database.CreateConnection();
        return await connection.ExecuteAsync(sql, parameters);
    }

    public async Task<T?> ScalarAsync<T>(string sql, object? parameters = null)
    {
        await using var connection = database.CreateConnection();
        return await connection.ExecuteScalarAsync<T>(sql, parameters);
    }

    public async Task<int> UserAsync(string? username = null, string name = "Ada", string surname = "Lovelace")
    {
        username ??= Unique("user");
        var mail = username + "@example.test";
        var userId = await InsertAsync("""
            INSERT INTO dbo.Users (Username, Password, Mail, Role_ID, Is_Active, Is_Delete, Name, Surname, IsEmailVerified)
            VALUES (@username, 'not-a-hash', @mail, 1, 1, 0, @name, @surname, 1)
            """, new { username, mail, name, surname }, "ID");
        await ExecuteAsync("INSERT INTO dbo.User_Profiles (User_ID, Name, Surname, Mail) VALUES (@userId, @name, @surname, @mail)", new { userId, name, surname, mail });
        var principalId = await InsertAsync(
            """
            INSERT INTO dbo.Principals (Principal_Type, User_ID, Display_Name, Is_Active)
            VALUES ('USER', @userId, @fullName, 1)
            """,
            new { userId, fullName = name + " " + surname }, "ID");
        await ExecuteAsync("""
            INSERT INTO dbo.User_Principals (User_ID, Principal_ID, Principal_Type, Is_Active)
            VALUES (@userId, @principalId, 'USER', 1)
            """, new { userId, principalId });
        return userId;
    }

    /// <summary>A product with its own account and the columns "todo" and "done".</summary>
    public async Task<TestProduct> ProductAsync(int? ownerUserId = null)
    {
        var owner = ownerUserId ?? await UserAsync();
        var name = Unique("product");
        var accountId = await InsertAsync(
            """
            INSERT INTO dbo.Accounts (Name, Slug, OwnerUserId, DeploymentType, Status)
            VALUES (@name, @name, @owner, 'SaaS', 'active')
            """, new { name, owner });
        await ExecuteAsync("INSERT INTO dbo.AccountUsers (AccountId, UserId, Role) VALUES (@accountId, @owner, 'owner')", new { accountId, owner });
        var productId = await InsertAsync(
            """
            INSERT INTO dbo.Products (Name, Description, Owner_User_ID, Manager_User_ID, Status, AccountId)
            VALUES (@name, '', @owner, @owner, 1, @accountId)
            """,
            new { name, owner, accountId }, "ID");
        await MemberAsync(productId, owner, roleId: 1);
        var todo = await ColumnAsync(productId, "todo", 0);
        var done = await ColumnAsync(productId, "done", 1);
        return new TestProduct(productId, accountId, owner, todo, done);
    }

    public Task MemberAsync(int productId, int userId, int roleId = 5)
        => ExecuteAsync("""
            INSERT INTO dbo.Product_Users (Product_ID, User_ID, RoleId, Status, IS_DELETED)
            VALUES (@productId, @userId, @roleId, 1, 0)
            """, new { productId, userId, roleId });

    /// <summary>A new user who works on the product; role 5 is a software developer.</summary>
    public async Task<int> NewMemberAsync(int productId, int roleId = 5)
    {
        var userId = await UserAsync();
        await MemberAsync(productId, userId, roleId);
        return userId;
    }

    public Task<int> ColumnAsync(int productId, string status, int order)
        => InsertAsync("""
            INSERT INTO dbo.ProductColumns (ProductId, ColumnName, ColumnLabel, ColumnOrder, Status, IsDefault, IsDeleted)
            VALUES (@productId, @status, @status, @order, @status, 1, 0)
            """, new { productId, status, order });

    public async Task<int> TaskAsync(TestProduct product, string? title = null, int? assignedToUserId = null)
        => await InsertAsync("""
            INSERT INTO dbo.Tasks (ProductId, ProductColumnId, Title, Description, CreatedBy, AssignedToUserId, IsDeleted)
            VALUES (@Id, @TodoColumnId, @title, '', @OwnerUserId, @assignedToUserId, 0)
            """, new { product.Id, product.TodoColumnId, title = title ?? Unique("task"), product.OwnerUserId, assignedToUserId });

    public Task<int> DepartmentAsync(int productId, string name)
        => InsertAsync("INSERT INTO dbo.Departments (Product_ID, Name, Is_Deleted) VALUES (@productId, @name, 0)", new { productId, name }, "ID");

    public Task DepartmentMemberAsync(int departmentId, int userId)
        => ExecuteAsync("""
            INSERT INTO dbo.Department_Users (Department_ID, User_ID, Role, Is_Primary, Is_Deleted)
            VALUES (@departmentId, @userId, 'member', 0, 0)
            """, new { departmentId, userId });

    /// <summary>An interactive support ticket; dates are Turkey local time, as the application stores them.</summary>
    public Task<int> SupportTicketAsync(int productId, int createdBy, int? toDepartment = null, int? assignedTo = null, string status = "open",
        string priority = "medium", DateTime? createdAt = null, DateTime? completedAt = null, string? title = null)
        => InsertAsync("""
            INSERT INTO dbo.Support_Tickets (Product_ID, Title, Description, Status, Priority, To_Department, Created_By, Assigned_To, Created_At, Updated_At, Completed_At,
                Is_Deleted)
            VALUES (@productId, @title, 'Synthetic', @status, @priority, @toDepartment, @createdBy, @assignedTo, @createdAt, @createdAt, @completedAt, 0)
            """,
                new
                {
                    productId,
                    title = title ?? Unique("ticket"),
                    status,
                    priority,
                    toDepartment,
                    createdBy,
                    assignedTo,
                    createdAt = createdAt ?? new DateTime(2026, 5, 4, 9, 0, 0),
                    completedAt
                },
                "ID");

    /// <summary>A department of the product with the given members.</summary>
    public async Task<int> DepartmentAsync(int productId, params int[] userIds)
    {
        var departmentId = await InsertAsync("INSERT INTO dbo.Departments (Product_ID, Name) VALUES (@productId, @name)", new { productId, name = Unique("department") }, "ID");
        foreach (var userId in userIds)
            await ExecuteAsync("INSERT INTO dbo.Department_Users (Department_ID, User_ID) VALUES (@departmentId, @userId)", new { departmentId, userId });
        return departmentId;
    }

    /// <summary>Gives the account an active plan with these limits; null means unlimited. Returns the plan.</summary>
    public async Task<int> SubscribeAsync(int accountId, params (string Feature, int? Limit)[] features)
    {
        var code = Unique("plan");
        var planId = await InsertAsync("INSERT INTO dbo.Plans (Code, Name, PriceMonthlyDecimal, Currency) VALUES (@code, @code, 0, 'TRY')", new { code });
        foreach (var (feature, limit) in features)
            await ExecuteAsync("""
                INSERT INTO dbo.PlanFeatures (PlanId, FeatureKey, IsEnabled, LimitValue)
                VALUES (@planId, @feature, 1, @limit)
                """, new { planId, feature, limit });
        await ExecuteAsync("INSERT INTO dbo.Subscriptions (AccountId, PlanId, Status) VALUES (@accountId, @planId, 'active')", new { accountId, planId });
        return planId;
    }
}
