using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc.ApplicationModels;
using Microsoft.AspNetCore.Mvc.Authorization;
using TaskRite.Api.Application.Security;
namespace TaskRite.Api.Infrastructure.Authorization;

// Applies to all authorized MVC actions, including controllers with explicit role policies.
// Public/custom worker endpoints retain their existing credential protocols.
public sealed class IdentityRealmConvention : IApplicationModelConvention
{
    public void Apply(ApplicationModel application)
    {
        foreach (var controller in application.Controllers)
            foreach (var action in controller.Actions)
            {
                var attributes = controller.Attributes.Concat(action.Attributes).ToArray();
                if (attributes.OfType<IAllowAnonymous>().Any())
                    continue;
                var authorization = attributes.OfType<IAuthorizeData>().ToArray();
                if (authorization.Length == 0)
                    continue;
                var admin = authorization.Any(x => x.Policy == IdentityRealm.SystemAdminOnly
                    || (x.Roles ?? "").Split(',').Any(role => role.Trim() == "system_admin"));
                action.Filters.Add(new AuthorizeFilter(admin ? IdentityRealm.SystemAdminOnly : IdentityRealm.NormalUserOnly));
            }
    }
}
