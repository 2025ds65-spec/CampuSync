using Npgsql;

namespace CampusSync.Api.Services;

public sealed class EventReminderService(
    NpgsqlDataSource dataSource,
    ILogger<EventReminderService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await DeliverDueRemindersAsync(stoppingToken);
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(15));
        while (await timer.WaitForNextTickAsync(stoppingToken))
            await DeliverDueRemindersAsync(stoppingToken);
    }

    private async Task DeliverDueRemindersAsync(CancellationToken cancellationToken)
    {
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        await using var command = new NpgsqlCommand(
            """
            WITH due AS (
                INSERT INTO event_reminder_deliveries (
                    post_id, account_id, reminder_window
                )
                SELECT er.post_id, er.account_id, '24h'
                  FROM (
                      SELECT post_id, account_id FROM event_rsvps
                      UNION
                      SELECT post_id, account_id FROM event_subscriptions
                       WHERE reminders_enabled
                  ) er
                  JOIN event_details ed ON ed.post_id = er.post_id
                  JOIN event_submissions es ON es.post_id = er.post_id
                 WHERE ed.event_status <> 'cancelled'
                   AND es.approval_status = 'approved'
                   AND ed.starts_at > NOW()
                   AND ed.starts_at <= NOW() + INTERVAL '24 hours'
                ON CONFLICT DO NOTHING
                RETURNING post_id, account_id
            )
            INSERT INTO user_notifications (
                id, account_id, post_id, notification_type, body
            )
            SELECT gen_random_uuid(), due.account_id, due.post_id, 'event_reminder',
                   'An event you marked is happening within 24 hours.'
              FROM due
            """,
            connection,
            transaction);
        var delivered = await command.ExecuteNonQueryAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        if (delivered > 0)
            logger.LogInformation("Delivered {ReminderCount} event reminders.", delivered);
    }
}
