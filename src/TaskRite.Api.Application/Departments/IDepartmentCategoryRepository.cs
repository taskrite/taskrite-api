using TaskRite.Api.Application.Departments.Models;

namespace TaskRite.Api.Application.Departments;

public interface IDepartmentCategoryRepository
{
    Task<bool> DepartmentCategoryExistsAsync(int productId, int categoryId, CancellationToken cancellationToken = default);
    Task<IReadOnlyCollection<DepartmentCategoryDto>> GetCategoriesAsync(int productId, CancellationToken cancellationToken = default);
    Task<int> CreateCategoryAsync(int productId, int userId, DepartmentCategoryRequest request, CancellationToken cancellationToken = default);
}
