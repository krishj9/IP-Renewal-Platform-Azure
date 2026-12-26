using IpPlatform.BuildingBlocks.Domain;

namespace IpPlatform.Modules.Docketing.Domain.ValueObjects;

public sealed record DeadlineWindow
{
    public DateOnly WindowOpenDate { get; }
    public DateOnly RawDueDate { get; }
    public DateOnly DueDate { get; }
    public DateOnly GraceEndDate { get; }

    private DeadlineWindow()
    {
    }

    private DeadlineWindow(
        DateOnly windowOpenDate,
        DateOnly rawDueDate,
        DateOnly dueDate,
        DateOnly graceEndDate)
    {
        WindowOpenDate = windowOpenDate;
        RawDueDate = rawDueDate;
        DueDate = dueDate;
        GraceEndDate = graceEndDate;
    }

    public static DeadlineWindow Create(
        DateOnly windowOpenDate,
        DateOnly rawDueDate,
        DateOnly dueDate,
        DateOnly graceEndDate)
    {
        if (dueDate < rawDueDate)
        {
            throw new DomainException(
                "INVALID_DEADLINE_WINDOW",
                "Adjusted due date cannot be earlier than the raw due date.",
                httpStatusCode: 400);
        }

        if (windowOpenDate > dueDate)
        {
            throw new DomainException(
                "INVALID_DEADLINE_WINDOW",
                "Window open date cannot be after the due date.",
                httpStatusCode: 400);
        }

        if (graceEndDate < dueDate)
        {
            throw new DomainException(
                "INVALID_DEADLINE_WINDOW",
                "Grace period end date cannot be earlier than the due date.",
                httpStatusCode: 400);
        }

        return new DeadlineWindow(windowOpenDate, rawDueDate, dueDate, graceEndDate);
    }
}
