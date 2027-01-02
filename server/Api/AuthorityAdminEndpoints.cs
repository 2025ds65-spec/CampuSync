using System.Text.Json;
using Npgsql;
using NpgsqlTypes;

namespace CampusSync.Api;

internal static class AuthorityAdminEndpoints
{
    public static void MapAuthorityAdminEndpoints(this WebApplication app)
    {
        app.MapGet("/api/v1/authority/notifications", async (
            HttpContext context,
            NpgsqlDataSource source,
            CancellationToken cancellationToken,
            string? cursor = null,
            int limit = 50) =>
        {
            var user = context.User();
            if (user is null) return Results.Unauthorized();
            if (user.Role is not ("authority" or "admin")) return ApiResults.Forbidden();
            CreatedAtCursor? after;
            try
            {
                after = CursorTokens.Decode(cursor);
            }
            catch (FormatException)
            {
                return Results.BadRequest(new { error = "Notification cursor is invalid." });
            }
            var pageSize = limit < 1 ? 50 : Math.Min(limit, 100);
            await using var connection = await source.OpenConnectionAsync(cancellationToken);
            await using var command = new NpgsqlCommand(
                """
                SELECT n.id, n.post_id, n.notification_type, n.read_at, n.created_at,
                       p.title, p.status,
                       (SELECT count(*) FROM authority_notifications unread
                         JOIN posts unread_post ON unread_post.id = unread.post_id
                         WHERE unread.authority_id = n.authority_id AND unread.read_at IS NULL
                           AND campussync_can_view_post(@authority, @role, unread_post.id))
                  FROM authority_notifications n
                  JOIN posts p ON p.id = n.post_id
                 WHERE n.authority_id = @authority
                   AND campussync_can_view_post(@authority, @role, p.id)
                   AND (@cursor_created IS NULL
                        OR (n.created_at, n.id) < (@cursor_created, @cursor_id))
                 ORDER BY n.created_at DESC, n.id DESC
                 LIMIT @limit
                """,
                connection);
            command.Parameters.AddWithValue("authority", user.Id);
            command.Parameters.AddWithValue("role", user.Role);
            command.Parameters.Add("cursor_created", NpgsqlDbType.TimestampTz).Value =
                (object?)after?.CreatedAt ?? DBNull.Value;
            command.Parameters.Add("cursor_id", NpgsqlDbType.Uuid).Value =
                (object?)after?.Id ?? DBNull.Value;
            command.Parameters.AddWithValue("limit", pageSize + 1);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            var notifications = new List<(object Item, DateTime CreatedAt, Guid Id)>();
            var unreadCount = 0;
            while (await reader.ReadAsync(cancellationToken))
            {
                unreadCount = reader.GetInt64(7) is var count ? checked((int)count) : 0;
                var id = reader.GetGuid(0);
                var createdAt = reader.GetDateTime(4);
                notifications.Add((new
                {
                    id,
                    postId = reader.GetGuid(1),
                    type = reader.GetString(2),
                    isRead = !reader.IsDBNull(3),
                    createdAt,
                    title = reader.GetString(5),
                    status = reader.GetString(6)
                }, createdAt, id));
            }
            var hasMore = notifications.Count > pageSize;
            if (hasMore) notifications.RemoveAt(pageSize);
            var nextCursor = hasMore
                ? CursorTokens.Encode(notifications[^1].CreatedAt, notifications[^1].Id)
                : null;
            return Results.Ok(new
            {
                unreadCount,
                notifications = notifications.Select(item => item.Item),
                nextCursor
            });
        });

        app.MapPut("/api/v1/authority/notifications/{notificationId:guid}/read", async (
            Guid notificationId,
            HttpContext context,
            NpgsqlDataSource source,
            CancellationToken cancellationToken) =>
        {
            var user = context.User();
            if (user is null) return Results.Unauthorized();
            if (user.Role is not ("authority" or "admin")) return ApiResults.Forbidden();
            await using var connection = await source.OpenConnectionAsync(cancellationToken);
            await using var command = new NpgsqlCommand(
                """
                UPDATE authority_notifications SET read_at = NOW()
                 WHERE id = @id AND authority_id = @authority AND read_at IS NULL
                """,
                connection);
            command.Parameters.AddWithValue("id", notificationId);
            command.Parameters.AddWithValue("authority", user.Id);
            await command.ExecuteNonQueryAsync(cancellationToken);
            return Results.NoContent();
        });

        app.MapGet("/api/v1/notifications", async (
            HttpContext context,
            NpgsqlDataSource source,
            CancellationToken cancellationToken,
            string? cursor = null,
            int limit = 50) =>
        {
            var user = context.User();
            if (user is null) return Results.Unauthorized();
            CreatedAtCursor? after;
            try
            {
                after = CursorTokens.Decode(cursor);
            }
            catch (FormatException)
            {
                return Results.BadRequest(new { error = "Notification cursor is invalid." });
            }
            var pageSize = limit < 1 ? 50 : Math.Min(limit, 100);
            await using var connection = await source.OpenConnectionAsync(cancellationToken);
            await using var command = new NpgsqlCommand(
                """
                SELECT id, post_id, notification_type, body, read_at, created_at,
                       (SELECT count(*) FROM user_notifications unread
                         WHERE unread.account_id = @account AND unread.read_at IS NULL)
                  FROM user_notifications
                 WHERE account_id = @account
                   AND (@cursor_created IS NULL
                        OR (created_at, id) < (@cursor_created, @cursor_id))
                 ORDER BY created_at DESC, id DESC
                 LIMIT @limit
                """,
                connection);
            command.Parameters.AddWithValue("account", user.Id);
            command.Parameters.Add("cursor_created", NpgsqlDbType.TimestampTz).Value =
                (object?)after?.CreatedAt ?? DBNull.Value;
            command.Parameters.Add("cursor_id", NpgsqlDbType.Uuid).Value =
                (object?)after?.Id ?? DBNull.Value;
            command.Parameters.AddWithValue("limit", pageSize + 1);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            var notifications = new List<(object Item, DateTime CreatedAt, Guid Id)>();
            var unreadCount = 0;
            while (await reader.ReadAsync(cancellationToken))
            {
                unreadCount = checked((int)reader.GetInt64(6));
                var id = reader.GetGuid(0);
                var createdAt = reader.GetDateTime(5);
                notifications.Add((new
                {
                    id,
                    postId = reader.IsDBNull(1) ? (Guid?)null : reader.GetGuid(1),
                    type = reader.GetString(2),
                    body = reader.GetString(3),
                    isRead = !reader.IsDBNull(4),
                    createdAt
                }, createdAt, id));
            }
            var hasMore = notifications.Count > pageSize;
            if (hasMore) notifications.RemoveAt(pageSize);
            var nextCursor = hasMore
                ? CursorTokens.Encode(notifications[^1].CreatedAt, notifications[^1].Id)
                : null;
            return Results.Ok(new
            {
                unreadCount,
                notifications = notifications.Select(item => item.Item),
                nextCursor
            });
        });

        app.MapPut("/api/v1/notifications/{notificationId:guid}/read", async (
            Guid notificationId,
            HttpContext context,
            NpgsqlDataSource source,
            CancellationToken cancellationToken) =>
        {
            var user = context.User();
            if (user is null) return Results.Unauthorized();
            await using var connection = await source.OpenConnectionAsync(cancellationToken);
            await using var command = new NpgsqlCommand(
                "UPDATE user_notifications SET read_at = NOW() WHERE id = @id AND account_id = @account",
                connection);
            command.Parameters.AddWithValue("id", notificationId);
            command.Parameters.AddWithValue("account", user.Id);
            await command.ExecuteNonQueryAsync(cancellationToken);
            return Results.NoContent();
        });

        app.MapGet("/api/v1/hot-topics", async (
            HttpContext context,
            NpgsqlDataSource source,
            CancellationToken cancellationToken) =>
        {
            var user = context.User();
            await using var connection = await source.OpenConnectionAsync(cancellationToken);
            await using var command = new NpgsqlCommand(
                """
                SELECT p.id, p.author_display_name, p.department_name, p.title, p.body,
                       p.category, p.status, p.created_at, p.merged_group_id,
                       COALESCE(severity.total, 0) AS severity,
                       COALESCE(comments.total, 0) AS comments,
                       COALESCE(likes.total, 0) AS likes,
                       CASE WHEN @viewer IS NULL THEN FALSE
                            ELSE EXISTS (SELECT 1 FROM post_interactions i
                                          WHERE i.account_id = @viewer AND i.post_id = p.id
                                            AND i.interaction_type = 'like')
                       END AS liked,
                       CASE WHEN @viewer IS NULL THEN FALSE
                            ELSE EXISTS (SELECT 1 FROM post_interactions i
                                          WHERE i.account_id = @viewer AND i.post_id = p.id
                                            AND i.interaction_type = 'severity')
                       END AS severity_rated,
                       CASE WHEN @viewer IS NULL THEN FALSE
                            ELSE EXISTS (SELECT 1 FROM saved_posts sp
                                          WHERE sp.account_id = @viewer AND sp.post_id = p.id)
                       END AS saved,
                       (SELECT count(*)::int FROM post_reshares r
                         WHERE r.post_id = p.id) AS reshares,
                       CASE WHEN @viewer IS NULL THEN FALSE
                            ELSE EXISTS (SELECT 1 FROM post_reshares r
                                          WHERE r.account_id = @viewer AND r.post_id = p.id)
                       END AS reshared,
                       severity.total::double precision * 3
                           + recent_comments.total::double precision * 0.5
                           + affected.total::double precision * 2 AS hot_score,
                       affected.total AS affected_users,
                       recent_comments.total AS recent_comments,
                       category_trend.last_7_days,
                       category_trend.previous_28_days
                  FROM posts p
                  LEFT JOIN LATERAL (
                      SELECT count(*)::int AS total FROM post_interactions i
                       WHERE i.post_id = p.id AND i.interaction_type = 'severity'
                  ) severity ON TRUE
                  LEFT JOIN LATERAL (
                      SELECT count(*)::int AS total FROM post_comments c
                       WHERE c.post_id = p.id AND NOT c.is_hidden
                  ) comments ON TRUE
                  LEFT JOIN LATERAL (
                      SELECT count(*)::int AS total FROM post_interactions i
                       WHERE i.post_id = p.id AND i.interaction_type = 'like'
                  ) likes ON TRUE
                  LEFT JOIN LATERAL (
                      SELECT count(*)::int AS total
                        FROM post_comments c
                       WHERE c.post_id = p.id
                         AND NOT c.is_hidden
                         AND c.created_at >= NOW() - INTERVAL '7 days'
                  ) recent_comments ON TRUE
                  LEFT JOIN LATERAL (
                      SELECT GREATEST(count(DISTINCT member.author_id)::int, 1) AS total
                        FROM complaint_group_members gm
                        JOIN posts member ON member.id = gm.post_id
                       WHERE gm.group_id = p.merged_group_id
                  ) affected ON TRUE
                  LEFT JOIN LATERAL (
                      SELECT count(*) FILTER
                                 (WHERE issue.first_created_at >= NOW() - INTERVAL '7 days')::int
                                 AS last_7_days,
                             count(*) FILTER
                                 (WHERE issue.first_created_at < NOW() - INTERVAL '7 days')::int
                                 AS previous_28_days
                        FROM (
                            SELECT COALESCE(t.merged_group_id, t.id) AS issue_id,
                                   min(t.created_at) AS first_created_at
                              FROM posts t
                             WHERE t.post_type = 'complaint'
                               AND btrim(t.category) = btrim(p.category)
                               AND t.visibility = 'public'
                               AND NOT t.is_sensitive
                               AND NOT t.is_removed
                               AND NOT t.is_deleted_by_author
                             GROUP BY COALESCE(t.merged_group_id, t.id)
                            HAVING min(t.created_at) >= NOW() - INTERVAL '35 days'
                        ) issue
                  ) category_trend ON TRUE
                 WHERE p.post_type = 'complaint' AND p.visibility = 'public'
                   AND NOT p.is_sensitive
                   AND NOT p.is_removed
                   AND NOT p.is_deleted_by_author
                   AND p.status <> 'resolved'
                   AND (p.merged_group_id IS NULL OR EXISTS (
                       SELECT 1 FROM complaint_groups cg
                        WHERE cg.id = p.merged_group_id AND cg.canonical_post_id = p.id
                   ))
                   AND campussync_can_view_post(@viewer, @role, p.id)
                 ORDER BY hot_score DESC, p.created_at DESC
                 LIMIT 50
                """,
                connection);
            command.Parameters.Add("viewer", NpgsqlTypes.NpgsqlDbType.Uuid).Value =
                user?.Id is Guid viewerId ? viewerId : DBNull.Value;
            command.Parameters.AddWithValue("role", user?.Role ?? "");
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            var posts = new List<object>();
            while (await reader.ReadAsync(cancellationToken))
            {
                posts.Add(new
                {
                    id = reader.GetGuid(0),
                    type = "complaint",
                    author = reader.GetString(1),
                    authorRole = "student",
                    department = reader.GetString(2),
                    title = reader.GetString(3),
                    body = reader.GetString(4),
                    category = reader.GetString(5),
                    status = reader.GetString(6),
                    visibility = "public",
                    urgent = false,
                    sensitive = false,
                    isOfficial = false,
                    createdAt = reader.GetDateTime(7),
                    mergedGroupId = reader.IsDBNull(8) ? (Guid?)null : reader.GetGuid(8),
                    severity = reader.GetInt32(9),
                    comments = reader.GetInt32(10),
                    likes = reader.GetInt32(11),
                    liked = reader.GetBoolean(12),
                    severityRated = reader.GetBoolean(13),
                    saved = reader.GetBoolean(14),
                    reshares = reader.GetInt32(15),
                    reshared = reader.GetBoolean(16),
                    hotScore = reader.GetDouble(17),
                    affectedUsers = reader.GetInt32(18),
                    recentComments = reader.GetInt32(19),
                    categoryTrend7Days = reader.GetInt32(20),
                    categoryTrendPrevious28Days = reader.GetInt32(21),
                    categoryTrendWeeklyChange = Math.Round(
                        reader.GetInt32(20) - reader.GetInt32(21) / 4.0, 2),
                    rankingFormula = "severity × 3 + affected users × 2 + comments in last 7 days × 0.5",
                    mediaIds = Array.Empty<string>(),
                    mediaTypes = Array.Empty<string>(),
                    resolutionMediaIds = Array.Empty<string>(),
                    resolutionMediaTypes = Array.Empty<string>()
                });
            }
            return Results.Ok(posts);
        });

        app.MapGet("/api/v1/authority/executive-dashboard", async (
            HttpContext context,
            NpgsqlDataSource source,
            CancellationToken cancellationToken) =>
        {
            var user = context.User();
            if (user is null) return Results.Unauthorized();
            if (user.Role != "admin" && user.Role != "authority")
                return ApiResults.Forbidden();
            await using var connection = await source.OpenConnectionAsync(cancellationToken);
            await using var permissionCheck = new NpgsqlCommand(
                """
                SELECT EXISTS (
                    SELECT 1 FROM authority_permission_grants
                     WHERE account_id = @viewer AND permission_key = 'analytics.view_branch'
                       AND scope_type IN ('branch', 'global')
                )
                """,
                connection);
            permissionCheck.Parameters.AddWithValue("viewer", user.Id);
            if (user.Role != "admin" &&
                !(bool)(await permissionCheck.ExecuteScalarAsync(cancellationToken) ?? false))
                return ApiResults.Forbidden();
            await using var command = new NpgsqlCommand(
                """
                SELECT a.id, a.display_name, aa.department_name, aa.authority_level,
                       count(DISTINCT p.id) FILTER (WHERE p.status <> 'resolved')::int AS open,
                       count(DISTINCT p.id) FILTER (WHERE p.status = 'resolved')::int AS resolved,
                       avg(extract(epoch FROM (first_update.created_at - aa2.assigned_at)) / 3600)
                           FILTER (WHERE first_update.created_at IS NOT NULL)::numeric(8,2)
                           AS average_response_hours
                  FROM authority_accounts aa
                  JOIN accounts a ON a.id = aa.account_id
                  LEFT JOIN authority_assignments aa2 ON aa2.authority_id = a.id
                  LEFT JOIN posts p ON p.id = aa2.post_id AND p.post_type = 'complaint'
                   AND campussync_can_view_post(@viewer, @role, p.id)
                  LEFT JOIN LATERAL (
                      SELECT min(cu.created_at) AS created_at
                        FROM complaint_updates cu
                       WHERE cu.post_id = p.id AND NOT cu.is_internal
                         AND (cu.author_id = a.id OR EXISTS (
                             SELECT 1 FROM authority_team_memberships tm
                              WHERE tm.team_account_id = a.id
                                AND tm.member_account_id = cu.author_id
                         ))
                  ) first_update ON TRUE
                 WHERE (@role = 'admin' OR (
                     EXISTS (
                         SELECT 1 FROM authority_permission_grants g
                          WHERE g.account_id = @viewer
                            AND g.permission_key = 'analytics.view_branch'
                            AND (
                                g.scope_type = 'global'
                                OR (g.scope_type = 'branch' AND EXISTS (
                                    WITH RECURSIVE branch(account_id) AS (
                                        SELECT @viewer
                                        UNION
                                        SELECT child.account_id
                                          FROM authority_accounts child
                                          JOIN branch parent
                                            ON child.parent_account_id = parent.account_id
                                    )
                                    SELECT 1 FROM branch WHERE account_id = aa.account_id
                                ))
                            )
                     )
                 ))
                 GROUP BY a.id, a.display_name, aa.department_name, aa.authority_level
                 ORDER BY average_response_hours NULLS LAST, a.display_name
                """,
                connection);
            command.Parameters.AddWithValue("role", user.Role);
            command.Parameters.AddWithValue("viewer", user.Id);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            var rows = new List<object>();
            while (await reader.ReadAsync(cancellationToken))
            {
                rows.Add(new
                {
                    authorityId = reader.GetGuid(0),
                    name = reader.GetString(1),
                    department = reader.GetString(2),
                    authorityLevel = reader.GetInt32(3),
                    openComplaints = reader.GetInt32(4),
                    resolvedComplaints = reader.GetInt32(5),
                    averageResponseHours = reader.IsDBNull(6)
                        ? (decimal?)null
                        : reader.GetDecimal(6)
                });
            }
            return Results.Ok(rows);
        });

        app.MapGet("/api/v1/authority/analytics/trends", async (
            HttpContext context,
            NpgsqlDataSource source,
            CancellationToken cancellationToken) =>
        {
            var user = context.User();
            if (user is null) return Results.Unauthorized();
            if (user.Role is not ("admin" or "authority")) return ApiResults.Forbidden();

            await using var connection = await source.OpenConnectionAsync(cancellationToken);
            if (user.Role != "admin")
            {
                await using var permissionCheck = new NpgsqlCommand(
                    """
                    SELECT EXISTS (
                        SELECT 1 FROM authority_permission_grants
                         WHERE account_id = @viewer
                           AND permission_key = 'analytics.view_branch'
                           AND scope_type IN ('branch', 'global')
                    )
                    """,
                    connection);
                permissionCheck.Parameters.AddWithValue("viewer", user.Id);
                if (!(bool)(await permissionCheck.ExecuteScalarAsync(cancellationToken) ?? false))
                    return ApiResults.Forbidden();
            }

            await using var command = new NpgsqlCommand(
                """
                WITH eligible AS (
                    SELECT p.id, COALESCE(p.merged_group_id, p.id) AS issue_id,
                           NULLIF(btrim(p.category), '') AS category,
                           p.status, p.created_at, p.resolved_at
                      FROM posts p
                     WHERE p.post_type = 'complaint'
                       AND p.visibility = 'public'
                       AND NOT p.is_sensitive
                       AND NOT p.is_removed
                       AND NOT p.is_deleted_by_author
                       AND NULLIF(btrim(p.category), '') IS NOT NULL
                       AND campussync_can_view_post(@viewer, @role, p.id)
                       AND (@role = 'admin'
                            OR campussync_authority_grant_matches(
                                @viewer, 'complaint.view_branch', p.id
                            )
                            OR campussync_authority_grant_matches(
                                @viewer, 'complaint.view_department', p.id
                            ))
                ),
                issues AS (
                    SELECT issue_id,
                           (array_agg(category ORDER BY created_at ASC))[1] AS category,
                           min(created_at) AS first_created_at,
                           bool_or(status <> 'resolved') AS is_open,
                           max(resolved_at) AS resolved_at
                      FROM eligible
                     GROUP BY issue_id
                    HAVING min(created_at) >= NOW() - INTERVAL '35 days'
                )
                SELECT category,
                       count(*) FILTER
                           (WHERE first_created_at >= NOW() - INTERVAL '7 days')::int AS last_7_days,
                       count(*) FILTER
                           (WHERE first_created_at < NOW() - INTERVAL '7 days')::int AS previous_28_days,
                       count(*) FILTER (WHERE is_open)::int AS open_issues,
                       count(*) FILTER
                           (WHERE NOT is_open AND resolved_at IS NOT NULL)::int AS resolved_35_days,
                       avg(extract(epoch FROM (resolved_at - first_created_at)) / 3600)
                           FILTER (WHERE NOT is_open AND resolved_at IS NOT NULL AND resolved_at >= first_created_at)
                           AS average_resolution_hours,
                       count(*)::int AS sample_size
                  FROM issues
                 GROUP BY category
                HAVING count(*) >= 5
                 ORDER BY last_7_days DESC, category
                """,
                connection);
            command.Parameters.AddWithValue("viewer", user.Id);
            command.Parameters.AddWithValue("role", user.Role);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            var trends = new List<object>();
            while (await reader.ReadAsync(cancellationToken))
            {
                var current = reader.GetInt32(1);
                var previous = reader.GetInt32(2);
                var priorWeeklyAverage = previous / 4.0;
                trends.Add(new
                {
                    category = reader.GetString(0),
                    last7Days = current,
                    previous28Days = previous,
                    previousWeeklyAverage = Math.Round(priorWeeklyAverage, 2),
                    weeklyChange = Math.Round(current - priorWeeklyAverage, 2),
                    trend = priorWeeklyAverage == 0
                        ? current > 0 ? "new" : "steady"
                        : current > priorWeeklyAverage * 1.25 ? "rising"
                        : current < priorWeeklyAverage * 0.75 ? "falling" : "steady",
                    openIssues = reader.GetInt32(3),
                    resolvedLast35Days = reader.GetInt32(4),
                    averageResolutionHours = reader.IsDBNull(5) ? (double?)null :
                        Math.Round((double)reader.GetDecimal(5), 2),
                    sampleSize = reader.GetInt32(6),
                    windowDays = 35
                });
            }
            return Results.Ok(new
            {
                generatedAtUtc = DateTimeOffset.UtcNow,
                windowDays = 35,
                minimumCohortSize = 5,
                source = "public, non-sensitive complaints; duplicate groups counted once",
                trends
            });
        });

        app.MapGet("/api/v1/admin/complaint-reports/monthly", async (
            DateOnly? month,
            HttpContext context,
            NpgsqlDataSource source,
            CancellationToken cancellationToken) =>
        {
            if (context.User()?.Role != "admin") return ApiResults.Forbidden();
            var reportMonth = month ?? new DateOnly(DateTime.UtcNow.Year, DateTime.UtcNow.Month, 1);
            reportMonth = new DateOnly(reportMonth.Year, reportMonth.Month, 1);
            await using var connection = await source.OpenConnectionAsync(cancellationToken);
            await using var command = new NpgsqlCommand(
                """
                WITH month_posts AS (
                    SELECT * FROM posts
                     WHERE post_type = 'complaint'
                       AND created_at >= @month
                       AND created_at < (@month + INTERVAL '1 month')
                ),
                categories AS (
                    SELECT category, count(*)::int AS total
                      FROM month_posts GROUP BY category
                ),
                report AS (
                    SELECT count(*)::int AS complaint_count,
                           count(DISTINCT merged_group_id) FILTER
                               (WHERE merged_group_id IS NOT NULL)::int AS group_count
                      FROM month_posts
                )
                INSERT INTO monthly_complaint_reports (
                    report_month, generated_at, complaint_count, similar_group_count, summary
                )
                SELECT @month, NOW(), report.complaint_count, report.group_count,
                       jsonb_build_object(
                           'categories', COALESCE(
                               (SELECT jsonb_object_agg(category, total) FROM categories), '{}'::jsonb
                           ),
                           'statuses', (SELECT jsonb_object_agg(status, total)
                                          FROM (SELECT status, count(*)::int total
                                                  FROM month_posts GROUP BY status) s)
                       )
                  FROM report
                ON CONFLICT (report_month) DO UPDATE SET
                    generated_at = EXCLUDED.generated_at,
                    complaint_count = EXCLUDED.complaint_count,
                    similar_group_count = EXCLUDED.similar_group_count,
                    summary = EXCLUDED.summary
                RETURNING report_month, generated_at, complaint_count, similar_group_count, summary
                """,
                connection);
            command.Parameters.AddWithValue("month", reportMonth.ToDateTime(TimeOnly.MinValue));
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            await reader.ReadAsync(cancellationToken);
            return Results.Ok(new
            {
                month = reader.GetDateTime(0),
                generatedAt = reader.GetDateTime(1),
                complaintCount = reader.GetInt32(2),
                similarGroupCount = reader.GetInt32(3),
                summary = JsonDocument.Parse(reader.GetString(4)).RootElement
            });
        });

        app.MapPost("/api/v1/admin/accounts/{accountId:guid}/moderation", async (
            Guid accountId,
            AccountModerationRequest request,
            HttpContext context,
            NpgsqlDataSource source,
            CancellationToken cancellationToken) =>
        {
            var admin = context.User();
            if (admin?.Role != "admin") return ApiResults.Forbidden();
            if (admin.Id == accountId)
                return Results.BadRequest(new { error = "An administrator cannot moderate their own account." });
            if (string.IsNullOrWhiteSpace(request.Action))
                return Results.BadRequest(new { error = "An action is required." });
            var action = request.Action.Trim().ToLowerInvariant();
            if (action is not ("block" or "unblock" or "temporary_ban" or "clear_ban") ||
                (action == "temporary_ban" && (request.BanDays is null or < 1 or > 3650)))
            {
                return Results.BadRequest(new { error = "Choose a valid moderation action and ban duration." });
            }
            var sql = action switch
            {
                "block" => "UPDATE accounts SET is_blocked = TRUE WHERE id = @account",
                "unblock" => "UPDATE accounts SET is_blocked = FALSE WHERE id = @account",
                "temporary_ban" => "UPDATE accounts SET banned_until = NOW() + @duration WHERE id = @account",
                _ => "UPDATE accounts SET banned_until = NULL WHERE id = @account"
            };
            await using var connection = await source.OpenConnectionAsync(cancellationToken);
            await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
            await using var targetCheck = new NpgsqlCommand(
                "SELECT role FROM accounts WHERE id = @id",
                connection,
                transaction);
            targetCheck.Parameters.AddWithValue("id", accountId);
            var targetRole = await targetCheck.ExecuteScalarAsync(cancellationToken) as string;
            if (targetRole == "admin")
                return Results.BadRequest(new { error = "Administrator accounts cannot be moderated through this interface." });
            await using var update = new NpgsqlCommand(sql, connection, transaction);
            update.Parameters.AddWithValue("account", accountId);
            if (action == "temporary_ban")
                update.Parameters.AddWithValue("duration", TimeSpan.FromDays(request.BanDays!.Value));
            if (await update.ExecuteNonQueryAsync(cancellationToken) == 0)
                return Results.NotFound();

            var actionLog = action switch
            {
                "block" => "block_account",
                "unblock" => "unblock_account",
                "temporary_ban" => "temporary_ban",
                _ => "clear_temporary_ban"
            };
            await using var log = new NpgsqlCommand(
                """
                INSERT INTO moderation_actions (
                    id, admin_id, target_account_id, action, expires_at, notes
                )
                VALUES (
                    @id, @admin, @target, @action,
                    CASE WHEN @action = 'temporary_ban' THEN NOW() + @duration ELSE NULL END,
                    @notes
                )
                """,
                connection,
                transaction);
            log.Parameters.AddWithValue("id", Guid.NewGuid());
            log.Parameters.AddWithValue("admin", admin.Id);
            log.Parameters.AddWithValue("target", accountId);
            log.Parameters.AddWithValue("action", actionLog);
            log.Parameters.AddWithValue(
                "duration",
                action == "temporary_ban" ? TimeSpan.FromDays(request.BanDays!.Value) : TimeSpan.Zero);
            log.Parameters.AddWithValue("notes", (object?)request.Notes ?? DBNull.Value);
            await log.ExecuteNonQueryAsync(cancellationToken);
            if (action is "block" or "temporary_ban")
            {
                await using var revokeSessions = new NpgsqlCommand(
                    "DELETE FROM auth_sessions WHERE account_id = @target",
                    connection,
                    transaction);
                revokeSessions.Parameters.AddWithValue("target", accountId);
                await revokeSessions.ExecuteNonQueryAsync(cancellationToken);
            }
            await transaction.CommitAsync(cancellationToken);
            return Results.NoContent();
        });
    }
}
