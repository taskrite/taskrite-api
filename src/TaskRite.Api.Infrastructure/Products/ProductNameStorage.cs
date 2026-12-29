using System.Data;
using System.Data.Common;
using TaskRite.Api.Application.Common;
using TaskRite.Api.Application.Products;
using TaskRite.Api.Infrastructure.Common.Sql;

namespace TaskRite.Api.Infrastructure.Products;

internal static class ProductNameStorage
{
    public static async Task ValidateAsync(DbConnection connection, IDbTransaction? transaction, string name, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(name))
            throw new ProductNameValidationException("Product name is required.");
        try
        { await SqlTextStorage.RequireAsync(connection, transaction, ct, new StoredText("dbo.Products", "Name", name, "Product name")); }
        catch (StorageValidationException error) { throw new ProductNameValidationException(error.Message); }
    }
}

