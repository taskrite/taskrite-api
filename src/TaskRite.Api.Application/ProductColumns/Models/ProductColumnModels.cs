namespace TaskRite.Api.Application.ProductColumns.Models;

public class CreateProductColumnRequest
{
    public int ProductId { get; set; }
    public string? ColumnName { get; set; }
    public string? ColumnLabel { get; set; }
    public string? Icon { get; set; }
    public string? Color { get; set; }
    public string? Status { get; set; } = "todo";
}

public class UpdateProductColumnRequest
{
    public string? ColumnLabel { get; set; }
    public string? Icon { get; set; }
    public string? Color { get; set; }
    public string? Status { get; set; }
}

public class ReorderColumnsRequest
{
    public List<ColumnOrderItem> ColumnOrders { get; set; } = new();
}

public class ColumnOrderItem
{
    public int ColumnId { get; set; }
    public int Order { get; set; }
}

public sealed class ProductColumnReorderResult
{
    public int ProductId { get; set; }
    public List<ColumnOrderItem> ColumnOrders { get; set; } = new();
}

public sealed class ProductColumnDto
{
    public int Id { get; set; }
    public int ProductId { get; set; }
    public string? ColumnName { get; set; }
    public string? ColumnLabel { get; set; }
    public int ColumnOrder { get; set; }
    public string? Icon { get; set; }
    public string? Color { get; set; }
    public string Status { get; set; } = string.Empty;
    public bool IsDefault { get; set; }
    public int? WipLimit { get; set; }
}

public sealed class ProductColumnCreateResponseDto
{
    public int Id { get; init; }
    public int ProductId { get; init; }
}

public sealed class ProductColumnSuccessResponseDto
{
    public string Message { get; init; } = string.Empty;
    public bool Success { get; init; }
}

