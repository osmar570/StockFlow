using StockFlow.Domain.Events;

namespace StockFlow.Domain.Entities;

/// <summary>Application user stored in PostgreSQL with PBKDF2 hashed password.</summary>
public class User : AggregateRoot
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Username { get; set; } = string.Empty;
    public string Email { get; set; } = string.Empty;
    public string PasswordHash { get; set; } = string.Empty;
    public string Role { get; set; } = "Customer";
    public bool IsActive { get; set; } = true;
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    public List<RefreshToken> RefreshTokens { get; set; } = new();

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
