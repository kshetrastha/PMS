namespace Pms.Domain.Common;

/// <summary>
/// Data that belongs to exactly one property (hotel). A global EF query filter limits reads to the
/// current user's selected property, and the save interceptor refuses writes to any other property.
/// </summary>
public interface IPropertyScoped
{
    Guid PropertyId { get; }
}
