using System.Text;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Pms.Application.Common.Behaviors;
using Pms.Application.Common.Exceptions;
using Pms.Application.Common.Interfaces;
using Pms.Application.Common.Paging;
using Pms.Application.Features.Properties;
using Pms.Application.Features.Rates;
using Pms.Contracts.Common;
using Pms.Contracts.Reservations;
using Pms.Contracts.Security;
using Pms.Domain.Common;
using Pms.Domain.Guests;
using D = Pms.Domain.Reservations;

namespace Pms.Application.Features.Reservations;

// ================================================================ Groups (doc 2(b))

public sealed record GetGroupsQuery : PagedQuery, IRequest<PagedResponse<GroupListItem>>, IRequirePermission
{
    public GroupStatus? Status { get; init; }
    public DateOnly? ArrivalFrom { get; init; }
    public DateOnly? ArrivalTo { get; init; }
    public string RequiredPermission => Permissions.Reservations.Read;

    public static readonly SortMap<D.Group> Sorts = new("arrival",
        SortMap<D.Group>.Key("arrival", g => g.Arrival).Then(g => g.Code),
        SortMap<D.Group>.Key("code", g => g.Code),
        SortMap<D.Group>.Key("name", g => g.Name).Then(g => g.Code),
        SortMap<D.Group>.Key("cutOff", g => g.CutOffDate).Then(g => g.Code));
}

internal sealed class GetGroupsQueryHandler(IPmsDbContext db, ICurrentUser currentUser) : IRequestHandler<GetGroupsQuery, PagedResponse<GroupListItem>>
{
    public async Task<PagedResponse<GroupListItem>> Handle(GetGroupsQuery request, CancellationToken cancellationToken)
    {
        currentUser.RequireProperty();
        var q = db.Groups.AsNoTracking();
        if (request.Status is { } s) q = q.Where(g => g.Status == s.Map<D.GroupStatus>());
        if (request.ArrivalFrom is { } f) q = q.Where(g => g.Arrival >= f);
        if (request.ArrivalTo is { } t) q = q.Where(g => g.Arrival <= t);
        if (request.Term is { } term)
        {
            var lower = term.ToLower();
            q = q.Where(g => g.Code.ToLower().Contains(lower) || g.Name.ToLower().Contains(lower));
        }
        var page = await GetGroupsQuery.Sorts.Apply(q, request)
            .Select(g => new
            {
                g.Id, g.Code, g.Name, g.Arrival, g.Departure, g.CutOffDate, g.Status, g.MasterBilling,
                Blocked = db.GroupBlocks.Where(b => b.GroupId == g.Id).Sum(b => (int?)b.Rooms) ?? 0,
                Picked = (from n in db.ReservationNights
                          join rr in db.ReservationRooms on n.ReservationRoomId equals rr.Id
                          join r in db.Reservations on rr.ReservationId equals r.Id
                          where r.GroupId == g.Id && !rr.IsCancelled
                                && (r.Status == D.ReservationStatus.Tentative || r.Status == D.ReservationStatus.OnHold
                                    || r.Status == D.ReservationStatus.Confirmed || r.Status == D.ReservationStatus.CheckedIn)
                          select n).Count(),
                Organiser = db.Guests.Where(x => x.Id == g.OrganiserGuestId).Select(x => x.FirstName + " " + x.LastName).FirstOrDefault()
                            ?? db.CompanyProfiles.Where(x => x.Id == g.CompanyId).Select(x => x.Name).FirstOrDefault(),
            })
            .ToPagedResultAsync(request, cancellationToken);
        return page.Map(g => new GroupListItem(g.Id, g.Code, g.Name, g.Arrival, g.Departure, g.CutOffDate, g.Status.Map<GroupStatus>(), g.Blocked, g.Picked,
            g.MasterBilling, g.Organiser));
    }
}

public sealed record GetGroupQuery(Guid Id) : IRequest<GroupResponse>, IRequirePermission
{
    public string RequiredPermission => Permissions.Reservations.Read;
}

internal sealed class GetGroupQueryHandler(IPmsDbContext db, IBusinessDateProvider businessDates, ICurrentUser currentUser)
    : IRequestHandler<GetGroupQuery, GroupResponse>
{
    public async Task<GroupResponse> Handle(GetGroupQuery request, CancellationToken cancellationToken)
    {
        var propertyId = currentUser.RequireProperty();
        var g = await db.Groups.AsNoTracking().SingleOrDefaultAsync(x => x.Id == request.Id, cancellationToken) ?? throw new NotFoundException("Group", request.Id);
        var plan = await db.RatePlans.Where(p => p.Id == g.RatePlanId).Select(p => p.Code).SingleAsync(cancellationToken);
        var organiser = await db.Guests.Where(x => x.Id == g.OrganiserGuestId).Select(x => x.FirstName + " " + x.LastName).FirstOrDefaultAsync(cancellationToken);
        var company = await db.CompanyProfiles.Where(x => x.Id == g.CompanyId).Select(x => x.Name).FirstOrDefaultAsync(cancellationToken);
        var count = await db.Reservations.CountAsync(r => r.GroupId == g.Id, cancellationToken);
        var businessDate = await businessDates.GetBusinessDateAsync(propertyId, cancellationToken);
        return new GroupResponse(g.Id, g.Code, g.Name, g.Arrival, g.Departure, g.CutOffDate, g.Status.Map<GroupStatus>(), g.RatePlanId, plan,
            g.OrganiserGuestId, organiser, g.CompanyId, company, g.SourceOfBusinessId, g.BusinessSegmentId, g.MasterBilling, g.Notes, g.ReleasedAtUtc,
            g.HoldsInventory(businessDate), count, g.Version);
    }
}

public sealed record SaveGroupCommand(Guid? Id, GroupRequest Data) : IRequest<Guid>, IRequirePermission
{
    public string RequiredPermission => Permissions.Reservations.Groups;
}

internal sealed class SaveGroupCommandValidator : AbstractValidator<SaveGroupCommand>
{
    public SaveGroupCommandValidator(IPmsDbContext db)
    {
        RuleFor(x => x.Data.Code).NotEmpty().MaximumLength(32).Matches("^[A-Za-z0-9_-]+$").WithMessage("Use letters, digits, '-' or '_'.")
            .MustAsync(async (x, code, ct) => !await db.Groups.AnyAsync(g => g.Code == code.Trim().ToUpper() && g.Id != x.Id, ct))
            .WithMessage("Another group already uses this code.").OverridePropertyName(nameof(GroupRequest.Code));
        RuleFor(x => x.Data.Name).NotEmpty().MaximumLength(128).OverridePropertyName(nameof(GroupRequest.Name));
        RuleFor(x => x.Data.Departure).GreaterThan(x => x.Data.Arrival).WithMessage("Departure must be after arrival.")
            .Must((x, d) => d.DayNumber - x.Data.Arrival.DayNumber <= D.Group.MaxNights)
            .WithMessage($"A group can span at most {D.Group.MaxNights} nights.").OverridePropertyName(nameof(GroupRequest.Departure));
        RuleFor(x => x.Data.CutOffDate).Must((x, c) => c is null || c <= x.Data.Arrival)
            .WithMessage("The cut-off date cannot be after arrival.").OverridePropertyName(nameof(GroupRequest.CutOffDate));
        RuleFor(x => x.Data.Notes).MaximumLength(2000).OverridePropertyName(nameof(GroupRequest.Notes));
        RuleFor(x => x.Data.RatePlanId).NotEmpty().MustAsync((id, ct) => db.RatePlans.AnyAsync(p => p.Id == id && p.IsActive, ct))
            .WithMessage("Rate plan not found.").OverridePropertyName(nameof(GroupRequest.RatePlanId));
        RuleFor(x => x.Data.OrganiserGuestId).MustAsync((id, ct) => id is null ? Task.FromResult(true) : db.Guests.AnyAsync(g => g.Id == id && g.IsActive, ct))
            .WithMessage("Guest not found.").OverridePropertyName(nameof(GroupRequest.OrganiserGuestId));
        RuleFor(x => x.Data.CompanyId).MustAsync((id, ct) => id is null ? Task.FromResult(true) : db.CompanyProfiles.AnyAsync(g => g.Id == id && g.IsActive, ct))
            .WithMessage("Company not found.").OverridePropertyName(nameof(GroupRequest.CompanyId));
        RuleFor(x => x.Data.SourceOfBusinessId).MustAsync((id, ct) => id is null ? Task.FromResult(true) : db.SourcesOfBusiness.AnyAsync(g => g.Id == id, ct))
            .WithMessage("Source not found.").OverridePropertyName(nameof(GroupRequest.SourceOfBusinessId));
        RuleFor(x => x.Data.BusinessSegmentId).MustAsync((id, ct) => id is null ? Task.FromResult(true) : db.BusinessSegments.AnyAsync(g => g.Id == id, ct))
            .WithMessage("Segment not found.").OverridePropertyName(nameof(GroupRequest.BusinessSegmentId));
    }
}

internal sealed class SaveGroupCommandHandler(IPmsDbContext db, IBusinessDateProvider businessDates, ICurrentUser currentUser)
    : IRequestHandler<SaveGroupCommand, Guid>
{
    public async Task<Guid> Handle(SaveGroupCommand request, CancellationToken cancellationToken)
    {
        var d = request.Data;
        var propertyId = currentUser.RequireProperty();
        var businessDate = await businessDates.GetBusinessDateAsync(propertyId, cancellationToken);
        var cutOff = d.CutOffDate ?? Max(d.Arrival.AddDays(-D.Group.DefaultCutOffDays), Min(businessDate, d.Arrival));
        D.Group group;
        if (request.Id is { } id)
        {
            group = await db.Groups.Include(g => g.Blocks).SingleOrDefaultAsync(g => g.Id == id, cancellationToken) ?? throw new NotFoundException("Group", id);
            if (group.Version != d.Version) throw new ConflictException("This group was changed by someone else. Reload and try again.");
            if (group.Status == D.GroupStatus.Cancelled) throw new DomainException("A cancelled group cannot be changed.");
            // Shortening the dates drops block lines (gives rooms back); lengthening adds none, so no lock is needed here.
            group.Update(d.Code, d.Name, d.Arrival, d.Departure, cutOff, d.RatePlanId);
        }
        else
        {
            if (d.Arrival < businessDate) throw new DomainException("Arrival cannot be before the current business date.");
            group = new D.Group(propertyId, d.Code, d.Name, d.Arrival, d.Departure, cutOff, d.RatePlanId);
            db.Groups.Add(group);
        }
        group.SetDetails(d.OrganiserGuestId, d.CompanyId, d.SourceOfBusinessId, d.BusinessSegmentId, d.MasterBilling, d.Notes);
        await db.SaveChangesAsync(cancellationToken);
        return group.Id;
    }

    private static DateOnly Max(DateOnly a, DateOnly b) => a > b ? a : b;
    private static DateOnly Min(DateOnly a, DateOnly b) => a < b ? a : b;
}

public sealed record SetGroupBlocksCommand(Guid Id, GroupBlocksRequest Data) : IRequest<GroupPickupResponse>, IRequirePermission
{
    public const int MaxCells = 2000;
    public string RequiredPermission => Permissions.Reservations.Groups;
}

internal sealed class SetGroupBlocksCommandValidator : AbstractValidator<SetGroupBlocksCommand>
{
    public SetGroupBlocksCommandValidator()
    {
        RuleFor(x => x.Data.Cells).NotNull().Must(c => c.Count <= SetGroupBlocksCommand.MaxCells)
            .WithMessage($"At most {SetGroupBlocksCommand.MaxCells} cells at a time.").OverridePropertyName(nameof(GroupBlocksRequest.Cells));
        RuleForEach(x => x.Data.Cells).ChildRules(c => c.RuleFor(x => x.Rooms).InclusiveBetween(0, 999)).OverridePropertyName(nameof(GroupBlocksRequest.Cells));
    }
}

internal sealed class SetGroupBlocksCommandHandler(IPmsDbContext db, BookingService booking, ITransactionRunner tx, ICurrentUser currentUser,
    GroupPickup pickup, WaitlistMatcher waitlist) : IRequestHandler<SetGroupBlocksCommand, GroupPickupResponse>
{
    public async Task<GroupPickupResponse> Handle(SetGroupBlocksCommand request, CancellationToken cancellationToken)
    {
        var propertyId = currentUser.RequireProperty();
        var released = false;
        await tx.RunAsync(async ct =>
        {
            var group = await db.Groups.Include(g => g.Blocks).SingleOrDefaultAsync(g => g.Id == request.Id, ct) ?? throw new NotFoundException("Group", request.Id);
            var typeIds = request.Data.Cells.Select(c => c.RoomTypeId).Distinct().ToList();
            var known = await db.RoomTypes.Where(t => typeIds.Contains(t.Id)).Select(t => t.Id).ToListAsync(ct);
            if (known.Count != typeIds.Count) throw new DomainException("A block line names an unknown room type.");

            var raised = new List<(Guid RoomTypeId, DateOnly Date)>();
            foreach (var cell in request.Data.Cells.DistinctBy(c => (c.RoomTypeId, c.Date)))
            {
                var before = group.SetBlock(cell.RoomTypeId, cell.Date, cell.Rooms);
                if (cell.Rooms > before) raised.Add((cell.RoomTypeId, cell.Date));
                else if (cell.Rooms < before) released = true;
            }
            if (raised.Count > 0)
            {
                // Enlarging a block takes inventory: lock, save, and roll back if a raised night would go below zero.
                await booking.LockAsync(propertyId, raised, ct);
                await db.SaveChangesAsync(ct);
                foreach (var byType in raised.GroupBy(r => r.RoomTypeId))
                {
                    var calc = await booking.LoadAvailabilityAsync(propertyId, byType.Min(r => r.Date), byType.Max(r => r.Date), byType.Key, ct);
                    var shortNights = byType.Where(r => calc.Day(r.RoomTypeId, r.Date).Available < 0).Select(r => r.Date).ToList();
                    if (shortNights.Count > 0)
                        throw new ConflictException("Not enough free rooms to block on " + string.Join(", ", shortNights.Take(5).Select(x => x.ToString("yyyy-MM-dd"))) + ".",
                            ReservationErrorCodes.NoAvailability);
                }
            }
            foreach (var t in typeIds) InventoryChanges.Record(db, propertyId, t, group.Arrival, group.Departure, "Group block changed", booking.Now);
            await db.SaveChangesAsync(ct);
            return 0;
        }, cancellationToken);
        if (released) await waitlist.MatchAsync(propertyId, cancellationToken);
        return await pickup.LoadAsync(propertyId, request.Id, cancellationToken);
    }
}

public sealed record GetGroupPickupQuery(Guid Id) : IRequest<GroupPickupResponse>, IRequirePermission
{
    public string RequiredPermission => Permissions.Reservations.Read;
}

internal sealed class GetGroupPickupQueryHandler(GroupPickup pickup, ICurrentUser currentUser) : IRequestHandler<GetGroupPickupQuery, GroupPickupResponse>
{
    public Task<GroupPickupResponse> Handle(GetGroupPickupQuery request, CancellationToken cancellationToken) =>
        pickup.LoadAsync(currentUser.RequireProperty(), request.Id, cancellationToken);
}

/// <summary>Blocked against picked up per room type and night.</summary>
internal sealed class GroupPickup(IPmsDbContext db, IBusinessDateProvider businessDates)
{
    public async Task<GroupPickupResponse> LoadAsync(Guid propertyId, Guid groupId, CancellationToken ct)
    {
        var g = await db.Groups.AsNoTracking().Include(x => x.Blocks).SingleOrDefaultAsync(x => x.Id == groupId, ct) ?? throw new NotFoundException("Group", groupId);
        var picked = await (
            from n in db.ReservationNights
            join rr in db.ReservationRooms on n.ReservationRoomId equals rr.Id
            join r in db.Reservations on rr.ReservationId equals r.Id
            where r.GroupId == groupId && !rr.IsCancelled
                  && (r.Status == D.ReservationStatus.Tentative || r.Status == D.ReservationStatus.OnHold
                      || r.Status == D.ReservationStatus.Confirmed || r.Status == D.ReservationStatus.CheckedIn)
            group n by new { n.RoomTypeId, n.Date } into x
            select new { x.Key.RoomTypeId, x.Key.Date, Count = x.Count() }).ToListAsync(ct);
        var pickedMap = picked.ToDictionary(x => (x.RoomTypeId, x.Date), x => x.Count);
        var typeIds = g.Blocks.Select(b => b.RoomTypeId).Union(picked.Select(p => p.RoomTypeId)).Distinct().ToList();
        var types = await db.RoomTypes.AsNoTracking().Where(t => typeIds.Contains(t.Id)).OrderBy(t => t.SortOrder).ThenBy(t => t.Code)
            .Select(t => new { t.Id, t.Code, t.Name }).ToListAsync(ct);

        var dates = new List<DateOnly>();
        for (var d = g.Arrival; d < g.Departure; d = d.AddDays(1)) dates.Add(d);
        var rows = types.Select(t =>
        {
            var cells = dates.Select(d => new GroupPickupCell(d,
                g.Blocks.SingleOrDefault(b => b.RoomTypeId == t.Id && b.Date == d)?.Rooms ?? 0, pickedMap.GetValueOrDefault((t.Id, d)))).ToList();
            return new GroupPickupRow(t.Id, t.Code, t.Name, cells.Sum(c => c.Blocked), cells.Sum(c => c.Picked), cells);
        }).ToList();
        var businessDate = await businessDates.GetBusinessDateAsync(propertyId, ct);
        return new GroupPickupResponse(g.Id, g.Code, g.Arrival, g.Departure, g.CutOffDate, g.HoldsInventory(businessDate),
            rows.Sum(r => r.Blocked), rows.Sum(r => r.Picked), rows);
    }
}

/// <summary>Releases the unpicked rooms now (before cut-off) or records the cut-off release.</summary>
public sealed record ReleaseGroupCommand(Guid Id) : IRequest<Unit>, IRequirePermission
{
    public string RequiredPermission => Permissions.Reservations.Groups;
}

internal sealed class ReleaseGroupCommandHandler(IPmsDbContext db, IDateTimeProvider clock, ICurrentUser currentUser, WaitlistMatcher waitlist)
    : IRequestHandler<ReleaseGroupCommand, Unit>
{
    public async Task<Unit> Handle(ReleaseGroupCommand request, CancellationToken cancellationToken)
    {
        var propertyId = currentUser.RequireProperty();
        var group = await db.Groups.Include(g => g.Blocks).SingleOrDefaultAsync(g => g.Id == request.Id, cancellationToken)
                    ?? throw new NotFoundException("Group", request.Id);
        group.Release(clock.UtcNow);
        foreach (var t in group.Blocks.Select(b => b.RoomTypeId).Distinct())
            InventoryChanges.Record(db, propertyId, t, group.Arrival, group.Departure, "Group released", clock.UtcNow);
        await db.SaveChangesAsync(cancellationToken);
        await waitlist.MatchAsync(propertyId, cancellationToken);
        return Unit.Value;
    }
}

public sealed record CancelGroupCommand(Guid Id) : IRequest<Unit>, IRequirePermission
{
    public string RequiredPermission => Permissions.Reservations.Groups;
}

internal sealed class CancelGroupCommandHandler(IPmsDbContext db, IDateTimeProvider clock, ICurrentUser currentUser, WaitlistMatcher waitlist)
    : IRequestHandler<CancelGroupCommand, Unit>
{
    public async Task<Unit> Handle(CancelGroupCommand request, CancellationToken cancellationToken)
    {
        var propertyId = currentUser.RequireProperty();
        var group = await db.Groups.Include(g => g.Blocks).SingleOrDefaultAsync(g => g.Id == request.Id, cancellationToken)
                    ?? throw new NotFoundException("Group", request.Id);
        if (await db.Reservations.AnyAsync(r => r.GroupId == group.Id && (r.Status == D.ReservationStatus.Tentative || r.Status == D.ReservationStatus.OnHold
                || r.Status == D.ReservationStatus.Confirmed || r.Status == D.ReservationStatus.CheckedIn), cancellationToken))
            throw new DomainException("Cancel or move the group's reservations first.");
        group.Cancel();
        foreach (var t in group.Blocks.Select(b => b.RoomTypeId).Distinct())
            InventoryChanges.Record(db, propertyId, t, group.Arrival, group.Departure, "Group cancelled", clock.UtcNow);
        await db.SaveChangesAsync(cancellationToken);
        await waitlist.MatchAsync(propertyId, cancellationToken);
        return Unit.Value;
    }
}

// ================================================================ Rooming list (CSV)

/// <summary>One parsed CSV line. Dates and counts are null/zero when the cell was empty or invalid (see Errors).</summary>
public sealed record RoomingListLine(int Line, string FirstName, string LastName, string? Email, string? Phone, string RoomType,
    DateOnly? Arrival, DateOnly? Departure, int Adults, int Children, string? Requests, IReadOnlyList<string> Errors);

/// <summary>
/// Parses a rooming list: a header row, then one row per room. Columns (any order, case-insensitive):
/// FirstName, LastName, RoomType (required); Email, Phone, Arrival, Departure (yyyy-MM-dd, default: the group's dates), Adults (default 1),
/// Children (default 0), Requests. Quoted fields may contain commas, quotes ("") and line breaks.
/// </summary>
public static class RoomingListParser
{
    public const int MaxRows = 500;
    public const int MaxBytes = 1024 * 1024;
    private static readonly string[] Required = ["firstname", "lastname", "roomtype"];

    public static (IReadOnlyList<RoomingListLine> Lines, IReadOnlyList<string> FileErrors) Parse(byte[] content)
    {
        if (content.Length == 0) return ([], ["The file is empty."]);
        if (content.Length > MaxBytes) return ([], [$"The file is larger than {MaxBytes / 1024} KB."]);
        string text;
        try { text = new UTF8Encoding(false, true).GetString(content).TrimStart('﻿'); }
        catch (DecoderFallbackException) { return ([], ["Save the file as UTF-8 CSV."]); }

        var rows = ReadRows(text).Where(r => r.Cells.Any(c => !string.IsNullOrWhiteSpace(c))).ToList();
        if (rows.Count == 0) return ([], ["The file is empty."]);
        var header = rows[0].Cells.Select(h => h.Trim().Replace(" ", "").ToLowerInvariant()).ToList();
        var missing = Required.Where(r => !header.Contains(r)).ToList();
        if (missing.Count > 0) return ([], [$"Missing column(s): {string.Join(", ", missing)}. Expected FirstName, LastName, RoomType and optional Email, Phone, Arrival, Departure, Adults, Children, Requests."]);
        if (rows.Count - 1 > MaxRows) return ([], [$"At most {MaxRows} rows per file."]);
        if (rows.Count == 1) return ([], ["The file has a header but no rows."]);

        string? Cell(List<string> cells, string name)
        {
            var i = header.IndexOf(name);
            return i < 0 || i >= cells.Count || string.IsNullOrWhiteSpace(cells[i]) ? null : cells[i].Trim();
        }

        var lines = new List<RoomingListLine>();
        foreach (var (line, cells) in rows.Skip(1))
        {
            var errors = new List<string>();
            var first = Cell(cells, "firstname") ?? "";
            var last = Cell(cells, "lastname") ?? "";
            var type = (Cell(cells, "roomtype") ?? "").ToUpperInvariant();
            if (first.Length == 0) errors.Add("First name is required.");
            if (last.Length == 0) errors.Add("Last name is required.");
            if (first.Length > 100 || last.Length > 100) errors.Add("Names can be at most 100 characters.");
            if (type.Length == 0) errors.Add("Room type is required.");
            var email = Cell(cells, "email");
            if (email is not null && (email.Length > 256 || !email.Contains('@') || email.StartsWith('@') || email.EndsWith('@'))) errors.Add("The email address is not valid.");
            var phone = Cell(cells, "phone");
            if (phone?.Length > 32) errors.Add("The phone number is too long.");
            var arrival = Date(Cell(cells, "arrival"), "Arrival", errors);
            var departure = Date(Cell(cells, "departure"), "Departure", errors);
            var adults = Count(Cell(cells, "adults"), "Adults", 1, 1, 20, errors);
            var children = Count(Cell(cells, "children"), "Children", 0, 0, 20, errors);
            var requests = Cell(cells, "requests");
            if (requests?.Length > D.Reservation.MaxRequestsLength) errors.Add("Requests are too long.");
            lines.Add(new RoomingListLine(line, first, last, email?.ToLowerInvariant(), phone, type, arrival, departure, adults, children, requests, errors));
        }
        return (lines, []);
    }

    private static DateOnly? Date(string? value, string name, List<string> errors)
    {
        if (value is null) return null;
        if (DateOnly.TryParseExact(value, "yyyy-MM-dd", out var d)) return d;
        errors.Add($"{name} must be a date like 2027-03-01.");
        return null;
    }

    private static int Count(string? value, string name, int fallback, int min, int max, List<string> errors)
    {
        if (value is null) return fallback;
        if (int.TryParse(value, out var n) && n >= min && n <= max) return n;
        errors.Add($"{name} must be a whole number from {min} to {max}.");
        return fallback;
    }

    /// <summary>RFC 4180-style reader: returns each record with the line number it starts on.</summary>
    private static IEnumerable<(int Line, List<string> Cells)> ReadRows(string text)
    {
        var cells = new List<string>();
        var cell = new StringBuilder();
        var quoted = false;
        var line = 1;
        var start = 1;
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (quoted)
            {
                if (c == '"' && i + 1 < text.Length && text[i + 1] == '"') { cell.Append('"'); i++; }
                else if (c == '"') quoted = false;
                else { if (c == '\n') line++; cell.Append(c); }
                continue;
            }
            switch (c)
            {
                case '"' when cell.Length == 0: quoted = true; break;
                case ',': cells.Add(cell.ToString()); cell.Clear(); break;
                case '\r': break;
                case '\n':
                    cells.Add(cell.ToString()); cell.Clear();
                    yield return (start, cells);
                    cells = [];
                    line++;
                    start = line;
                    break;
                default: cell.Append(c); break;
            }
        }
        if (cell.Length > 0 || cells.Count > 0)
        {
            cells.Add(cell.ToString());
            yield return (start, cells);
        }
    }
}

public sealed record PreviewRoomingListCommand(Guid GroupId, byte[] Content) : IRequest<RoomingListPreviewResponse>, IRequirePermission
{
    public string RequiredPermission => Permissions.Reservations.Groups;
}

public sealed record CommitRoomingListCommand(Guid GroupId, byte[] Content) : IRequest<RoomingListCommitResponse>, IRequirePermission
{
    public string RequiredPermission => Permissions.Reservations.Groups;
}

/// <summary>Checks a rooming list against the group: room types, dates, and existing guests matched by email.</summary>
internal sealed class RoomingListChecker(IPmsDbContext db, IBusinessDateProvider businessDates)
{
    public sealed record Checked(D.Group Group, IReadOnlyList<RoomingListRowDto> Rows, IReadOnlyDictionary<string, Guid> RoomTypes, IReadOnlyList<string> FileErrors);

    public async Task<Checked> CheckAsync(Guid propertyId, Guid groupId, byte[] content, CancellationToken ct)
    {
        var group = await db.Groups.AsNoTracking().SingleOrDefaultAsync(g => g.Id == groupId, ct) ?? throw new NotFoundException("Group", groupId);
        if (group.Status == D.GroupStatus.Cancelled) throw new DomainException("A cancelled group cannot take reservations.");
        var (lines, fileErrors) = RoomingListParser.Parse(content);
        var businessDate = await businessDates.GetBusinessDateAsync(propertyId, ct);

        var codes = lines.Select(l => l.RoomType).Where(c => c.Length > 0).Distinct().ToList();
        var types = await db.RoomTypes.Where(t => codes.Contains(t.Code) && t.IsActive).Select(t => new { t.Code, t.Id, t.MaxOccupancy }).ToListAsync(ct);
        var sold = await db.RatePlanRoomTypes.Where(l => l.RatePlanId == group.RatePlanId).Select(l => l.RoomTypeId).ToListAsync(ct);
        var emailKeys = lines.Where(l => l.Email is not null).Select(l => GuestMatching.EmailKey(l.Email)).Distinct().ToList();
        var guests = await db.Guests.AsNoTracking().Where(g => g.IsActive && emailKeys.Contains(g.EmailKey))
            .Select(g => new { g.Id, g.EmailKey, g.FirstName, g.LastName }).ToListAsync(ct);

        var rows = new List<RoomingListRowDto>();
        foreach (var l in lines)
        {
            var errors = l.Errors.ToList();
            var warnings = new List<string>();
            var type = types.SingleOrDefault(t => t.Code == l.RoomType);
            if (l.RoomType.Length > 0 && type is null) errors.Add($"Unknown room type '{l.RoomType}'.");
            else if (type is not null && !sold.Contains(type.Id)) errors.Add($"The group's rate plan is not sold for {type.Code}.");
            else if (type is not null && l.Adults + l.Children > type.MaxOccupancy) errors.Add($"{type.Code} sleeps at most {type.MaxOccupancy}.");
            var arrival = l.Arrival ?? group.Arrival;
            var departure = l.Departure ?? group.Departure;
            if (departure <= arrival) errors.Add("Departure must be after arrival.");
            else if (departure.DayNumber - arrival.DayNumber > D.Reservation.MaxNights) errors.Add($"A stay can be at most {D.Reservation.MaxNights} nights.");
            if (arrival < businessDate) errors.Add("Arrival is before the current business date.");
            if (arrival < group.Arrival || departure > group.Departure) warnings.Add("Outside the group's dates: nights outside the block use general availability.");

            var match = l.Email is null ? null : guests.FirstOrDefault(g => g.EmailKey == GuestMatching.EmailKey(l.Email));
            if (match is not null && (!string.Equals(match.FirstName, l.FirstName, StringComparison.OrdinalIgnoreCase)
                                      || !string.Equals(match.LastName, l.LastName, StringComparison.OrdinalIgnoreCase)))
                warnings.Add($"The email belongs to {match.FirstName} {match.LastName}; that profile will be used.");
            if (l.Email is not null && lines.Count(x => x.Email == l.Email) > 1) warnings.Add("This email appears on more than one row (same guest, several rooms).");
            rows.Add(new RoomingListRowDto(l.Line, l.FirstName, l.LastName, l.Email, l.Phone, l.RoomType, arrival, departure, l.Adults, l.Children, l.Requests,
                match?.Id, match is null ? null : $"{match.FirstName} {match.LastName}", errors, warnings));
        }
        return new Checked(group, rows, types.ToDictionary(t => t.Code, t => t.Id), fileErrors);
    }
}

internal sealed class PreviewRoomingListCommandHandler(RoomingListChecker checker, ICurrentUser currentUser)
    : IRequestHandler<PreviewRoomingListCommand, RoomingListPreviewResponse>
{
    public async Task<RoomingListPreviewResponse> Handle(PreviewRoomingListCommand request, CancellationToken cancellationToken)
    {
        var c = await checker.CheckAsync(currentUser.RequireProperty(), request.GroupId, request.Content, cancellationToken);
        if (c.FileErrors.Count > 0) throw new ValidationException([new FluentValidation.Results.ValidationFailure("File", string.Join(" ", c.FileErrors))]);
        var invalid = c.Rows.Count(r => r.Errors.Count > 0);
        return new RoomingListPreviewResponse(c.Rows.Count, c.Rows.Count - invalid, invalid, invalid == 0 && c.Rows.Count > 0, c.Rows);
    }
}

internal sealed class CommitRoomingListCommandHandler(
    IPmsDbContext db, RoomingListChecker checker, ReservationCreator creator, ITransactionRunner tx, IConfirmationNumberGenerator numbers,
    ICurrentUser currentUser) : IRequestHandler<CommitRoomingListCommand, RoomingListCommitResponse>
{
    public async Task<RoomingListCommitResponse> Handle(CommitRoomingListCommand request, CancellationToken cancellationToken)
    {
        var propertyId = currentUser.RequireProperty();
        var c = await checker.CheckAsync(propertyId, request.GroupId, request.Content, cancellationToken);
        if (c.FileErrors.Count > 0) throw new ValidationException([new FluentValidation.Results.ValidationFailure("File", string.Join(" ", c.FileErrors))]);
        var bad = c.Rows.Where(r => r.Errors.Count > 0).ToList();
        if (bad.Count > 0)
            throw new ValidationException([new FluentValidation.Results.ValidationFailure("File",
                $"{bad.Count} row(s) have errors (first: line {bad[0].Line}: {bad[0].Errors[0]}). Nothing was imported.")]);

        // Numbers are taken first, outside the transaction (a failed import leaves gaps, never duplicates).
        var numbersFor = new List<string>();
        foreach (var _ in c.Rows) numbersFor.Add(await numbers.NextAsync(propertyId, cancellationToken));

        return await tx.RunAsync(async ct =>
        {
            int created = 0, matched = 0;
            var byEmail = new Dictionary<string, Guid>();
            var confirmations = new List<string>();
            for (var i = 0; i < c.Rows.Count; i++)
            {
                var row = c.Rows[i];
                Guid guestId;
                if (row.MatchedGuestId is { } m) { guestId = m; matched++; }
                else if (row.Email is not null && byEmail.TryGetValue(row.Email, out var seen)) guestId = seen;
                else
                {
                    var guest = new Guest(propertyId, row.FirstName, row.LastName);
                    guest.SetContact(row.Email, row.Phone is null ? [] : [(PhoneType.Mobile, row.Phone, true)], noContactDetails: row.Email is null && row.Phone is null);
                    guest.SetCompany(c.Group.CompanyId);
                    db.Guests.Add(guest);
                    await db.SaveChangesAsync(ct); // the creator reads the booker from the database
                    guestId = guest.Id;
                    created++;
                }
                if (row.Email is not null) byEmail[row.Email] = guestId;

                var res = await creator.CreateAsync(propertyId, numbersFor[i], new CreateReservationRequest
                {
                    BookerGuestId = guestId,
                    Arrival = row.Arrival!.Value,
                    Departure = row.Departure!.Value,
                    Rooms = [new ReservationRoomRequest(null, c.RoomTypes[row.RoomType], c.Group.RatePlanId, row.Adults, row.Children, [guestId])],
                    CompanyId = c.Group.CompanyId,
                    SpecialRequests = row.Requests,
                    Guarantee = c.Group.CompanyId is null ? GuaranteeType.None : GuaranteeType.Company,
                    GroupId = c.Group.Id,
                }, ct);
                confirmations.Add(res.ConfirmationNumber);
                // Save per row so the next row's availability check sees this one.
                await db.SaveChangesAsync(ct);
            }
            return new RoomingListCommitResponse(c.Rows.Count, created, matched, confirmations);
        }, cancellationToken);
    }
}
