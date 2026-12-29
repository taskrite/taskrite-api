using Dapper;
using Microsoft.Extensions.Configuration;
using TaskRite.Api.Application.CustomerTicketing;
using TaskRite.Api.Application.CustomerTicketing.Models;
using TaskRite.Api.Infrastructure.Common.Sql;

namespace TaskRite.Api.Infrastructure.CustomerTicketing;

public sealed class CustomerTicketCustomerRepository : ICustomerTicketCustomerRepository
{
    private readonly TaskRiteDatabase _database;

    public CustomerTicketCustomerRepository(IConfiguration configuration)
    {
        _database = TaskRiteDatabase.From(configuration);
    }

    public async Task<int> CreateCustomerAsync(int productId, int userId, CreateCustomerTicketCustomerRequest request, string accessKeyHash, CancellationToken cancellationToken = default)
    {
        await using var connection = _database.CreateConnection();
        return await connection.ExecuteScalarAsync<int>(new CommandDefinition($@"
            INSERT INTO CustomerTicketCustomers
            (
                ProductId, CompanyName, ContactName, ContactEmail, ContactPhone, Notes,
                AccessKeyHash, IsActive, CreatedAt, UpdatedAt, CreatedBy, UpdatedBy, IsDeleted
            )
            VALUES
            (
                @ProductId, @CompanyName, @ContactName, @ContactEmail, @ContactPhone, @Notes,
                @AccessKeyHash, 1, {TurkeySqlTime.Now}, {TurkeySqlTime.Now}, @UserId, @UserId, 0
            ){connection.Dialect().ReturnIdentity()}",
            new
            {
                ProductId = productId,
                request.CompanyName,
                request.ContactName,
                request.ContactEmail,
                request.ContactPhone,
                request.Notes,
                AccessKeyHash = accessKeyHash,
                UserId = userId
            },
            cancellationToken: cancellationToken));
    }

    public async Task<CustomerTicketCustomerDto?> GetCustomerAsync(int productId, int customerId, CancellationToken cancellationToken = default)
    {
        await using var connection = _database.CreateConnection();
        return await connection.QueryFirstOrDefaultAsync<CustomerTicketCustomerDto>(new CommandDefinition(
            CustomerTicketingSql.CustomerProjection + " AND c.Id = @CustomerId",
            new { ProductId = productId, CustomerId = customerId },
            cancellationToken: cancellationToken));
    }

    public async Task<List<CustomerTicketCustomerDto>> ListDeskCustomersAsync(int productId, CustomerDeskCustomerQuery query, CancellationToken cancellationToken = default)
    {
        var parameters = new DynamicParameters();
        parameters.Add("ProductId", productId);
        var sql = CustomerTicketingSql.CustomerProjection;
        if (!query.IncludeInactive)
            sql += " AND c.IsActive = 1";

        var search = CustomerTicketRules.NormalizeSearch(query.Search);
        if (search != null)
        {
            parameters.Add("Search", CustomerTicketingSql.ContainsPattern(search));
            sql += @" AND (c.CompanyName LIKE @Search ESCAPE '\' OR c.ContactName LIKE @Search ESCAPE '\' OR c.ContactEmail LIKE @Search ESCAPE '\')";
        }

        await using var connection = _database.CreateConnection();
        return (await connection.QueryAsync<CustomerTicketCustomerDto>(new CommandDefinition(
            CustomerTicketingSql.NewestFirst(sql, "x.IsActive DESC, "),
            parameters,
            cancellationToken: cancellationToken))).ToList();
    }

    public async Task<bool> UpdateCustomerAsync(int productId, int customerId, int userId, UpdateCustomerTicketCustomerRequest request, CancellationToken cancellationToken = default)
    {
        await using var connection = _database.CreateConnection();
        var affected = await connection.ExecuteAsync(new CommandDefinition($@"
            UPDATE CustomerTicketCustomers
            SET CompanyName = @CompanyName,
                ContactName = @ContactName,
                ContactEmail = @ContactEmail,
                ContactPhone = @ContactPhone,
                Notes = @Notes,
                UpdatedAt = {TurkeySqlTime.Now},
                UpdatedBy = @UserId
            WHERE Id = @CustomerId
              AND ProductId = @ProductId
              AND IsDeleted = 0",
            new
            {
                ProductId = productId,
                CustomerId = customerId,
                UserId = userId,
                request.CompanyName,
                request.ContactName,
                request.ContactEmail,
                request.ContactPhone,
                request.Notes
            },
            cancellationToken: cancellationToken));
        return affected > 0;
    }

    public async Task<bool> SetCustomerActiveAsync(int productId, int customerId, int userId, bool isActive, CancellationToken cancellationToken = default)
    {
        await using var connection = _database.CreateConnection();
        var affected = await connection.ExecuteAsync(new CommandDefinition($@"
            UPDATE CustomerTicketCustomers
            SET IsActive = @IsActive,
                UpdatedAt = {TurkeySqlTime.Now},
                UpdatedBy = @UserId
            WHERE Id = @CustomerId
              AND ProductId = @ProductId
              AND IsDeleted = 0",
            new { ProductId = productId, CustomerId = customerId, UserId = userId, IsActive = isActive },
            cancellationToken: cancellationToken));
        return affected > 0;
    }

    public async Task<bool> UpdateCustomerAccessKeyAsync(int productId, int customerId, int userId, string accessKeyHash, CancellationToken cancellationToken = default)
    {
        await using var connection = _database.CreateConnection();
        var affected = await connection.ExecuteAsync(new CommandDefinition($@"
            UPDATE CustomerTicketCustomers
            SET AccessKeyHash = @AccessKeyHash,
                UpdatedAt = {TurkeySqlTime.Now},
                UpdatedBy = @UserId
            WHERE Id = @CustomerId
              AND ProductId = @ProductId
              AND IsDeleted = 0",
            new { ProductId = productId, CustomerId = customerId, AccessKeyHash = accessKeyHash, UserId = userId },
            cancellationToken: cancellationToken));

        return affected > 0;
    }
}
