using StockFlow.Domain.Events;

namespace StockFlow.Domain.Entities;

/// <summary>A product category managed as a first-class domain entity.</summary>
public class Category : AggregateRoot
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;

    public List<Product> Products { get; set; } = new();

    public void MarkCreated()
    {
        RaiseEvent(new CategoryCreatedEvent(Id, Name, Description));
    }

    public void UpdateDetails(string name, string description)
    {
        Name = name.Trim();
        Description = description.Trim();
        UpdatedAt = DateTime.UtcNow;
        RaiseEvent(new CategoryUpdatedEvent(Id, Name, Description));
    }

    public void MarkDeleted()
    {
        RaiseEvent(new CategoryDeletedEvent(Id, Name));
    }
}
