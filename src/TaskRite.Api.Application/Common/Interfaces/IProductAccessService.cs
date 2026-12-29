namespace TaskRite.Api.Application.Common.Interfaces;

public interface IProductAccessService
{
    Task<bool> HasAccessAsync(int productId, int userId, CancellationToken cancellationToken = default);
}

