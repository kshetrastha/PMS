using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Pms.Application.Common.Behaviors;
using Pms.Application.Common.Exceptions;
using Pms.Application.Common.Interfaces;
using Pms.Application.Features.Properties;
using Pms.Contracts.Rooms;
using Pms.Contracts.Security;
using Pms.Domain.Rooms;
using DomainStatus = Pms.Domain.Rooms.RoomOperationalStatus;
using WireStatus = Pms.Contracts.Rooms.RoomOperationalStatus;

namespace Pms.Application.Features.Rooms;

// Out of order / out of service (doc 3(a)(5)(6), 7(f)). Each change needs a reason and a date range and is audited
// (RoomStatusPeriod rows are written with AuditAction.StatusChange).

public sealed record GetRoomStatusPeriodsQuery(Guid RoomId) : IRequest<IReadOnlyList<RoomStatusPeriodDto>>, IRequirePermission
{
    public string RequiredPermission => Permissions.Rooms.Read;
}

internal sealed class GetRoomStatusPeriodsQueryHandler(IPmsDbContext db, ICurrentUser currentUser, IBusinessDateProvider businessDates)
    : IRequestHandler<GetRoomStatusPeriodsQuery, IReadOnlyList<RoomStatusPeriodDto>>
{
    public async Task<IReadOnlyList<RoomStatusPeriodDto>> Handle(GetRoomStatusPeriodsQuery request, CancellationToken cancellationToken)
    {
        var today = await businessDates.GetBusinessDateAsync(currentUser.RequireProperty(), cancellationToken);
        if (!await db.Rooms.AnyAsync(r => r.Id == request.RoomId, cancellationToken)) throw new NotFoundException("Room", request.RoomId);

        var rows = await db.RoomStatusPeriods.AsNoTracking().Where(p => p.RoomId == request.RoomId)
            .OrderByDescending(p => p.StartDate).ThenByDescending(p => p.CreatedAtUtc)
            .Select(p => new
            {
                Period = p,
                CreatedByName = db.Users.Where(u => u.Id == p.CreatedBy).Select(u => u.DisplayName).FirstOrDefault(),
            })
            .Take(100)
            .ToListAsync(cancellationToken);

        return rows.Select(r => new RoomStatusPeriodDto(
            r.Period.Id, (WireStatus)(int)r.Period.Status, r.Period.StartDate, r.Period.EndDate, r.Period.Reason,
            r.Period.IsCancelled, r.Period.Covers(today), r.Period.IsOver(today), r.Period.CreatedAtUtc, r.CreatedByName,
            r.Period.ReleasedAtUtc, r.Period.ReleaseNote)).ToList();
    }
}

public sealed record SetRoomStatusCommand(Guid RoomId, SetRoomStatusRequest Data) : IRequest<Guid>, IRequirePermission
{
    public string RequiredPermission => Permissions.Housekeeping.RoomsOutOfOrder;
}

internal sealed class SetRoomStatusCommandValidator : AbstractValidator<SetRoomStatusCommand>
{
    public const int MaxDays = 366;

    public SetRoomStatusCommandValidator()
    {
        RuleFor(x => x.Data.Status).Must(s => s is WireStatus.OutOfOrder or WireStatus.OutOfService)
            .WithMessage("Choose Out of order or Out of service. To put a room back in service, release its current period.")
            .OverridePropertyName(nameof(SetRoomStatusRequest.Status));
        RuleFor(x => x.Data.EndDate).GreaterThanOrEqualTo(x => x.Data.StartDate).WithMessage("The end date cannot be before the start date.")
            .Must((x, end) => end.DayNumber - x.Data.StartDate.DayNumber < MaxDays).WithMessage($"A period can cover at most {MaxDays} days.")
            .OverridePropertyName(nameof(SetRoomStatusRequest.EndDate));
        RuleFor(x => x.Data.Reason).NotEmpty().WithMessage("A reason is required.").MaximumLength(RoomStatusPeriod.MaxReasonLength)
            .OverridePropertyName(nameof(SetRoomStatusRequest.Reason));
    }
}

internal sealed class SetRoomStatusCommandHandler(IPmsDbContext db, RoomBlocks blocks, Reservations.ITransactionRunner tx) : IRequestHandler<SetRoomStatusCommand, Guid>
{
    public Task<Guid> Handle(SetRoomStatusCommand request, CancellationToken cancellationToken) =>
        tx.RunAsync(async ct =>
        {
            var d = request.Data;
            var period = await blocks.BlockAsync(request.RoomId, (DomainStatus)(int)d.Status, d.StartDate, d.EndDate, d.Reason, ct);
            await db.SaveChangesAsync(ct);
            return period.Id;
        }, cancellationToken);
}

public sealed record ReleaseRoomStatusCommand(Guid RoomId, Guid PeriodId, string? Note) : IRequest, IRequirePermission
{
    public string RequiredPermission => Permissions.Housekeeping.RoomsOutOfOrder;
}

internal sealed class ReleaseRoomStatusCommandValidator : AbstractValidator<ReleaseRoomStatusCommand>
{
    public ReleaseRoomStatusCommandValidator() =>
        RuleFor(x => x.Note).MaximumLength(RoomStatusPeriod.MaxReasonLength);
}

internal sealed class ReleaseRoomStatusCommandHandler(IPmsDbContext db, RoomBlocks blocks) : IRequestHandler<ReleaseRoomStatusCommand>
{
    public async Task Handle(ReleaseRoomStatusCommand request, CancellationToken cancellationToken)
    {
        var period = await db.RoomStatusPeriods.SingleOrDefaultAsync(p => p.Id == request.PeriodId && p.RoomId == request.RoomId, cancellationToken)
                     ?? throw new NotFoundException("Status period", request.PeriodId);
        await blocks.ReleaseAsync(period, request.Note, cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
    }
}
