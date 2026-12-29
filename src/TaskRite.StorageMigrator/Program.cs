using TaskRite.StorageMigrator;

// Explicit operator tool. Does not read appsettings, .env, user secrets or auto-run on API startup.
try
{
    await StorageMigration.RunAsync(args);
    return 0;
}
catch (Exception error)
{
    // Only the type: messages can contain connection details or file paths.
    Console.Error.WriteLine("Storage migration failed: " + error.GetType().Name + ". No automatic cutover or deletion.");
    return 1;
}
