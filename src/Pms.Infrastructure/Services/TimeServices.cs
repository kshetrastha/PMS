using Microsoft.EntityFrameworkCore;
using Pms.Application.Common.Exceptions;
using Pms.Application.Common.Interfaces;
using Pms.Infrastructure.Persistence;

namespace Pms.Infrastructure.Services;

public sealed class DateTimeProvider(TimeProvider timeProvider) : IDateTimeProvider
{
    public DateTime UtcNow => timeProvider.GetUtcNow().UtcDateTime;
}

/// <summary>
/// Phase 8: the property's stored business date (<c>business_dates</c>), which only the night audit advances.
/// Read fresh once per request scope and memoised there; never cached across requests (approved default 11), so every
/// API instance sees an advance at once. A property without a row yet (only possible for rows inserted outside the API)
/// falls back to its local calendar date; its first night audit then stores the row.
/// </summary>
public sealed class StoredBusinessDateProvider(PmsDbContext db, IDateTimeProvider clock) : IBusinessDateProvider
{
    private readonly Dictionary<Guid, DateOnly> _memo = [];

    public async Task<DateOnly> GetBusinessDateAsync(Guid propertyId, CancellationToken cancellationToken = default)
    {
        if (_memo.TryGetValue(propertyId, out var known)) return known;

        var stored = await db.BusinessDays.AsNoTracking().IgnoreQueryFilters([PmsDbContext.PropertyFilter]) // the date is keyed by the id asked for
            .Where(b => b.PropertyId == propertyId).Select(b => (DateOnly?)b.Date).SingleOrDefaultAsync(cancellationToken);
        var date = stored ?? await LocalDateAsync(propertyId, cancellationToken);
        _memo[propertyId] = date;
        return date;
    }

    public void Invalidate(Guid propertyId) => _memo.Remove(propertyId);

    private async Task<DateOnly> LocalDateAsync(Guid propertyId, CancellationToken ct)
    {
        var id = await db.Properties.AsNoTracking().Where(p => p.Id == propertyId).Select(p => p.TimeZoneId).SingleOrDefaultAsync(ct)
                 ?? throw new NotFoundException("Property", propertyId);
        var tz = Pms.Domain.Common.LocalTime.Zone(id);
        return DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(clock.UtcNow, tz));
    }
}
