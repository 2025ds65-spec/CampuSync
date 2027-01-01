using Npgsql;

namespace CampusSync.Api.Services;

public sealed class ComplaintEscalationService(
    NpgsqlDataSource dataSource,
    ILogger<ComplaintEscalationService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(15));
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            await EscalateOverdueComplaintsAsync(stoppingToken);
        }
    }

    private async Task EscalateOverdueComplaintsAsync(CancellationToken cancellationToken)
    {
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var query = new NpgsqlCommand(
            """
            SELECT p.id, aa.authority_id, aa.assigned_at,
                   next_authority.account_id AS next_authority_id,
                   CASE WHEN last_update.updated_at IS NULL
                        THEN COALESCE(route.acknowledgement_days, 2)
                        ELSE COALESCE(route.response_days, 5)
                    END AS response_days,
                   GREATEST(
                       aa.assigned_at,
                       COALESCE(last_update.updated_at, aa.assigned_at),
                       COALESCE(reopened.created_at, aa.assigned_at)
                   )
                       AS response_started_at
              FROM authority_assignments aa
              JOIN posts p ON p.id = aa.post_id
              JOIN accounts current_account ON current_account.id = aa.authority_id
              LEFT JOIN complaint_routes route
                ON lower(route.category) = lower(p.category)
              LEFT JOIN LATERAL (
                  SELECT campussync_next_escalation_authority(
                      p.id, aa.authority_id
                  ) AS account_id
              ) next_authority ON TRUE
              LEFT JOIN LATERAL (
                  SELECT max(cu.created_at) AS updated_at
                    FROM complaint_updates cu
                   WHERE cu.post_id = p.id
                     AND NOT cu.is_internal
                     AND (cu.author_id = aa.authority_id OR EXISTS (
                         SELECT 1 FROM authority_team_memberships tm
                          WHERE tm.team_account_id = aa.authority_id
                            AND tm.member_account_id = cu.author_id
                     ))
              ) last_update ON TRUE
              LEFT JOIN LATERAL (
                  SELECT max(history.created_at) AS created_at
                    FROM complaint_action_history history
                   WHERE history.post_id = p.id
                     AND history.action_type IN ('reopened', 'student_replied')
              ) reopened ON TRUE
              LEFT JOIN complaint_groups cg ON cg.id = p.merged_group_id
             WHERE p.post_type = 'complaint'
               AND p.status IN ('posted', 'working')
               AND current_account.role = 'authority'
               AND (cg.id IS NULL OR cg.canonical_post_id = p.id)
               AND next_authority.account_id IS DISTINCT FROM aa.authority_id
             FOR UPDATE OF p, aa SKIP LOCKED
            """,
            connection);
        await using var reader = await query.ExecuteReaderAsync(cancellationToken);
        var candidates = new List<(
            Guid Post,
            Guid From,
            Guid To,
            DateTime AssignedAt,
            DateTime ResponseStartedAt,
            int ResponseDays)>();
        var noReviewQueue = new List<Guid>();
        while (await reader.ReadAsync(cancellationToken))
        {
            var assignedAt = reader.GetDateTime(2);
            var responseDays = reader.GetInt32(4);
            var responseStartedAt = reader.GetDateTime(5);
            if (WorkingDaysBetween(responseStartedAt, DateTime.UtcNow) < responseDays) continue;
            if (reader.IsDBNull(3))
            {
                noReviewQueue.Add(reader.GetGuid(0));
                continue;
            }
            candidates.Add((
                reader.GetGuid(0),
                reader.GetGuid(1),
                reader.GetGuid(3),
                assignedAt,
                responseStartedAt,
                responseDays));
        }
        await reader.CloseAsync();

        foreach (var postId in noReviewQueue)
        {
            logger.LogCritical(
                "Complaint {PostId} is overdue but no authorized admin review account is available.",
                postId);
        }

        foreach (var candidate in candidates)
        {
            await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
            await using var stillAssigned = new NpgsqlCommand(
                """
                SELECT EXISTS (
                    SELECT 1 FROM authority_assignments aa
                     JOIN posts p ON p.id = aa.post_id
                     WHERE p.id = @post AND aa.authority_id = @from
                       AND aa.assigned_at = @assigned_at
                       AND p.status IN ('posted', 'working')
                       AND campussync_next_escalation_authority(p.id, @from) = @to
                       AND GREATEST(
                           aa.assigned_at,
                           COALESCE((
                               SELECT max(cu.created_at) FROM complaint_updates cu
                                WHERE cu.post_id = p.id AND NOT cu.is_internal
                                  AND (cu.author_id = @from OR EXISTS (
                                      SELECT 1 FROM authority_team_memberships tm
                                       WHERE tm.team_account_id = @from
                                         AND tm.member_account_id = cu.author_id
                                  ))
                           ), aa.assigned_at),
                           COALESCE((
                               SELECT max(history.created_at)
                                 FROM complaint_action_history history
                                WHERE history.post_id = p.id
                                  AND history.action_type IN ('reopened', 'student_replied')
                           ), aa.assigned_at)
                       ) = @response_started_at
                       AND NOT EXISTS (
                           SELECT 1 FROM complaint_groups cg
                            WHERE cg.id = p.merged_group_id
                              AND cg.canonical_post_id <> p.id
                       )
                )
                """,
                connection,
                transaction);
            stillAssigned.Parameters.AddWithValue("post", candidate.Post);
            stillAssigned.Parameters.AddWithValue("from", candidate.From);
            stillAssigned.Parameters.AddWithValue("to", candidate.To);
            stillAssigned.Parameters.AddWithValue("assigned_at", candidate.AssignedAt);
            stillAssigned.Parameters.AddWithValue("response_started_at", candidate.ResponseStartedAt);
            if (!(bool)(await stillAssigned.ExecuteScalarAsync(cancellationToken) ?? false))
            {
                await transaction.RollbackAsync(cancellationToken);
                continue;
            }

            await using (var assign = new NpgsqlCommand(
                """
                UPDATE authority_assignments
                   SET authority_id = @to, assigned_at = NOW(), handler_account_id = NULL
                 WHERE post_id = @post AND authority_id = @from
                   AND assigned_at = @assigned_at
                """,
                connection,
                transaction))
            {
                assign.Parameters.AddWithValue("to", candidate.To);
                assign.Parameters.AddWithValue("post", candidate.Post);
                assign.Parameters.AddWithValue("from", candidate.From);
                assign.Parameters.AddWithValue("assigned_at", candidate.AssignedAt);
                if (await assign.ExecuteNonQueryAsync(cancellationToken) == 0)
                {
                    await transaction.RollbackAsync(cancellationToken);
                    continue;
                }
            }

            var reason = $"No authority update was received within {candidate.ResponseDays} working days.";
            await using (var history = new NpgsqlCommand(
                """
                UPDATE complaint_assignment_history SET ended_at = NOW()
                 WHERE post_id = @post AND ended_at IS NULL
                """,
                connection,
                transaction))
            {
                history.Parameters.AddWithValue("post", candidate.Post);
                await history.ExecuteNonQueryAsync(cancellationToken);
            }
            await using (var history = new NpgsqlCommand(
                """
                INSERT INTO complaint_assignment_history (
                    id, post_id, from_authority_id, to_authority_id, source, reason
                )
                VALUES (@id, @post, @from, @to, 'escalation', @reason)
                """,
                connection,
                transaction))
            {
                history.Parameters.AddWithValue("id", Guid.NewGuid());
                history.Parameters.AddWithValue("post", candidate.Post);
                history.Parameters.AddWithValue("from", candidate.From);
                history.Parameters.AddWithValue("to", candidate.To);
                history.Parameters.AddWithValue("reason", reason);
                await history.ExecuteNonQueryAsync(cancellationToken);
            }
            await using (var escalation = new NpgsqlCommand(
                """
                INSERT INTO complaint_escalations (
                    id, post_id, from_authority_id, to_authority_id, reason
                )
                VALUES (@id, @post, @from, @to, @reason)
                """,
                connection,
                transaction))
            {
                escalation.Parameters.AddWithValue("id", Guid.NewGuid());
                escalation.Parameters.AddWithValue("post", candidate.Post);
                escalation.Parameters.AddWithValue("from", candidate.From);
                escalation.Parameters.AddWithValue("to", candidate.To);
                escalation.Parameters.AddWithValue("reason", reason);
                await escalation.ExecuteNonQueryAsync(cancellationToken);
            }
            await using (var notification = new NpgsqlCommand(
                """
                INSERT INTO authority_notifications (id, authority_id, post_id, notification_type)
                VALUES (@id, @authority, @post, 'escalation')
                ON CONFLICT (authority_id, post_id, notification_type)
                DO UPDATE SET read_at = NULL, created_at = NOW()
                """,
                connection,
                transaction))
            {
                notification.Parameters.AddWithValue("id", Guid.NewGuid());
                notification.Parameters.AddWithValue("authority", candidate.To);
                notification.Parameters.AddWithValue("post", candidate.Post);
                await notification.ExecuteNonQueryAsync(cancellationToken);
            }
            await transaction.CommitAsync(cancellationToken);
            logger.LogInformation(
                "Complaint {PostId} escalated from {FromAuthorityId} to {ToAuthorityId}.",
                candidate.Post,
                candidate.From,
                candidate.To);
        }
    }

    private static int WorkingDaysBetween(DateTime start, DateTime end)
    {
        var days = 0;
        for (var date = start.Date.AddDays(1); date <= end.Date; date = date.AddDays(1))
        {
            if (date.DayOfWeek is not (DayOfWeek.Saturday or DayOfWeek.Sunday))
                days++;
        }
        return days;
    }
}
