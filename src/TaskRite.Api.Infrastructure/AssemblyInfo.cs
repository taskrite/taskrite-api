using System.Runtime.CompilerServices;

[assembly: InternalsVisibleTo("TaskRite.Api.Tests")]
[assembly: InternalsVisibleTo("TaskRite.Api.DatabaseTests")]
// The web host is the composition root and still holds hub-bound services that use these internals.
[assembly: InternalsVisibleTo("TaskRite.Api")]
