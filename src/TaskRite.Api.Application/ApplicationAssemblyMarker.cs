namespace TaskRite.Api.Application;

/// <summary>
/// Marker type for the Application layer assembly.
/// Application should contain use cases, ports, DTOs, validators, and orchestration logic.
/// It may reference Domain, but must not reference Infrastructure or ASP.NET controllers.
/// </summary>
public sealed class ApplicationAssemblyMarker
{
    private ApplicationAssemblyMarker()
    {
    }
}

