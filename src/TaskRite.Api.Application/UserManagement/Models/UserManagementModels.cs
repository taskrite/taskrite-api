namespace TaskRite.Api.Application.UserManagement.Models;

public sealed class UserManagementListResponseDto
{
    public List<UserManagementListItemDto> Users { get; set; } = [];
}

public sealed class UserManagementListItemDto
{
    public int Id { get; set; }
    public string Username { get; set; } = string.Empty;
    public string Mail { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string Surname { get; set; } = string.Empty;
    public bool IsActive { get; set; }
    public bool IsEmailVerified { get; set; }
    public DateTime InsertDatetime { get; set; }
    public string? Phone { get; set; }
    public string? Location { get; set; }
    public string? Description { get; set; }
    public string? AvatarUrl { get; set; }
    public string? ProfileImageUrl { get; set; }
}

public sealed class CreateUserManagementRequestDto
{
    public string Username { get; set; } = string.Empty;
    public string Mail { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string Surname { get; set; } = string.Empty;
    public string? Phone { get; set; }
    public string? Location { get; set; }
    public string? Description { get; set; }

    public void Normalize()
    {
        Username = Username.Trim();
        Mail = Mail.Trim();
        Name = Name.Trim();
        Surname = Surname.Trim();
        Phone = string.IsNullOrWhiteSpace(Phone) ? null : Phone.Trim();
        Location = string.IsNullOrWhiteSpace(Location) ? null : Location.Trim();
        Description = string.IsNullOrWhiteSpace(Description) ? null : Description.Trim();
    }

    public bool IsValid(out string errorMessage)
    {
        if (string.IsNullOrWhiteSpace(Username) ||
            string.IsNullOrWhiteSpace(Mail) ||
            string.IsNullOrWhiteSpace(Name) ||
            string.IsNullOrWhiteSpace(Surname))
        {
            errorMessage = "Username, mail, name and surname are required.";
            return false;
        }

        if (!Mail.Contains('@'))
        {
            errorMessage = "Enter a valid email address.";
            return false;
        }

        if (Username.Length > 50)
        {
            errorMessage = "Username can be at most 50 characters.";
            return false;
        }

        if (Name.Length > 100)
        {
            errorMessage = "Name can be at most 100 characters.";
            return false;
        }

        if (Surname.Length > 100)
        {
            errorMessage = "Surname can be at most 100 characters.";
            return false;
        }

        if (Phone is not null && Phone.Length > 20)
        {
            errorMessage = "Phone can be at most 20 characters.";
            return false;
        }

        if (Location is not null && Location.Length > 200)
        {
            errorMessage = "Location can be at most 200 characters.";
            return false;
        }

        if (Description is not null && Description.Length > 300)
        {
            errorMessage = "Description can be at most 300 characters.";
            return false;
        }

        errorMessage = string.Empty;
        return true;
    }
}

public sealed class UpdateUserManagementRequestDto
{
    public string Mail { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string Surname { get; set; } = string.Empty;

    public void Normalize()
    {
        Mail = Mail.Trim();
        Name = Name.Trim();
        Surname = Surname.Trim();
    }

    public bool IsValid(out string errorMessage)
    {
        if (string.IsNullOrWhiteSpace(Mail) ||
            string.IsNullOrWhiteSpace(Name) ||
            string.IsNullOrWhiteSpace(Surname))
        {
            errorMessage = "Mail, name and surname are required.";
            return false;
        }

        if (!Mail.Contains('@'))
        {
            errorMessage = "Enter a valid email address.";
            return false;
        }

        if (Name.Length > 100)
        {
            errorMessage = "Name can be at most 100 characters.";
            return false;
        }

        if (Surname.Length > 100)
        {
            errorMessage = "Surname can be at most 100 characters.";
            return false;
        }

        errorMessage = string.Empty;
        return true;
    }
}

public sealed class CreateUserManagementResponseDto
{
    public UserManagementListItemDto CreatedUser { get; set; } = new();
    public bool PasswordSentByEmail { get; set; }
}

public sealed class UpdateUserManagementResponseDto
{
    public UserManagementListItemDto? updatedUser { get; set; }
    public string message { get; set; } = "User updated.";
}

public sealed class UserPasswordEmailMessage
{
    public string Email { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string Username { get; set; } = string.Empty;
    public string GeneratedPassword { get; set; } = string.Empty;
    public bool IsReset { get; set; }
}
public sealed class UserManagementSuccessResponseDto
{
    public bool success { get; set; }
    public string message { get; set; } = string.Empty;
}

