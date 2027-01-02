using CampusSync.Api.Services;
using Npgsql;

namespace CampusSync.Api;

internal static class ComplaintGuidanceEndpoints
{
    public static void MapComplaintGuidanceEndpoints(this WebApplication app)
    {
        app.MapGet("/api/v1/me/complaint-quota", async (
            HttpContext context,
            NpgsqlDataSource source,
            CancellationToken cancellationToken) =>
        {
            var user = context.User();
            if (user is null) return Results.Unauthorized();
            if (user.Role != "student") return ApiResults.Forbidden();
            await using var connection = await source.OpenConnectionAsync(cancellationToken);
            await using var command = new NpgsqlCommand(
                """
                SELECT count(*)::int
                  FROM (
                      SELECT post_id
                        FROM complaint_quota_entries
                       WHERE account_id = @account
                         AND date_trunc('month', created_at) = date_trunc('month', NOW())
                      UNION ALL
                      SELECT p.id
                        FROM posts p
                       WHERE p.author_id = @account AND p.post_type = 'complaint'
                         AND NOT p.is_urgent AND NOT p.is_sensitive
                         AND date_trunc('month', p.created_at) = date_trunc('month', NOW())
                         AND NOT EXISTS (
                             SELECT 1 FROM complaint_quota_entries q WHERE q.post_id = p.id
                         )
                  ) submitted
                """,
                connection);
            command.Parameters.AddWithValue("account", user.Id);
            var used = (int)(await command.ExecuteScalarAsync(cancellationToken)
                ?? throw new InvalidOperationException("Could not read the complaint quota."));
            return Results.Ok(new
            {
                monthlyLimit = 5,
                used,
                remaining = Math.Max(0, 5 - used)
            });
        });

        app.MapGet("/api/v1/posts/{postId:guid}/history", async (
            Guid postId,
            HttpContext context,
            NpgsqlDataSource source,
            CancellationToken cancellationToken) =>
        {
            var user = context.User();
            if (user is null) return Results.Unauthorized();
            await using var connection = await source.OpenConnectionAsync(cancellationToken);
            await using var canView = new NpgsqlCommand(
                "SELECT campussync_can_view_post(@viewer, @role, @post)",
                connection);
            canView.Parameters.AddWithValue("viewer", user.Id);
            canView.Parameters.AddWithValue("role", user.Role);
            canView.Parameters.AddWithValue("post", postId);
            if (!(bool)(await canView.ExecuteScalarAsync(cancellationToken) ?? false))
                return Results.NotFound();
            await using var command = new NpgsqlCommand(
                """
                SELECT history.action, history.old_value, history.new_value,
                       history.note, history.actor, history.created_at
                  FROM (
                      SELECT h.action_type AS action, h.old_value, h.new_value, h.note,
                             COALESCE(a.display_name, 'System') AS actor, h.created_at
                        FROM complaint_action_history h
                        LEFT JOIN accounts a ON a.id = h.actor_id
                       WHERE h.post_id = @post
                      UNION ALL
                      SELECT 'assignment_changed', source.display_name,
                             target.display_name, h.reason, 'System', h.assigned_at
                        FROM complaint_assignment_history h
                        LEFT JOIN accounts source ON source.id = h.from_authority_id
                        LEFT JOIN accounts target ON target.id = h.to_authority_id
                       WHERE h.post_id = @post
                      UNION ALL
                      SELECT 'escalated', source.display_name,
                             target.display_name, e.reason, 'System', e.escalated_at
                        FROM complaint_escalations e
                        LEFT JOIN accounts source ON source.id = e.from_authority_id
                        LEFT JOIN accounts target ON target.id = e.to_authority_id
                       WHERE e.post_id = @post
                  ) history
                 ORDER BY history.created_at
                """,
                connection);
            command.Parameters.AddWithValue("post", postId);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            var history = new List<object>();
            while (await reader.ReadAsync(cancellationToken))
            {
                history.Add(new
                {
                    action = reader.GetString(0),
                    oldValue = reader.IsDBNull(1) ? null : reader.GetString(1),
                    newValue = reader.IsDBNull(2) ? null : reader.GetString(2),
                    note = reader.IsDBNull(3) ? null : reader.GetString(3),
                    actor = reader.GetString(4),
                    createdAt = reader.GetDateTime(5)
                });
            }
            return Results.Ok(history);
        });

        app.MapPost("/api/v1/complaints/recommendations", async (
            ComplaintRecommendationRequest request,
            HttpContext context,
            NpgsqlDataSource source,
            ComplaintCategoryModelService categoryModel,
            CancellationToken cancellationToken) =>
        {
            var user = context.User();
            if (user is null) return Results.Unauthorized();
            if (request.Title is null || request.Body is null)
                return Results.BadRequest(new { error = "Enter a title and description." });
            var title = request.Title.Trim();
            var body = request.Body.Trim();
            if (title.Length < 3 || body.Length < 10 || title.Length > 500 || body.Length > 10000)
                return Results.BadRequest(new { error = "Enter a title and at least 10 characters of description." });

            var suggestion = ComplaintRecommendationService.Recommend(
                title,
                body,
                categoryModel.Predict(title, body));
            await using var connection = await source.OpenConnectionAsync(cancellationToken);
            await using var command = new NpgsqlCommand(
                """
                SELECT p.id, p.title, p.category, p.status, p.body
                  FROM posts p
                 WHERE p.post_type = 'complaint'
                   AND p.status <> 'resolved'
                   AND p.visibility = 'public'
                   AND NOT p.is_sensitive
                   AND NOT p.is_removed
                   AND NOT p.is_deleted_by_author
                   AND campussync_can_view_post(@viewer, @role, p.id)
                 ORDER BY p.created_at DESC
                 LIMIT 100
                """,
                connection);
            command.Parameters.AddWithValue("viewer", user.Id);
            command.Parameters.AddWithValue("role", user.Role);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            var visibleCandidates = new List<(Guid Id, string Title, string Category, string Status, string Body)>();
            while (await reader.ReadAsync(cancellationToken))
            {
                visibleCandidates.Add((
                    reader.GetGuid(0),
                    reader.GetString(1),
                    reader.GetString(2),
                    reader.GetString(3),
                    reader.GetString(4)));
            }
            var similar = DuplicateCandidateService.Rank(
                $"{title} {body}", visibleCandidates);

            return Results.Ok(new
            {
                category = suggestion.Category,
                categoryConfidence = suggestion.CategoryConfidence,
                categoryReason = suggestion.CategoryReason,
                categorySource = suggestion.CategorySource,
                categoryModelVersion = suggestion.CategoryModelVersion,
                categoryEvidence = suggestion.CategoryEvidence,
                priority = suggestion.Priority,
                priorityReason = suggestion.PriorityReason,
                similarComplaints = similar.Select(item => new
                {
                    id = item.Id,
                    title = item.Title,
                    category = item.Category,
                    status = item.Status,
                    similarity = item.Similarity,
                    matchedTerms = item.MatchedTerms
                })
            });
        });

        app.MapPut("/api/v1/authority/complaints/{postId:guid}/priority", async (
            Guid postId,
            ComplaintPriorityRequest request,
            HttpContext context,
            NpgsqlDataSource source,
            CancellationToken cancellationToken) =>
        {
            var user = context.User();
            if (user is null) return Results.Unauthorized();
            if (user.Role is not ("authority" or "admin")) return ApiResults.Forbidden();
            if (string.IsNullOrWhiteSpace(request.Priority))
                return Results.BadRequest(new { error = "Choose a priority." });
            var priority = request.Priority.Trim().ToLowerInvariant();
            if (priority is not ("low" or "medium" or "high"))
                return Results.BadRequest(new { error = "Priority must be low, medium, or high." });

            await using var connection = await source.OpenConnectionAsync(cancellationToken);
            await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
            await using var update = new NpgsqlCommand(
                """
                UPDATE posts
                   SET priority = @priority, updated_at = NOW()
                 WHERE id = @post
                   AND post_type = 'complaint'
                   AND campussync_can_update_complaint(@actor, @role, id)
                RETURNING priority
                """,
                connection,
                transaction);
            update.Parameters.AddWithValue("priority", priority);
            update.Parameters.AddWithValue("post", postId);
            update.Parameters.AddWithValue("actor", user.Id);
            update.Parameters.AddWithValue("role", user.Role);
            if (await update.ExecuteScalarAsync(cancellationToken) is not string)
                return Results.NotFound();

            await using var history = new NpgsqlCommand(
                """
                INSERT INTO complaint_action_history (
                    id, post_id, actor_id, action_type, new_value
                )
                VALUES (@id, @post, @actor, 'priority_changed', @priority)
                """,
                connection,
                transaction);
            history.Parameters.AddWithValue("id", Guid.NewGuid());
            history.Parameters.AddWithValue("post", postId);
            history.Parameters.AddWithValue("actor", user.Id);
            history.Parameters.AddWithValue("priority", priority);
            await history.ExecuteNonQueryAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return Results.Ok(new { postId, priority });
        });

        app.MapPut("/api/v1/authority/complaints/{postId:guid}/category", async (
            Guid postId,
            ComplaintCategoryRequest request,
            HttpContext context,
            NpgsqlDataSource source,
            CancellationToken cancellationToken) =>
        {
            var user = context.User();
            if (user is null) return Results.Unauthorized();
            if (user.Role is not ("authority" or "admin")) return ApiResults.Forbidden();
            if (string.IsNullOrWhiteSpace(request.Category) ||
                request.Category.Trim().Length > 100)
            {
                return Results.BadRequest(new { error = "Choose a valid complaint category." });
            }
            var requestedCategory = request.Category.Trim();
            await using var connection = await source.OpenConnectionAsync(cancellationToken);
            await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
            await using var validCategory = new NpgsqlCommand(
                """
                SELECT COALESCE(
                    (
                        SELECT category
                          FROM unnest(@base_categories::text[]) AS categories(category)
                         WHERE lower(category) = lower(@requested_category)
                         LIMIT 1
                    ),
                    (
                        SELECT category
                          FROM complaint_routes
                         WHERE lower(category) = lower(@requested_category) AND is_active
                         LIMIT 1
                    )
                )
                """,
                connection,
                transaction);
            validCategory.Parameters.AddWithValue("requested_category", requestedCategory);
            validCategory.Parameters.AddWithValue(
                "base_categories",
                PostEndpoints.BaseComplaintCategories
                    .ToArray());
            if (await validCategory.ExecuteScalarAsync(cancellationToken) is not string category)
                return Results.BadRequest(new { error = "Choose a listed complaint category." });

            await using var target = new NpgsqlCommand(
                """
                SELECT p.category, p.merged_group_id
                  FROM posts p
                 WHERE p.id = @post AND p.post_type = 'complaint'
                   AND campussync_can_update_complaint(@actor, @role, p.id)
                 FOR UPDATE
                """,
                connection,
                transaction);
            target.Parameters.AddWithValue("post", postId);
            target.Parameters.AddWithValue("actor", user.Id);
            target.Parameters.AddWithValue("role", user.Role);
            await using var reader = await target.ExecuteReaderAsync(cancellationToken);
            if (!await reader.ReadAsync(cancellationToken)) return Results.NotFound();
            var oldCategory = reader.GetString(0);
            var groupId = reader.IsDBNull(1) ? (Guid?)null : reader.GetGuid(1);
            await reader.CloseAsync();
            if (string.Equals(oldCategory, category, StringComparison.OrdinalIgnoreCase))
                return Results.Ok(new { postId, category });

            await using var history = new NpgsqlCommand(
                """
                INSERT INTO complaint_action_history (
                    id, post_id, actor_id, action_type, old_value, new_value, note
                )
                SELECT gen_random_uuid(), p.id, @actor, 'category_changed',
                       p.category, @category, 'Authority corrected the complaint category.'
                  FROM posts p
                 WHERE p.id = @post
                    OR (@group IS NOT NULL AND p.merged_group_id = @group)
                """,
                connection,
                transaction);
            history.Parameters.AddWithValue("actor", user.Id);
            history.Parameters.AddWithValue("category", category);
            history.Parameters.AddWithValue("post", postId);
            history.Parameters.Add("group", NpgsqlTypes.NpgsqlDbType.Uuid).Value =
                groupId is Guid historyGroup ? historyGroup : DBNull.Value;
            await history.ExecuteNonQueryAsync(cancellationToken);

            await using var update = new NpgsqlCommand(
                """
                UPDATE posts
                   SET category = @category, updated_at = NOW()
                 WHERE id = @post
                    OR (@group IS NOT NULL AND merged_group_id = @group)
                """,
                connection,
                transaction);
            update.Parameters.AddWithValue("category", category);
            update.Parameters.AddWithValue("post", postId);
            update.Parameters.Add("group", NpgsqlTypes.NpgsqlDbType.Uuid).Value =
                groupId is Guid currentGroup ? currentGroup : DBNull.Value;
            await update.ExecuteNonQueryAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return Results.Ok(new { postId, category });
        });
    }
}
