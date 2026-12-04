namespace StockFlow.Domain.Entities;

/// <summary>Runtime system settings persisted in PostgreSQL (e.g., checkout stock hold timeout).</summary>
public class SystemSetting
{
    public string Key { get; set; } = string.Empty;
    public string Value { get; set; } = string.Empty;
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
}
