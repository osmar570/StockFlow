using StockFlow.Domain.Events;

namespace StockFlow.Domain.Entities;

/// <summary>Application user stored in PostgreSQL with PBKDF2 hashed password.</summary>
public class User : AggregateRoot
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Username { get; set; } = string.Empty;
    public string Email { get; set; } = string.Empty;
    public string PasswordHash { get; set; } = string.Empty;
    public string Role { get; private set; } = "Customer";
    public bool IsActive { get; set; } = true;
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    public List<RefreshToken> RefreshTokens { get; set; } = new();

    /// <summary>Factory enforcing allowed role and identity invariants when creating a user.</summary>
    public static User Create(string username, string email, string passwordHash, string role = "Customer", bool isActive = true)
    {
        if (string.IsNullOrWhiteSpace(username))
            throw new ArgumentException("Username is required.", nameof(username));
        if (string.IsNullOrWhiteSpace(email))
            throw new ArgumentException("Email is required.", nameof(email));
        if (role is not ("Admin" or "Customer"))
            throw new ArgumentException("Role must be 'Admin' or 'Customer'.", nameof(role));

        return new User
        {
            Username = username.Trim(),
            Email = email.Trim().ToLowerInvariant(),
            PasswordHash = passwordHash,
            Role = role,
            IsActive = isActive
        };
    }

    public void MarkRegistered()
    {
        RaiseEvent(new UserRegisteredEvent(Id, Username, Email, Role));
    }

    public void ChangeRole(string newRole, string changedByUsername)
    {
        if (newRole is not ("Admin" or "Customer"))
            throw new ArgumentException("Role must be 'Admin' or 'Customer'.", nameof(newRole));

        var previous = Role;
        if (previous == newRole) return;

        Role = newRole;
        RaiseEvent(new UserRoleChangedEvent(Id, Username, previous, newRole, changedByUsername));
    }
}

/// <summary>Persisted refresh token supporting token rotation, family tracking, and reuse detection.</summary>
public class RefreshToken
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid UserId { get; set; }
    public User? User { get; set; }
    public Guid FamilyId { get; set; } = Guid.NewGuid();
    public string Token { get; set; } = string.Empty;
    public DateTime ExpiresAt { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? RevokedAt { get; set; }
    public string? ReplacedByToken { get; set; }
    public string? RevocationReason { get; set; }

    public bool IsExpired => DateTime.UtcNow >= ExpiresAt;
    public bool IsRevoked => RevokedAt is not null;
    public bool IsActive => !IsRevoked && !IsExpired;

    public void Revoke(string? replacedByToken = null, string? reason = null)
    {
        RevokedAt = DateTime.UtcNow;
        ReplacedByToken = replacedByToken;
        if (!string.IsNullOrWhiteSpace(reason))
            RevocationReason = reason;
    }
}
