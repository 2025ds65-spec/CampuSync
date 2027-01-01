using System.Text.Json;
using Npgsql;
using NpgsqlTypes;

namespace CampusSync.Api;

internal static class EventEndpoints
{
    public static void MapEventEndpoints(this WebApplication app)
    {
        app.MapGet("/api/v1/events/{postId:guid}/revisions", async (
            Guid postId,
            HttpContext context,
            NpgsqlDataSource source,
            CancellationToken cancellationToken) =>
        {
            await using var connection = await source.OpenConnectionAsync(cancellationToken);
            var viewer = context.User();
            await using var allowed = new NpgsqlCommand(
                """
                SELECT EXISTS (
                    SELECT 1 FROM posts p JOIN event_submissions es ON es.post_id = p.id
                     WHERE p.id = @post AND es.approval_status = 'approved'
                       AND campussync_can_view_post(@viewer, @role, p.id)
                ) OR EXISTS (
                    SELECT 1 FROM posts p WHERE p.id = @post
                      AND (@role = 'admin' OR campussync_society_can(
                          @viewer, p.author_id, 'event.manage'))
                )
                """, connection);
            allowed.Parameters.AddWithValue("post", postId);
            allowed.Parameters.Add("viewer", NpgsqlTypes.NpgsqlDbType.Uuid).Value =
                viewer?.Id is Guid viewerId ? viewerId : DBNull.Value;
            allowed.Parameters.AddWithValue("role", viewer?.Role ?? "");
            if (!(bool)(await allowed.ExecuteScalarAsync(cancellationToken) ?? false))
                return Results.NotFound();
            await using var command = new NpgsqlCommand(
                """
                SELECT revision.version, revision.change_summary, revision.created_at,
                       COALESCE(actor.display_name, 'CampusSync')
                  FROM event_revisions revision
                  LEFT JOIN accounts actor ON actor.id = revision.changed_by
                 WHERE revision.post_id = @post
                 ORDER BY revision.version DESC
                """, connection);
            command.Parameters.AddWithValue("post", postId);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            var revisions = new List<object>();
            while (await reader.ReadAsync(cancellationToken))
                revisions.Add(new
                {
                    version = reader.GetInt32(0),
                    summary = reader.GetString(1),
                    createdAt = reader.GetDateTime(2),
                    changedBy = reader.GetString(3)
                });
            return Results.Ok(revisions);
        });

        app.MapPut("/api/v1/events/{postId:guid}/follow", async (
            Guid postId,
            EventSubscriptionRequest request,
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
                INSERT INTO event_subscriptions (
                    post_id, account_id, notify_changes, reminders_enabled
                )
                SELECT p.id, @account, @notify, @reminders
                  FROM posts p
                  JOIN event_submissions submission ON submission.post_id = p.id
                  JOIN event_details event ON event.post_id = p.id
                 WHERE p.id = @post AND p.post_type = 'event'
                   AND submission.approval_status = 'approved'
                   AND event.event_status <> 'cancelled' AND event.ends_at > NOW()
                ON CONFLICT (post_id, account_id) DO UPDATE
                    SET notify_changes = EXCLUDED.notify_changes,
                        reminders_enabled = EXCLUDED.reminders_enabled,
                        updated_at = NOW()
                """, connection);
            command.Parameters.AddWithValue("post", postId);
            command.Parameters.AddWithValue("account", user.Id);
            command.Parameters.AddWithValue("notify", request.NotifyChanges);
            command.Parameters.AddWithValue("reminders", request.RemindersEnabled);
            if (await command.ExecuteNonQueryAsync(cancellationToken) == 0)
                return Results.Conflict(new { error = "This event is not available to follow." });
            return Results.NoContent();
        });

        app.MapDelete("/api/v1/events/{postId:guid}/follow", async (
            Guid postId,
            HttpContext context,
            NpgsqlDataSource source,
            CancellationToken cancellationToken) =>
        {
            var user = context.User();
            if (user is null) return Results.Unauthorized();
            if (user.Role != "student") return ApiResults.Forbidden();
            await using var connection = await source.OpenConnectionAsync(cancellationToken);
            await using var command = new NpgsqlCommand(
                "DELETE FROM event_subscriptions WHERE post_id = @post AND account_id = @account",
                connection);
            command.Parameters.AddWithValue("post", postId);
            command.Parameters.AddWithValue("account", user.Id);
            await command.ExecuteNonQueryAsync(cancellationToken);
            return Results.NoContent();
        });

        app.MapPut("/api/v1/events/{postId:guid}/rsvp", async (
            Guid postId,
            EventRsvpRequest request,
            HttpContext context,
            NpgsqlDataSource source,
            CancellationToken cancellationToken) =>
        {
            var user = context.User();
            if (user is null) return Results.Unauthorized();
            if (user.Role != "student") return ApiResults.Forbidden();
            if (string.IsNullOrWhiteSpace(request.Response))
                return Results.BadRequest(new { error = "Choose interested or going." });
            var response = request.Response.Trim().ToLowerInvariant();
            if (response is not ("interested" or "going"))
                return Results.BadRequest(new { error = "Choose interested or going." });

            await using var connection = await source.OpenConnectionAsync(cancellationToken);
            await using var command = new NpgsqlCommand(
                """
                INSERT INTO event_rsvps (post_id, account_id, response)
                SELECT p.id, @account, @response
                  FROM posts p
                  JOIN event_submissions es ON es.post_id = p.id
                  JOIN event_details ed ON ed.post_id = p.id
                 WHERE p.id = @post
                   AND es.approval_status = 'approved'
                   AND ed.event_status <> 'cancelled'
                   AND ed.ends_at > NOW()
                ON CONFLICT (post_id, account_id)
                DO UPDATE SET response = EXCLUDED.response, updated_at = NOW()
                """,
                connection);
            command.Parameters.AddWithValue("post", postId);
            command.Parameters.AddWithValue("account", user.Id);
            command.Parameters.AddWithValue("response", response);
            if (await command.ExecuteNonQueryAsync(cancellationToken) == 0)
                return Results.Conflict(new { error = "This event is unavailable for RSVP." });
            return Results.Ok(new { response });
        });

        app.MapDelete("/api/v1/events/{postId:guid}/rsvp", async (
            Guid postId,
            HttpContext context,
            NpgsqlDataSource source,
            CancellationToken cancellationToken) =>
        {
            var user = context.User();
            if (user is null) return Results.Unauthorized();
            if (user.Role != "student") return ApiResults.Forbidden();
            await using var connection = await source.OpenConnectionAsync(cancellationToken);
            await using var command = new NpgsqlCommand(
                "DELETE FROM event_rsvps WHERE post_id = @post AND account_id = @account",
                connection);
            command.Parameters.AddWithValue("post", postId);
            command.Parameters.AddWithValue("account", user.Id);
            await command.ExecuteNonQueryAsync(cancellationToken);
            return Results.NoContent();
        });

        app.MapPut("/api/v1/events/{postId:guid}", async (
            Guid postId,
            EventUpdateRequest request,
            HttpContext context,
            NpgsqlDataSource source,
            CancellationToken cancellationToken) =>
        {
            var user = context.User();
            if (user is null) return Results.Unauthorized();
            if (string.IsNullOrWhiteSpace(request.Title) ||
                request.Title.Trim().Length > 500 ||
                string.IsNullOrWhiteSpace(request.Body) ||
                request.Body.Trim().Length > 10000 ||
                string.IsNullOrWhiteSpace(request.Venue) ||
                request.Venue.Trim().Length > 300 ||
                string.IsNullOrWhiteSpace(request.Category) ||
                request.Category.Trim().Length > 100 ||
                request.StartsAt <= DateTimeOffset.UtcNow ||
                request.EndsAt <= request.StartsAt ||
                request.TimezoneId?.Length > 100 ||
                request.LocationMode is not null && request.LocationMode is not ("in_person" or "online" or "hybrid") ||
                request.Capacity is <= 0 ||
                (request.CostLabel?.Length ?? 0) > 100 ||
                (request.AccessibilityNotes?.Length ?? 0) > 2000 ||
                (request.RegistrationUrl is not null &&
                    (!Uri.TryCreate(request.RegistrationUrl, UriKind.Absolute, out var registrationUri) ||
                     registrationUri.Scheme is not ("http" or "https"))))
            {
                return Results.BadRequest(new
                {
                    error = "Enter a venue and category, and choose a future event time range."
                });
            }

            await using var connection = await source.OpenConnectionAsync(cancellationToken);
            await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
            EventSnapshot? previous;
            await using (var current = new NpgsqlCommand(
                """
                SELECT p.title, p.body, ed.venue, ed.starts_at, ed.ends_at, ed.category,
                       ed.timezone_id, ed.location_mode, ed.registration_url,
                       ed.capacity, ed.cost_label, ed.accessibility_notes, ed.event_status
                  FROM event_details ed JOIN posts p ON p.id = ed.post_id
                 WHERE ed.post_id = @post AND ed.event_status <> 'cancelled'
                   AND (@role = 'admin' OR campussync_society_can(
                       @actor, p.author_id, 'event.manage'))
                 FOR UPDATE OF p, ed
                """, connection, transaction))
            {
                current.Parameters.AddWithValue("post", postId);
                current.Parameters.AddWithValue("actor", user.Id);
                current.Parameters.AddWithValue("role", user.Role);
                await using var reader = await current.ExecuteReaderAsync(cancellationToken);
                if (!await reader.ReadAsync(cancellationToken)) return Results.NotFound();
                previous = new EventSnapshot(
                    reader.GetString(0), reader.GetString(1), reader.GetString(2),
                    reader.GetDateTime(3), reader.GetDateTime(4), reader.GetString(5),
                    reader.GetString(6), reader.GetString(7),
                    reader.IsDBNull(8) ? null : reader.GetString(8),
                    reader.IsDBNull(9) ? null : reader.GetInt32(9), reader.GetString(10),
                    reader.GetString(11), reader.GetString(12));
            }

            var next = new EventSnapshot(
                request.Title.Trim(), request.Body.Trim(), request.Venue.Trim(),
                request.StartsAt.UtcDateTime, request.EndsAt.UtcDateTime,
                request.Category.Trim(), request.TimezoneId?.Trim() ?? previous.TimezoneId,
                request.LocationMode?.Trim() ?? previous.LocationMode,
                request.RegistrationUrl?.Trim(), request.Capacity,
                request.CostLabel?.Trim() ?? previous.CostLabel,
                request.AccessibilityNotes?.Trim() ?? previous.AccessibilityNotes,
                previous.EventStatus);
            var changed = new List<string>();
            if (previous.Title != next.Title) changed.Add("title");
            if (previous.Body != next.Body) changed.Add("description");
            if (previous.Venue != next.Venue) changed.Add("venue");
            if (previous.StartsAt != next.StartsAt || previous.EndsAt != next.EndsAt) changed.Add("date or time");
            if (previous.Category != next.Category) changed.Add("category");
            if (previous.TimezoneId != next.TimezoneId) changed.Add("time zone");
            if (previous.LocationMode != next.LocationMode) changed.Add("event format");
            if (previous.RegistrationUrl != next.RegistrationUrl) changed.Add("registration link");
            if (previous.Capacity != next.Capacity) changed.Add("capacity");
            if (previous.CostLabel != next.CostLabel) changed.Add("cost");
            if (previous.AccessibilityNotes != next.AccessibilityNotes) changed.Add("accessibility details");
            if (changed.Count == 0)
                return Results.Ok(new { changed = false, eventStatus = previous.EventStatus });
            var summary = string.IsNullOrWhiteSpace(request.ChangeNote)
                ? $"Updated {string.Join(", ", changed)}."
                : request.ChangeNote.Trim();
            if (summary.Length > 500)
                return Results.BadRequest(new { error = "Change summary must be 500 characters or fewer." });
            var rescheduled = previous.StartsAt != next.StartsAt || previous.EndsAt != next.EndsAt ||
                              previous.Venue != next.Venue || previous.LocationMode != next.LocationMode;

            string eventStatus;
            await using (var update = new NpgsqlCommand(
                """
                UPDATE event_details SET venue = @venue, starts_at = @starts_at,
                    ends_at = @ends_at, category = @category, timezone_id = @timezone,
                    location_mode = @location_mode, registration_url = @registration,
                    capacity = @capacity, cost_label = @cost,
                    accessibility_notes = @accessibility,
                    event_status = CASE WHEN @rescheduled THEN 'rescheduled' ELSE event_status END,
                    updated_at = NOW()
                 WHERE post_id = @post
                RETURNING event_status
                """, connection, transaction))
            {
                update.Parameters.AddWithValue("post", postId);
                update.Parameters.AddWithValue("venue", next.Venue);
                update.Parameters.AddWithValue("starts_at", next.StartsAt);
                update.Parameters.AddWithValue("ends_at", next.EndsAt);
                update.Parameters.AddWithValue("category", next.Category);
                update.Parameters.AddWithValue("timezone", next.TimezoneId);
                update.Parameters.AddWithValue("location_mode", next.LocationMode);
                update.Parameters.AddWithValue("registration", (object?)next.RegistrationUrl ?? DBNull.Value);
                update.Parameters.AddWithValue("capacity", (object?)next.Capacity ?? DBNull.Value);
                update.Parameters.AddWithValue("cost", next.CostLabel);
                update.Parameters.AddWithValue("accessibility", next.AccessibilityNotes);
                update.Parameters.AddWithValue("rescheduled", rescheduled);
                eventStatus = (string)(await update.ExecuteScalarAsync(cancellationToken)
                    ?? throw new InvalidOperationException("Event update did not return a status."));
            }

            await using var updatePost = new NpgsqlCommand(
                """
                UPDATE posts
                   SET title = @title, body = @body, category = @category, updated_at = NOW()
                 WHERE id = @post
                """,
                connection,
                transaction);
            updatePost.Parameters.AddWithValue("post", postId);
            updatePost.Parameters.AddWithValue("title", next.Title);
            updatePost.Parameters.AddWithValue("body", next.Body);
            updatePost.Parameters.AddWithValue("category", next.Category);
            await updatePost.ExecuteNonQueryAsync(cancellationToken);

            var nextVersion = 1;
            await using (var version = new NpgsqlCommand(
                "SELECT COALESCE(max(version), 0) + 1 FROM event_revisions WHERE post_id = @post",
                connection, transaction))
            {
                version.Parameters.AddWithValue("post", postId);
                nextVersion = (int)(await version.ExecuteScalarAsync(cancellationToken) ?? 1);
            }
            await using (var revision = new NpgsqlCommand(
                """
                INSERT INTO event_revisions (
                    id, post_id, version, changed_by, change_summary, previous_values, new_values
                ) VALUES (@id, @post, @version, @actor, @summary, @previous, @next)
                """, connection, transaction))
            {
                revision.Parameters.AddWithValue("id", Guid.NewGuid());
                revision.Parameters.AddWithValue("post", postId);
                revision.Parameters.AddWithValue("version", nextVersion);
                revision.Parameters.AddWithValue("actor", user.Id);
                revision.Parameters.AddWithValue("summary", summary);
                revision.Parameters.AddWithValue("previous", NpgsqlDbType.Jsonb, JsonSerializer.Serialize(previous));
                revision.Parameters.AddWithValue("next", NpgsqlDbType.Jsonb, JsonSerializer.Serialize(next));
                await revision.ExecuteNonQueryAsync(cancellationToken);
            }

            await using var clearReminders = new NpgsqlCommand(
                "DELETE FROM event_reminder_deliveries WHERE post_id = @post",
                connection,
                transaction);
            clearReminders.Parameters.AddWithValue("post", postId);
            await clearReminders.ExecuteNonQueryAsync(cancellationToken);

            var notificationText = rescheduled
                ? $"Event rescheduled: {summary}"
                : $"Event update: {summary}";
            await NotifyAttendeesAsync(connection, transaction, postId, notificationText, cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return Results.Ok(new { changed = true, eventStatus, summary, version = nextVersion });
        });

        app.MapPost("/api/v1/events/{postId:guid}/cancel", async (
            Guid postId,
            EventCancelRequest request,
            HttpContext context,
            NpgsqlDataSource source,
            CancellationToken cancellationToken) =>
        {
            var user = context.User();
            if (user is null) return Results.Unauthorized();
            var reason = request.Reason?.Trim();
            if (string.IsNullOrWhiteSpace(reason) || reason.Length is < 10 or > 1000)
                return Results.BadRequest(new { error = "Explain the cancellation reason in 10 to 1,000 characters." });
            await using var connection = await source.OpenConnectionAsync(cancellationToken);
            await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
            EventSnapshot previous;
            await using (var current = new NpgsqlCommand(
                """
                SELECT p.title, p.body, ed.venue, ed.starts_at, ed.ends_at, ed.category,
                       ed.timezone_id, ed.location_mode, ed.registration_url,
                       ed.capacity, ed.cost_label, ed.accessibility_notes, ed.event_status
                  FROM event_details ed JOIN posts p ON p.id = ed.post_id
                 WHERE ed.post_id = @post AND ed.event_status <> 'cancelled'
                   AND (@role = 'admin' OR campussync_society_can(
                       @actor, p.author_id, 'event.manage'))
                 FOR UPDATE OF p, ed
                """, connection, transaction))
            {
                current.Parameters.AddWithValue("post", postId);
                current.Parameters.AddWithValue("actor", user.Id);
                current.Parameters.AddWithValue("role", user.Role);
                await using var reader = await current.ExecuteReaderAsync(cancellationToken);
                if (!await reader.ReadAsync(cancellationToken)) return Results.NotFound();
                previous = new EventSnapshot(
                    reader.GetString(0), reader.GetString(1), reader.GetString(2),
                    reader.GetDateTime(3), reader.GetDateTime(4), reader.GetString(5),
                    reader.GetString(6), reader.GetString(7),
                    reader.IsDBNull(8) ? null : reader.GetString(8),
                    reader.IsDBNull(9) ? null : reader.GetInt32(9), reader.GetString(10),
                    reader.GetString(11), reader.GetString(12));
            }
            await using (var update = new NpgsqlCommand(
                "UPDATE event_details SET event_status = 'cancelled', updated_at = NOW() WHERE post_id = @post",
                connection, transaction))
            {
                update.Parameters.AddWithValue("post", postId);
                await update.ExecuteNonQueryAsync(cancellationToken);
            }
            var version = 1;
            await using (var versionCommand = new NpgsqlCommand(
                "SELECT COALESCE(max(version), 0) + 1 FROM event_revisions WHERE post_id = @post",
                connection, transaction))
            {
                versionCommand.Parameters.AddWithValue("post", postId);
                version = (int)(await versionCommand.ExecuteScalarAsync(cancellationToken) ?? 1);
            }
            await using (var revision = new NpgsqlCommand(
                """
                INSERT INTO event_revisions (
                    id, post_id, version, changed_by, change_summary, previous_values, new_values
                ) VALUES (@id, @post, @version, @actor, @summary, @previous, @next)
                """, connection, transaction))
            {
                revision.Parameters.AddWithValue("id", Guid.NewGuid());
                revision.Parameters.AddWithValue("post", postId);
                revision.Parameters.AddWithValue("version", version);
                revision.Parameters.AddWithValue("actor", user.Id);
                revision.Parameters.AddWithValue("summary", $"Event cancelled: {reason}");
                revision.Parameters.AddWithValue("previous", NpgsqlDbType.Jsonb, JsonSerializer.Serialize(previous));
                revision.Parameters.AddWithValue("next", NpgsqlDbType.Jsonb, JsonSerializer.Serialize(new
                {
                    previous.Title, previous.Body, previous.Venue, previous.StartsAt,
                    previous.EndsAt, previous.Category, eventStatus = "cancelled",
                    cancellationReason = reason
                }));
                await revision.ExecuteNonQueryAsync(cancellationToken);
            }

            await NotifyAttendeesAsync(connection, transaction, postId,
                $"This event has been cancelled. Reason: {reason}", cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return Results.Ok(new { eventStatus = "cancelled", reason });
        });
    }

    private sealed record EventSnapshot(
        string Title,
        string Body,
        string Venue,
        DateTime StartsAt,
        DateTime EndsAt,
        string Category,
        string TimezoneId,
        string LocationMode,
        string? RegistrationUrl,
        int? Capacity,
        string CostLabel,
        string AccessibilityNotes,
        string EventStatus);

    private static async Task NotifyAttendeesAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        Guid postId,
        string body,
        CancellationToken cancellationToken)
    {
        await using var notify = new NpgsqlCommand(
            """
            INSERT INTO user_notifications (
                id, account_id, post_id, notification_type, body
            )
            SELECT gen_random_uuid(), recipient.account_id, @post, 'event_update', @body
              FROM (
                  SELECT account_id FROM event_rsvps WHERE post_id = @post
                  UNION
                  SELECT account_id FROM event_subscriptions
                   WHERE post_id = @post AND notify_changes
              ) recipient
            """,
            connection,
            transaction);
        notify.Parameters.AddWithValue("post", postId);
        notify.Parameters.AddWithValue("body", body);
        await notify.ExecuteNonQueryAsync(cancellationToken);
    }
}
