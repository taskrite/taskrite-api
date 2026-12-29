using System.Reflection;
using Microsoft.AspNetCore.Mvc.ApplicationParts;
using Microsoft.AspNetCore.Mvc.Controllers;
using TaskRite.Api.Controllers;

namespace TaskRite.Api.IntegrationTests;

internal sealed class WorkspaceAccountControllerFeature : IApplicationFeatureProvider<ControllerFeature>
{
    public void PopulateFeature(IEnumerable<ApplicationPart> parts, ControllerFeature feature)
        => feature.Controllers.Add(typeof(WorkspaceAccountsController).GetTypeInfo());
}
