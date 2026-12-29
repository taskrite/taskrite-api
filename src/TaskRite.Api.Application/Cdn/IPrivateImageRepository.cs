namespace TaskRite.Api.Application.Cdn;

public sealed record AuthorizedPrivateImage(string Reference, string FileName);

/// <summary>Returns data only after a fresh entity and membership check, never from a cached grant.</summary>
public interface IPrivateImageRepository
{
    Task<AuthorizedPrivateImage?> ProductLogoAsync(int productId, int userId, CancellationToken token);
    Task<AuthorizedPrivateImage?> AvatarAsync(string publicPath, int userId, CancellationToken token);
}
