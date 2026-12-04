namespace Poultry.Infrastructure.Erp;

/// <summary>Placeholder until the Google Drive backup port lands (lib/backup-scheduler.ts).</summary>
public static partial class BackupScheduler
{
    public static Func<Task>? Reschedule { get; set; }

    public static Task RescheduleAsync() => Reschedule?.Invoke() ?? Task.CompletedTask;
}
