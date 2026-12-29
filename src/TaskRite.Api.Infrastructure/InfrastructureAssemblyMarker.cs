namespace TaskRite.Api.Infrastructure;

/// <summary>
/// Marker type for the Infrastructure layer assembly.
/// Infrastructure should contain adapters for persistence, messaging, external APIs, file storage, and framework integrations.
/// It may implement Application ports, but should not contain controller actions or HTTP endpoint logic.
/// </summary>
public sealed class InfrastructureAssemblyMarker
{
    private InfrastructureAssemblyMarker()
    {
    }
}

