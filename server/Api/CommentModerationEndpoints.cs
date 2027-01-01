using Npgsql;

namespace CampusSync.Api;

internal static class CommentModerationEndpoints
{
    public static void MapCommentModerationEndpoints(this WebApplication app)
    {
        app.MapGet("/api/v1/admin/comment-reports", async (
            string? status,
            HttpContext context,
            NpgsqlDataSource source,
            CancellationToken cancellationToken) =>
        {
            if (context.User()?.Role != "admin") return ApiResults.Forbidden();
            await using var connection = await source.OpenConnectionAsync(cancellationToken);
            await using var command = new NpgsqlCommand(
                """
                SELECT r.id, r.reason, r.status, r.admin_notes, r.created_at,
                       c.id, c.body, c.author_id, target.display_name,
                       p.id, p.title, reporter.id, reporter.display_name
                  FROM comment_reports r
                  JOIN post_comments c ON c.id = r.comment_id
                  JOIN posts p ON p.id = c.post_id
                  JOIN accounts reporter ON reporter.id = r.reporter_id
                  LEFT JOIN accounts target ON target.id = c.author_id
                 WHERE (@status IS NULL OR r.status = @status)
                 ORDER BY r.created_at DESC
                 LIMIT 500
                """,
                connection);
            command.Parameters.AddWithValue(
                "status",
                (object?)Normalize(status) ?? DBNull.Value);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            var reports = new List<object>();
            while (await reader.ReadAsync(cancellationToken))
            {
                reports.Add(new
                {
                    id = reader.GetGuid(0),
                    reportType = "comment",
                    reason = reader.GetString(1),
                    status = reader.GetString(2),
                    adminNotes = reader.IsDBNull(3) ? null : reader.GetString(3),
                    createdAt = reader.GetDateTime(4),
                    comment = new
                    {
                        id = reader.GetGuid(5),
                        body = reader.GetString(6),
                        authorId = reader.IsDBNull(7) ? (Guid?)null : reader.GetGuid(7),
                        author = reader.IsDBNull(8) ? "[deleted]" : reader.GetString(8)
                    },
                    post = new { id = reader.GetGuid(9), title = reader.GetString(10) },
                    reporter = new
                    {
                        id = reader.GetGuid(11),
                        displayName = reader.GetString(12)
                    }
                });
            }
            return Results.Ok(reports);
        });

        app.MapPost("/api/v1/admin/comment-reports/{reportId:guid}/review", async (
            Guid reportId,
            ReportReviewRequest request,
            HttpContext context,
            NpgsqlDataSource source,
            CancellationToken cancellationToken) =>
        {
            var admin = context.User();
            if (admin?.Role != "admin") return ApiResults.Forbidden();
            var action = request.Action?.Trim().ToLowerInvariant();
            if (action is not ("dismiss" or "hide_comment"))
                return Results.BadRequest(new { error = "Choose dismiss or hide_comment." });

            await using var connection = await source.OpenConnectionAsync(cancellationToken);
            await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
            await using var target = new NpgsqlCommand(
                """
                SELECT r.comment_id, c.post_id, c.author_id
                  FROM comment_reports r
                  JOIN post_comments c ON c.id = r.comment_id
                 WHERE r.id = @report AND r.status = 'pending'
                 FOR UPDATE OF r, c
                """,
                connection,
                transaction);
            target.Parameters.AddWithValue("report", reportId);
            await using var reader = await target.ExecuteReaderAsync(cancellationToken);
            if (!await reader.ReadAsync(cancellationToken)) return Results.NotFound();
            var commentId = reader.GetGuid(0);
            var postId = reader.GetGuid(1);
            var authorId = reader.IsDBNull(2) ? (Guid?)null : reader.GetGuid(2);
            await reader.CloseAsync();

            if (action == "hide_comment")
            {
                await using var hide = new NpgsqlCommand(
                    "UPDATE post_comments SET is_hidden = TRUE WHERE id = @comment",
                    connection,
                    transaction);
                hide.Parameters.AddWithValue("comment", commentId);
                await hide.ExecuteNonQueryAsync(cancellationToken);
            }
            await using var report = new NpgsqlCommand(
                """
                UPDATE comment_reports
                   SET status = @status, admin_notes = @notes, reviewed_at = NOW()
                 WHERE id = @report
                """,
                connection,
                transaction);
            report.Parameters.AddWithValue(
                "status",
                action == "dismiss" ? "dismissed" : "actioned");
            report.Parameters.AddWithValue("notes", (object?)request.Notes ?? DBNull.Value);
            report.Parameters.AddWithValue("report", reportId);
            await report.ExecuteNonQueryAsync(cancellationToken);

            await using var log = new NpgsqlCommand(
                """
                INSERT INTO moderation_actions (
                    id, admin_id, target_account_id, post_id, comment_id, action, notes
                )
                VALUES (@id, @admin, @target, @post, @comment, @action, @notes)
                """,
                connection,
                transaction);
            log.Parameters.AddWithValue("id", Guid.NewGuid());
            log.Parameters.AddWithValue("admin", admin.Id);
            log.Parameters.AddWithValue("target", (object?)authorId ?? DBNull.Value);
            log.Parameters.AddWithValue("post", postId);
            log.Parameters.AddWithValue("comment", commentId);
            log.Parameters.AddWithValue(
                "action",
                action == "dismiss" ? "dismiss_comment_report" : "hide_comment");
            log.Parameters.AddWithValue("notes", (object?)request.Notes ?? DBNull.Value);
            await log.ExecuteNonQueryAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return Results.NoContent();
        });
    }

    private static string? Normalize(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim().ToLowerInvariant();
}
