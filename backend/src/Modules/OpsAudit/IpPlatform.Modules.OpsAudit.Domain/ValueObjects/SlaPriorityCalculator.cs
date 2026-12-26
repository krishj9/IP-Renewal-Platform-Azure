using IpPlatform.Modules.OpsAudit.Domain.Enums;

namespace IpPlatform.Modules.OpsAudit.Domain.ValueObjects;

public static class SlaPriorityCalculator
{
    public static SlaPriority Calculate(DateOnly dueDate, DateOnly asOfDate)
    {
        var daysRemaining = dueDate.DayNumber - asOfDate.DayNumber;
        return daysRemaining switch
        {
            <= 7 => SlaPriority.CRITICAL,
            <= 30 => SlaPriority.HIGH,
            <= 60 => SlaPriority.MEDIUM,
            _ => SlaPriority.LOW
        };
    }
}
