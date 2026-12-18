using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Pms.Application.Common.Behaviors;
using Pms.Application.Common.Exceptions;
using Pms.Application.Common.Interfaces;
using Pms.Application.Common.Paging;
using Pms.Application.Features.Billing;
using Pms.Application.Features.Guests;
using Pms.Application.Features.Properties;
using Pms.Application.Features.Rates;
using Pms.Application.Features.Reservations;
using Pms.Application.Features.Rooms;
using Pms.Contracts.Common;
using Pms.Contracts.Housekeeping;
using Pms.Contracts.Security;
using Pms.Domain.Common;
using H = Pms.Domain.Housekeeping;
using DomainOp = Pms.Domain.Rooms.RoomOperationalStatus;
using DomainHk = Pms.Domain.Rooms.HousekeepingState;

namespace Pms.Application.Features.Housekeeping;

// Maintenance tickets (doc 3(a)-9, 8(h); approved defaults 7 and 8). A ticket for a room can take it out of order or out of service while it is open,
// through the same status periods as the room screen; closing or cancelling the ticket puts the room back in service and leaves it Dirty.

public static class PhotoRules
{
    public static string? ContentType(ReadOnlySpan<byte> data)
    {
        if (data.Length >= 3 && data[0] == 0xFF && data[1] == 0xD8 && data[2] == 0xFF) return "image/jpeg";
        if (data.Length >= 8 && data[..8].SequenceEqual(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A })) return "image/png";
        if (data.Length >= 12 && data[..4].SequenceEqual("RIFF"u8) && data[8..12].SequenceEqual("WEBP"u8)) return "image/webp";
        return null;
    }
}

internal sealed class MaintenanceSupport(IPmsDbContext db, ICurrentUser user, IDateTimeProvider clock, RoomBlocks blocks, RoomStates states)
{
    public async Task<H.MaintenanceTicket> LoadAsync(Guid id, CancellationToken ct) =>
        await db.MaintenanceTickets.SingleOrDefaultAsync(t => t.Id == id, ct) ?? throw new NotFoundException("Maintenance ticket", id);

    public void Event(H.MaintenanceTicket t, string kind, string? text) =>
        db.MaintenanceTicketEvents.Add(new H.MaintenanceTicketEvent(t.PropertyId, t.Id, kind, text, user.UserId, clock.UtcNow));

    public async Task BlockAsync(H.MaintenanceTicket t, DomainOp status, DateOnly until, IBusinessDateProvider businessDates, CancellationToken ct)
    {
        if (t.RoomId is not { } roomId) throw new DomainException("Only a room ticket can block a room.");
        var today = await businessDates.GetBusinessDateAsync(t.PropertyId, ct);
        var period = await blocks.BlockAsync(roomId, status, today, until, $"Maintenance {t.Number}: {Short(t.Description)}", ct);
        t.Block(period.Id, status);
        Event(t, "Blocked", $"{status} until {until:yyyy-MM-dd}");
    }

    /// <summary>Ends the ticket's block (if any): the room is back in service from the business date, and Dirty so it is cleaned before it is sold.</summary>
    public async Task UnblockAsync(H.MaintenanceTicket t, string note, CancellationToken ct)
    {
        if (t.RoomStatusPeriodId is not { } pid) return;
        var period = await db.RoomStatusPeriods.SingleAsync(p => p.Id == pid, ct);
        try { await blocks.ReleaseAsync(period, $"Maintenance {t.Number}: {note}", ct); }
        catch (ConflictException) { /* already over: nothing to release */ }
        t.Unblock();
        var room = await db.Rooms.SingleAsync(r => r.Id == period.RoomId, ct);
        await states.SetAsync(room, DomainHk.Dirty, $"Back in service after {t.Number}", t.Id, ct);
        Event(t, "Unblocked", note);
    }

    private static string Short(string s) => s.Length > 120 ? s[..120] + "…" : s;
}

// ---------- List and detail ----------

public sealed record GetMaintenanceTicketsQuery : PagedQuery, IRequest<PagedResponse<MaintenanceTicketRow>>, IRequirePermission
{
    public MaintenanceStatus? Status { get; init; }
    public bool? OpenOnly { get; init; }
    public TaskPriority? Priority { get; init; }
    public MaintenanceCategory? Category { get; init; }
    public Guid? RoomId { get; init; }
    public Guid? AssignedToUserId { get; init; }
    public string RequiredPermission => Permissions.Housekeeping.MaintenanceRead;

    public static readonly SortMap<TicketRow> Sorts = new("reported",
        SortMap<TicketRow>.Key("reported", t => t.Ticket.ReportedAtUtc),
        SortMap<TicketRow>.Key("number", t => t.Ticket.Number),
        SortMap<TicketRow>.Key("priority", t => t.Ticket.Priority).Then(t => t.Ticket.ReportedAtUtc),
        SortMap<TicketRow>.Key("status", t => t.Ticket.Status).Then(t => t.Ticket.ReportedAtUtc),
        SortMap<TicketRow>.Key("room", t => t.RoomNumber).Then(t => t.Ticket.Area));
}

public sealed class TicketRow
{
    public H.MaintenanceTicket Ticket { get; init; } = default!;
    public string? RoomNumber { get; init; }
    public string? AssignedTo { get; init; }
    public string? ReportedBy { get; init; }
    public int Photos { get; init; }
}

internal sealed class GetMaintenanceTicketsQueryHandler(IPmsDbContext db) : IRequestHandler<GetMaintenanceTicketsQuery, PagedResponse<MaintenanceTicketRow>>
{
    public async Task<PagedResponse<MaintenanceTicketRow>> Handle(GetMaintenanceTicketsQuery request, CancellationToken cancellationToken)
    {
        var q = db.MaintenanceTickets.AsNoTracking();
        if (request.Status is { } s) q = q.Where(t => t.Status == s.Map<H.MaintenanceStatus>());
        if (request.OpenOnly == true)
            q = q.Where(t => t.Status == H.MaintenanceStatus.Open || t.Status == H.MaintenanceStatus.InProgress || t.Status == H.MaintenanceStatus.OnHold);
        if (request.Priority is { } p) q = q.Where(t => t.Priority == p.Map<H.TaskPriority>());
        if (request.Category is { } c) q = q.Where(t => t.Category == c.Map<H.MaintenanceCategory>());
        if (request.RoomId is { } r) q = q.Where(t => t.RoomId == r);
        if (request.AssignedToUserId is { } a) q = q.Where(t => t.AssignedToUserId == a);
        var rows = from t in q
                   join room in db.Rooms on t.RoomId equals room.Id into rs
                   from room in rs.DefaultIfEmpty()
                   join u in db.Users on t.AssignedToUserId equals u.Id into us
                   from u in us.DefaultIfEmpty()
                   join rep in db.Users on t.ReportedBy equals rep.Id into reps
                   from rep in reps.DefaultIfEmpty()
                   select new TicketRow
                   {
                       Ticket = t, RoomNumber = room == null ? null : room.RoomNumber, AssignedTo = u == null ? t.AssignedToName : u.DisplayName,
                       ReportedBy = rep == null ? null : rep.DisplayName, Photos = db.MaintenanceTicketPhotos.Count(ph => ph.TicketId == t.Id),
                   };
        if (request.Term is { } term)
        {
            var lower = term.ToLower();
            rows = rows.Where(x => x.Ticket.Number.ToLower().Contains(lower) || x.Ticket.Description.ToLower().Contains(lower)
                                   || (x.RoomNumber != null && x.RoomNumber.ToLower().Contains(lower)) || (x.Ticket.Area != null && x.Ticket.Area.ToLower().Contains(lower)));
        }
        var q2 = request with { SortDir = request.SortDir ?? (request.SortBy is null ? "desc" : null) };
        var page = await GetMaintenanceTicketsQuery.Sorts.Apply(rows, q2).ToPagedResultAsync(q2, cancellationToken);
        return page.Map(x => new MaintenanceTicketRow(x.Ticket.Id, x.Ticket.Number, x.Ticket.RoomId, x.RoomNumber, x.Ticket.Area,
            x.Ticket.Category.Map<MaintenanceCategory>(), x.Ticket.Priority.Map<TaskPriority>(), x.Ticket.Status.Map<MaintenanceStatus>(), x.Ticket.Description,
            x.AssignedTo, x.Ticket.ReportedAtUtc, x.ReportedBy, x.Ticket.BlockStatus?.Map<Contracts.Rooms.RoomOperationalStatus>(), x.Photos));
    }
}

public sealed record GetMaintenanceTicketQuery(Guid Id) : IRequest<MaintenanceTicketDetail>, IRequirePermission
{
    public string RequiredPermission => Permissions.Housekeeping.MaintenanceRead;
}

internal sealed class GetMaintenanceTicketQueryHandler(IPmsDbContext db) : IRequestHandler<GetMaintenanceTicketQuery, MaintenanceTicketDetail>
{
    public async Task<MaintenanceTicketDetail> Handle(GetMaintenanceTicketQuery request, CancellationToken cancellationToken)
    {
        var t = await db.MaintenanceTickets.AsNoTracking().SingleOrDefaultAsync(x => x.Id == request.Id, cancellationToken)
                ?? throw new NotFoundException("Maintenance ticket", request.Id);
        var room = t.RoomId is { } rid ? await db.Rooms.AsNoTracking().Where(r => r.Id == rid).Select(r => r.RoomNumber).SingleAsync(cancellationToken) : null;
        var photos = await db.MaintenanceTicketPhotos.AsNoTracking().Where(p => p.TicketId == t.Id).OrderBy(p => p.CreatedAtUtc).ToListAsync(cancellationToken);
        var events = await db.MaintenanceTicketEvents.AsNoTracking().Where(e => e.TicketId == t.Id).OrderBy(e => e.AtUtc).ToListAsync(cancellationToken);
        var ids = events.Select(e => e.UserId).Append(t.AssignedToUserId).Append(t.ReportedBy).Where(x => x != null).Select(x => x!.Value).Distinct().ToList();
        var names = await db.Users.AsNoTracking().Where(u => ids.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.DisplayName, cancellationToken);
        DateOnly? until = t.RoomStatusPeriodId is { } pid
            ? await db.RoomStatusPeriods.AsNoTracking().Where(p => p.Id == pid).Select(p => (DateOnly?)p.EndDate).SingleOrDefaultAsync(cancellationToken)
            : null;
        string? Name(Guid? id) => id is { } x ? names.GetValueOrDefault(x) : null;
        return new MaintenanceTicketDetail(t.Id, t.Number, t.RoomId, room, t.Area, t.Category.Map<MaintenanceCategory>(), t.Priority.Map<TaskPriority>(),
            t.Status.Map<MaintenanceStatus>(), t.Description, t.AssignedToUserId, Name(t.AssignedToUserId) ?? t.AssignedToName, t.Resolution, t.ReportedAtUtc,
            Name(t.ReportedBy), t.ResolvedAtUtc, t.ClosedAtUtc, t.BlockStatus?.Map<Contracts.Rooms.RoomOperationalStatus>(), t.RoomStatusPeriodId, until,
            photos.Select(p => new MaintenancePhotoDto(p.Id, p.FileName, p.ContentType, p.SizeBytes, p.CreatedAtUtc)).ToList(),
            events.Select(e => new MaintenanceEventDto(e.Kind, e.Text, Name(e.UserId), e.AtUtc)).ToList(), t.Version.ToString());
    }
}

// ---------- Create and change ----------

public sealed record CreateMaintenanceTicketCommand(CreateMaintenanceRequest Data) : IRequest<MaintenanceCreatedResponse>, IRequirePermission
{
    public string RequiredPermission => Permissions.Housekeeping.MaintenanceCreate;
}

internal sealed class CreateMaintenanceTicketCommandValidator : AbstractValidator<CreateMaintenanceTicketCommand>
{
    public CreateMaintenanceTicketCommandValidator()
    {
        RuleFor(x => x.Data.Description).NotEmpty().MaximumLength(H.MaintenanceTicket.MaxDescriptionLength)
            .OverridePropertyName(nameof(CreateMaintenanceRequest.Description));
        RuleFor(x => x.Data.Area).MaximumLength(H.MaintenanceTicket.MaxAreaLength).OverridePropertyName(nameof(CreateMaintenanceRequest.Area));
        RuleFor(x => x.Data).Must(d => (d.RoomId is not null) != !string.IsNullOrWhiteSpace(d.Area))
            .WithMessage("Choose a room or describe the area, not both.").OverridePropertyName(nameof(CreateMaintenanceRequest.RoomId));
        RuleFor(x => x.Data.Category).IsInEnum().OverridePropertyName(nameof(CreateMaintenanceRequest.Category));
        RuleFor(x => x.Data.Priority).IsInEnum().OverridePropertyName(nameof(CreateMaintenanceRequest.Priority));
        RuleFor(x => x.Data.Block).Must(b => b is Contracts.Rooms.RoomOperationalStatus.OutOfOrder or Contracts.Rooms.RoomOperationalStatus.OutOfService)
            .When(x => x.Data.Block is not null).WithMessage("A block is Out of order or Out of service.").OverridePropertyName(nameof(CreateMaintenanceRequest.Block));
        RuleFor(x => x.Data.BlockedUntil).NotNull().When(x => x.Data.Block is not null).WithMessage("When is the room expected back?")
            .OverridePropertyName(nameof(CreateMaintenanceRequest.BlockedUntil));
        RuleFor(x => x.Data.RoomId).NotNull().When(x => x.Data.Block is not null).WithMessage("Only a room can be blocked.")
            .OverridePropertyName(nameof(CreateMaintenanceRequest.RoomId));
    }
}

internal sealed class CreateMaintenanceTicketCommandHandler(IPmsDbContext db, ICurrentUser user, IDateTimeProvider clock, IDocumentNumbers numbers,
    ITransactionRunner tx, IPermissionService permissions, IBusinessDateProvider businessDates, MaintenanceSupport support)
    : IRequestHandler<CreateMaintenanceTicketCommand, MaintenanceCreatedResponse>
{
    public async Task<MaintenanceCreatedResponse> Handle(CreateMaintenanceTicketCommand request, CancellationToken cancellationToken)
    {
        var d = request.Data;
        var propertyId = user.RequireProperty();
        if (d.Block is not null && !await permissions.HasPermissionAsync(Permissions.Housekeeping.RoomsOutOfOrder, cancellationToken))
            throw new ForbiddenAccessException(Permissions.Housekeeping.RoomsOutOfOrder);
        if (d.RoomId is { } rid && !await db.Rooms.AnyAsync(r => r.Id == rid && r.IsActive, cancellationToken)) throw new NotFoundException("Room", rid);
        return await tx.RunAsync(async ct =>
        {
            var n = await numbers.NextAsync(propertyId, Domain.Billing.DocumentSequence.MaintenanceTicket, 0, ct);
            var t = new H.MaintenanceTicket(propertyId, $"MT-{n:000000}", d.RoomId, d.RoomId is null ? d.Area : null, d.Category.Map<H.MaintenanceCategory>(),
                d.Priority.Map<H.TaskPriority>(), d.Description, user.UserId, clock.UtcNow);
            db.MaintenanceTickets.Add(t);
            support.Event(t, "Created", null);
            if (d.Block is { } block) await support.BlockAsync(t, block.Map<DomainOp>(), d.BlockedUntil!.Value, businessDates, ct);
            await db.SaveChangesAsync(ct);
            return new MaintenanceCreatedResponse(t.Id, t.Number);
        }, cancellationToken);
    }
}

public enum MaintenanceAction { Update, Assign, Status, Resolve, Close, Cancel, Block, Unblock }

/// <summary>Every change of an existing ticket (maintenance.manage; blocks also need housekeeping.roomsoutoforder).</summary>
public sealed record ChangeMaintenanceTicketCommand(Guid Id, MaintenanceAction Action) : IRequest<Unit>, IRequirePermission
{
    public UpdateMaintenanceRequest? Update { get; init; }
    public AssignMaintenanceRequest? Assign { get; init; }
    public MaintenanceStatusRequest? Status { get; init; }
    public ResolveMaintenanceRequest? Resolve { get; init; }
    public BlockRoomRequest? Block { get; init; }
    public string? Note { get; init; }
    public string RequiredPermission => Permissions.Housekeeping.MaintenanceManage;
}

internal sealed class ChangeMaintenanceTicketCommandValidator : AbstractValidator<ChangeMaintenanceTicketCommand>
{
    public ChangeMaintenanceTicketCommandValidator()
    {
        RuleFor(x => x.Update).NotNull().When(x => x.Action == MaintenanceAction.Update);
        RuleFor(x => x.Update!.Description).NotEmpty().MaximumLength(H.MaintenanceTicket.MaxDescriptionLength).When(x => x.Update is not null)
            .OverridePropertyName("Description");
        RuleFor(x => x.Resolve!.Resolution).NotEmpty().MaximumLength(H.MaintenanceTicket.MaxDescriptionLength).When(x => x.Action == MaintenanceAction.Resolve)
            .OverridePropertyName("Resolution");
        RuleFor(x => x.Resolve).NotNull().When(x => x.Action == MaintenanceAction.Resolve).WithMessage("A resolution is required.");
        RuleFor(x => x.Status).NotNull().When(x => x.Action == MaintenanceAction.Status);
        RuleFor(x => x.Block).NotNull().When(x => x.Action == MaintenanceAction.Block);
        RuleFor(x => x.Block!.Status).Must(s => s is Contracts.Rooms.RoomOperationalStatus.OutOfOrder or Contracts.Rooms.RoomOperationalStatus.OutOfService)
            .When(x => x.Block is not null).WithMessage("A block is Out of order or Out of service.").OverridePropertyName("Status");
        RuleFor(x => x.Assign!.Name).MaximumLength(120).When(x => x.Assign is not null).OverridePropertyName("Name");
    }
}

internal sealed class ChangeMaintenanceTicketCommandHandler(IPmsDbContext db, MaintenanceSupport support, IPermissionService permissions,
    IDateTimeProvider clock, ITransactionRunner tx, IBusinessDateProvider businessDates, RoomBlocks blocks)
    : IRequestHandler<ChangeMaintenanceTicketCommand, Unit>
{
    public async Task<Unit> Handle(ChangeMaintenanceTicketCommand request, CancellationToken cancellationToken)
    {
        if (request.Action is MaintenanceAction.Block or MaintenanceAction.Unblock
            && !await permissions.HasPermissionAsync(Permissions.Housekeeping.RoomsOutOfOrder, cancellationToken))
            throw new ForbiddenAccessException(Permissions.Housekeeping.RoomsOutOfOrder);
        return await tx.RunAsync(async ct =>
        {
            var t = await support.LoadAsync(request.Id, ct);
            var now = clock.UtcNow;
            switch (request.Action)
            {
                case MaintenanceAction.Update:
                    var u = request.Update!;
                    t.Update(u.Category.Map<H.MaintenanceCategory>(), u.Priority.Map<H.TaskPriority>(), u.Description);
                    support.Event(t, "Updated", null);
                    break;
                case MaintenanceAction.Assign:
                    var a = request.Assign!;
                    string? name = a.Name;
                    if (a.UserId is { } uid)
                    {
                        var user = await db.Users.AsNoTracking().Where(x => x.Id == uid && x.IsActive).Select(x => x.DisplayName).SingleOrDefaultAsync(ct)
                                   ?? throw new NotFoundException("User", uid);
                        name = null;
                        support.Event(t, "Assigned", user);
                    }
                    else support.Event(t, "Assigned", a.Name ?? "Nobody");
                    t.Assign(a.UserId, name);
                    break;
                case MaintenanceAction.Status:
                    t.SetStatus(request.Status!.Status.Map<H.MaintenanceStatus>());
                    support.Event(t, request.Status.Status.ToString(), request.Status.Note);
                    break;
                case MaintenanceAction.Resolve:
                    t.Resolve(request.Resolve!.Resolution, now);
                    support.Event(t, "Resolved", request.Resolve.Resolution);
                    break;
                case MaintenanceAction.Close:
                    t.Close(now);
                    await support.UnblockAsync(t, "Ticket closed", ct);
                    support.Event(t, "Closed", request.Note);
                    break;
                case MaintenanceAction.Cancel:
                    t.Cancel(now);
                    await support.UnblockAsync(t, "Ticket cancelled", ct);
                    support.Event(t, "Cancelled", request.Note);
                    break;
                case MaintenanceAction.Block:
                    var b = request.Block!;
                    if (t.RoomStatusPeriodId is { } pid)
                    {
                        // Already blocked: change the expected back date.
                        var period = await db.RoomStatusPeriods.SingleAsync(p => p.Id == pid, ct);
                        await blocks.ChangeEndAsync(period, b.Until, ct);
                        support.Event(t, "Block changed", $"Until {b.Until:yyyy-MM-dd}");
                    }
                    else await support.BlockAsync(t, b.Status.Map<DomainOp>(), b.Until, businessDates, ct);
                    break;
                case MaintenanceAction.Unblock:
                    await support.UnblockAsync(t, request.Note ?? "Back in service", ct);
                    break;
            }
            await db.SaveChangesAsync(ct);
            return Unit.Value;
        }, cancellationToken);
    }
}

// ---------- Photos ----------

public sealed record AddMaintenancePhotoCommand(Guid TicketId, UploadedFile File, string FileName) : IRequest<Guid>, IRequirePermission
{
    public string RequiredPermission => Permissions.Housekeeping.MaintenanceCreate;
}

internal sealed class AddMaintenancePhotoCommandValidator : AbstractValidator<AddMaintenancePhotoCommand>
{
    public AddMaintenancePhotoCommandValidator() =>
        RuleFor(x => x.File).Custom((file, ctx) =>
        {
            if (file.Content.Length == 0) ctx.AddFailure("Photo", "The file is empty.");
            else if (file.Content.Length > H.MaintenanceTicket.MaxPhotoBytes) ctx.AddFailure("Photo", "A photo must be 5 MB or smaller.");
            else if (PhotoRules.ContentType(file.Content) is null) ctx.AddFailure("Photo", "Upload a JPEG, PNG or WebP photo.");
        });
}

internal sealed class AddMaintenancePhotoCommandHandler(IPmsDbContext db, IDocumentBlobStore blobs, MaintenanceSupport support)
    : IRequestHandler<AddMaintenancePhotoCommand, Guid>
{
    public async Task<Guid> Handle(AddMaintenancePhotoCommand request, CancellationToken cancellationToken)
    {
        var t = await support.LoadAsync(request.TicketId, cancellationToken);
        if (await db.MaintenanceTicketPhotos.CountAsync(p => p.TicketId == t.Id, cancellationToken) >= H.MaintenanceTicket.MaxPhotos)
            throw new DomainException($"A ticket can have at most {H.MaintenanceTicket.MaxPhotos} photos.", "too_many_photos");
        var name = Guid.NewGuid().ToString("N");
        await blobs.SaveAsync(name, request.File.Content, cancellationToken);
        var fileName = Path.GetFileName(string.IsNullOrWhiteSpace(request.FileName) ? "photo" : request.FileName);
        var photo = new H.MaintenanceTicketPhoto(t.PropertyId, t.Id, name, PhotoRules.ContentType(request.File.Content)!, fileName, request.File.Content.Length);
        db.MaintenanceTicketPhotos.Add(photo);
        support.Event(t, "Photo added", fileName);
        await db.SaveChangesAsync(cancellationToken);
        return photo.Id;
    }
}

public sealed record MaintenancePhoto(byte[] Content, string ContentType, string FileName);

public sealed record GetMaintenancePhotoQuery(Guid TicketId, Guid PhotoId) : IRequest<MaintenancePhoto>, IRequirePermission
{
    public string RequiredPermission => Permissions.Housekeeping.MaintenanceRead;
}

internal sealed class GetMaintenancePhotoQueryHandler(IPmsDbContext db, IDocumentBlobStore blobs) : IRequestHandler<GetMaintenancePhotoQuery, MaintenancePhoto>
{
    public async Task<MaintenancePhoto> Handle(GetMaintenancePhotoQuery request, CancellationToken cancellationToken)
    {
        var p = await db.MaintenanceTicketPhotos.AsNoTracking().SingleOrDefaultAsync(x => x.Id == request.PhotoId && x.TicketId == request.TicketId, cancellationToken)
                ?? throw new NotFoundException("Photo", request.PhotoId);
        var bytes = await blobs.ReadAsync(p.BlobName, cancellationToken) ?? throw new NotFoundException("Photo", request.PhotoId);
        return new MaintenancePhoto(bytes, p.ContentType, p.FileName);
    }
}
