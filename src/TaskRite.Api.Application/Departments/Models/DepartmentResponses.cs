namespace TaskRite.Api.Application.Departments.Models;

public class DepartmentCreatedResponseDto
{
    public string message { get; set; } = "";
    public DepartmentCreatedDto department { get; set; } = new();
}

public class DepartmentCreatedDto
{
    public int id { get; set; }
    public int productId { get; set; }
    public string name { get; set; } = "";
    public string? description { get; set; }
    public string? email { get; set; }
    public int? categoryId { get; set; }
    public string categoryCode { get; set; } = "GENERAL";
    public string categoryName { get; set; } = "General";
    public int userCount { get; set; }
}
