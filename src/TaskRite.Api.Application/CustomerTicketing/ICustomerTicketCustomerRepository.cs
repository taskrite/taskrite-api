using TaskRite.Api.Application.CustomerTicketing.Models;

namespace TaskRite.Api.Application.CustomerTicketing;

/// <summary>The external customers of a product and their portal access keys.</summary>
public interface ICustomerTicketCustomerRepository
{
    Task<int> CreateCustomerAsync(int productId, int userId, CreateCustomerTicketCustomerRequest request, string accessKeyHash, CancellationToken cancellationToken = default);
    Task<CustomerTicketCustomerDto?> GetCustomerAsync(int productId, int customerId, CancellationToken cancellationToken = default);
    Task<List<CustomerTicketCustomerDto>> ListDeskCustomersAsync(int productId, CustomerDeskCustomerQuery query, CancellationToken cancellationToken = default);
    Task<bool> UpdateCustomerAsync(int productId, int customerId, int userId, UpdateCustomerTicketCustomerRequest request, CancellationToken cancellationToken = default);
    Task<bool> SetCustomerActiveAsync(int productId, int customerId, int userId, bool isActive, CancellationToken cancellationToken = default);
    Task<bool> UpdateCustomerAccessKeyAsync(int productId, int customerId, int userId, string accessKeyHash, CancellationToken cancellationToken = default);
}
