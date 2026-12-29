using Microsoft.AspNetCore.Http;
using TaskRite.Api.Application.Common.Interfaces;
using TaskRite.Api.Application.Security;

namespace TaskRite.Api.Infrastructure.Identity;

public sealed class CurrentUserService : ICurrentUserService
{
    private readonly IHttpContextAccessor _httpContextAccessor;

    public CurrentUserService(IHttpContextAccessor httpContextAccessor)
    {
        _httpContextAccessor = httpContextAccessor;
    }

    public int UserId => IdentityRealm.NormalUserId(_httpContextAccessor.HttpContext?.User);
    public bool IsAuthenticated => UserId > 0;
}
