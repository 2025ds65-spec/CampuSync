using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using CampusSync.Api.Services;
using Npgsql;
using NpgsqlTypes;

namespace CampusSync.Api;

internal static class PostEndpoints
{
    internal static readonly string[] BaseComplaintCategories =
    [
        "Academics",
        "Administration",
        "Campus Facilities",
        "Examinations",
        "Fees & Finance",
        "Food & Dining",
        "Health & Wellbeing",
        "Hostel & Accommodation",
        "IT & Wi-Fi",
        "Library",
        "Other",
        "Safety & Security",
        "Transport & Parking"
    ];

    public static void MapPostEndpoints(this WebApplication app)
    {
        app.MapPost("/api/v1/media", async (
            HttpContext context,
            NpgsqlDataSource source,
            IConfiguration configuration,
            CancellationToken cancellationToken) =>
        {
            var user = context.User();
            if (user is null) return Results.Unauthorized();
            var form = await context.Request.ReadFormAsync(cancellationToken);
            if (form.Files.Count != 1)
                return Results.BadRequest(new { error = "Upload exactly one image or video file." });
            var file = form.Files[0];
            if (file.Length is <= 0 or > 100 * 1024 * 1024)
                return Results.BadRequest(new { error = "Media files must be between 1 byte and 100 MB." });

            var fileName = Path.GetFileName(file.FileName);
            var extension = Path.GetExtension(fileName).ToLowerInvariant();
            var contentType = extension switch
            {
                ".jpg" or ".jpeg" => "image/jpeg",
                ".png" => "image/png",
                ".webp" => "image/webp",
                ".mp4" => "video/mp4",
                ".mov" => "video/quicktime",
                _ => null
            };
            if (contentType is null)
                return Results.BadRequest(new { error = "Supported media: JPG, PNG, WEBP, MP4, MOV." });

            var signature = new byte[12];
            await using (var stream = file.OpenReadStream())
            {
                var read = await stream.ReadAsync(signature, cancellationToken);
                if (!HasValidSignature(contentType, signature, read))
                    return Results.BadRequest(new { error = "The uploaded file content does not match its format." });
            }

            var id = Guid.NewGuid();
            var storageKey = id.ToString("N");
            var directory = configuration["Media:Path"]
                ?? Environment.GetEnvironmentVariable("CAMPUSSYNC_MEDIA_PATH")
                ?? Path.Combine(AppContext.BaseDirectory, "uploads");
            Directory.CreateDirectory(directory);
            var filePath = Path.Combine(directory, storageKey);
            var thumbnailPath = contentType.StartsWith("image/", StringComparison.Ordinal)
                ? filePath + ".thumb.webp"
                : null;
            var ownsOriginal = false;
            var ownsThumbnail = false;
            var stored = false;
            long storedLength;
            try
            {
                try
                {
                    await using (var output = new FileStream(
                        filePath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, useAsync: true))
                    {
                        ownsOriginal = true;
                        if (thumbnailPath is not null)
                        {
                            await using var thumbnail = new FileStream(
                                thumbnailPath,
                                FileMode.CreateNew,
                                FileAccess.Write,
                                FileShare.None,
                                81920,
                                useAsync: true);
                            ownsThumbnail = true;
                            await ImageMetadataSanitizer.ProcessAsync(
                                file.OpenReadStream,
                                output,
                                thumbnail,
                                contentType,
                                cancellationToken);
                        }
                        else
                        {
                            await using var input = file.OpenReadStream();
                            await input.CopyToAsync(output, cancellationToken);
                        }
                    }
                }
                catch (Exception error) when (
                    error is InvalidDataException)
                {
                    return Results.BadRequest(new { error = "The uploaded image is malformed or exceeds processing limits." });
                }

                storedLength = new FileInfo(filePath).Length;
                if (storedLength > 100 * 1024 * 1024)
                    return Results.BadRequest(new { error = "The processed image exceeds the 100 MB size limit." });

                await using var connection = await source.OpenConnectionAsync(cancellationToken);
                await using var command = new NpgsqlCommand(
                    """
                    INSERT INTO media_assets (id, owner_id, storage_key, content_type, byte_length)
                    VALUES (@id, @owner, @key, @type, @length)
                    """,
                    connection);
                command.Parameters.AddWithValue("id", id);
                command.Parameters.AddWithValue("owner", user.Id);
                command.Parameters.AddWithValue("key", storageKey);
                command.Parameters.AddWithValue("type", contentType);
                command.Parameters.AddWithValue("length", storedLength);
                await command.ExecuteNonQueryAsync(cancellationToken);
                stored = true;
            }
            finally
            {
                if (!stored)
                {
                    if (ownsOriginal && File.Exists(filePath))
                        File.Delete(filePath);
                    if (ownsThumbnail && thumbnailPath is not null && File.Exists(thumbnailPath))
                        File.Delete(thumbnailPath);
                }
            }

            return Results.Created($"/api/v1/media/{id}", new
            {
                id,
                contentType,
                length = storedLength,
                url = $"/api/v1/media/{id}",
                thumbnailUrl = thumbnailPath is null
                    ? null
                    : $"/api/v1/media/{id}?thumbnail=true"
            });
        }).WithMetadata(new RequestSizeLimitAttribute(105 * 1024 * 1024));

        app.MapGet("/api/v1/media/{mediaId:guid}", async (
            Guid mediaId,
            HttpContext context,
            NpgsqlDataSource source,
            IConfiguration configuration,
            CancellationToken cancellationToken,
            bool thumbnail = false) =>
        {
            var user = context.User();
            await using var connection = await source.OpenConnectionAsync(cancellationToken);
            await using var command = new NpgsqlCommand(
                """
                SELECT m.storage_key, m.content_type,
                       (m.owner_id = @user_id AND NOT EXISTS (
                           SELECT 1 FROM post_media pm WHERE pm.media_id = m.id
                       ))
                       OR EXISTS (
                           SELECT 1 FROM accounts a
                            WHERE a.is_verified AND a.avatar_url = '/api/v1/media/' || m.id::text
                       )
                       OR EXISTS (
                           SELECT 1 FROM post_media pm
                           JOIN posts p ON p.id = pm.post_id
                            WHERE pm.media_id = m.id
                              AND campussync_can_view_post_media(
                                  @user_id, @role, p.id, pm.media_id
                              )
                       ) AS can_view
                  FROM media_assets m WHERE m.id = @media_id
                """,
                connection);
            command.Parameters.Add("user_id", NpgsqlDbType.Uuid).Value =
                user?.Id is Guid accountId ? accountId : DBNull.Value;
            command.Parameters.AddWithValue("role", user?.Role ?? "");
            command.Parameters.AddWithValue("media_id", mediaId);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            if (!await reader.ReadAsync(cancellationToken)) return Results.NotFound();
            if (!reader.GetBoolean(2)) return Results.NotFound();
            var storageKey = reader.GetString(0);
            var contentType = reader.GetString(1);
            await reader.CloseAsync();

            var directory = configuration["Media:Path"]
                ?? Environment.GetEnvironmentVariable("CAMPUSSYNC_MEDIA_PATH")
                ?? Path.Combine(AppContext.BaseDirectory, "uploads");
            var filePath = Path.Combine(directory, storageKey);
            if (thumbnail && contentType.StartsWith("image/", StringComparison.Ordinal))
            {
                var thumbnailPath = filePath + ".thumb.webp";
                if (File.Exists(thumbnailPath))
                {
                    filePath = thumbnailPath;
                    contentType = "image/webp";
                }
            }
            if (!File.Exists(filePath)) return Results.NotFound();
            var stream = new FileStream(
                filePath, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, useAsync: true);
            return Results.File(
                stream,
                contentType,
                enableRangeProcessing: contentType.StartsWith("video/", StringComparison.Ordinal));
        });

        app.MapGet("/api/v1/posts", async (
            HttpContext context,
            NpgsqlDataSource source,
            string? type,
            string? category,
            string? q,
            string? status,
            Guid? authorId,
            CancellationToken cancellationToken,
            bool followingOnly = false,
            bool savedOnly = false,
            int limit = 50,
            int offset = 0,
            string? cursor = null,
            bool cursorMode = false,
            string? eventVenue = null,
            string? eventDepartment = null,
            DateTimeOffset? eventFrom = null,
            DateTimeOffset? eventTo = null) =>
        {
            var user = context.User();
            if (savedOnly && user is null) return Results.Unauthorized();
            if ((eventVenue is not null || eventDepartment is not null ||
                 eventFrom is not null || eventTo is not null) &&
                NormalizeFilter(type) != "event")
            {
                return Results.BadRequest(new { error = "Event filters require type=event." });
            }
            if (eventFrom is not null && eventTo is not null && eventTo <= eventFrom)
                return Results.BadRequest(new { error = "The event date range is invalid." });
            var pageSize = limit < 1 ? 50 : Math.Min(limit, 100);
            FeedCursor? afterCursor = null;
            if (cursorMode && !string.IsNullOrWhiteSpace(cursor))
            {
                try
                {
                    afterCursor = DecodeFeedCursor(cursor);
                }
                catch (Exception exception) when (
                    exception is FormatException or JsonException or InvalidDataException)
                {
                    return Results.BadRequest(new { error = "The feed cursor is invalid." });
                }
            }
            await using var connection = await source.OpenConnectionAsync(cancellationToken);
            const string sql = """
                SELECT p.id, p.author_id, p.author_display_name, p.department_name,
                       p.post_type, p.title, p.body, p.category, p.status, p.visibility,
                       p.is_urgent, p.is_sensitive, p.is_official, p.created_at, p.merged_group_id,
                       COALESCE(auth.role, 'student') AS author_role,
                       COALESCE(aa.authority_level, 0) AS authority_level,
                       p.likes_count AS likes,
                       p.comments_count AS comments,
                       p.severity_count AS severity,
                       COALESCE(media.post_media, ARRAY[]::text[]) AS media_ids,
                       COALESCE(media.resolution_media, ARRAY[]::text[]) AS resolution_media_ids,
                       CASE WHEN @user_id IS NULL THEN FALSE
                            ELSE EXISTS (SELECT 1 FROM follows f
                                         WHERE f.follower_id = @user_id AND f.followed_id = p.author_id)
                       END AS author_followed,
                       CASE WHEN @user_id IS NULL THEN FALSE
                            ELSE EXISTS (SELECT 1 FROM post_interactions i
                                         WHERE i.account_id = @user_id AND i.post_id = p.id
                                           AND i.interaction_type = 'like')
                       END AS liked,
                       CASE WHEN @user_id IS NULL THEN FALSE
                            ELSE EXISTS (SELECT 1 FROM post_interactions i
                                         WHERE i.account_id = @user_id AND i.post_id = p.id
                                           AND i.interaction_type = 'severity')
                       END AS severity_rated,
                       COALESCE(media.post_types, ARRAY[]::text[]) AS media_types,
                       COALESCE(media.resolution_types, ARRAY[]::text[]) AS resolution_types,
                       responsibility.authority_id AS responsible_authority_id,
                       CASE WHEN @user_id IS NULL THEN FALSE
                            ELSE EXISTS (SELECT 1 FROM saved_posts sp
                                         WHERE sp.account_id = @user_id AND sp.post_id = p.id)
                       END AS saved,
                       ordering.saved_at AS cursor_saved_at,
                       ordering.is_official AS cursor_is_official,
                       ordering.priority AS cursor_priority,
                       ordering.authority_level AS cursor_authority_level,
                       (SELECT count(*)::int FROM post_reshares r WHERE r.post_id = p.id) AS reshares,
                       CASE WHEN @user_id IS NULL THEN FALSE
                            ELSE EXISTS (SELECT 1 FROM post_reshares r
                                         WHERE r.account_id = @user_id AND r.post_id = p.id)
                       END AS reshared,
                       event.venue,
                       event.starts_at,
                       event.ends_at,
                       event.category AS event_category,
                       event.event_status,
                       (SELECT count(*)::int FROM event_rsvps er
                         WHERE er.post_id = p.id) AS attendee_count,
                       (SELECT er.response FROM event_rsvps er
                         WHERE er.post_id = p.id AND er.account_id = @user_id) AS rsvp_response,
                       p.priority,
                       p.resolved_at,
                       (SELECT count(*)::int FROM event_subscriptions subscriptions
                         WHERE subscriptions.post_id = p.id) AS event_followers,
                       CASE WHEN @user_id IS NULL THEN FALSE ELSE EXISTS (
                           SELECT 1 FROM event_subscriptions subscriptions
                            WHERE subscriptions.post_id = p.id
                              AND subscriptions.account_id = @user_id
                       ) END AS event_followed,
                       CASE WHEN @user_id IS NULL THEN FALSE ELSE (
                           p.author_id = @user_id
                           OR @user_role = 'admin'
                           OR (p.post_type = 'event' AND campussync_society_can(
                               @user_id, p.author_id, 'event.manage'))
                           OR (p.post_type = 'society_update' AND campussync_society_can(
                               @user_id, p.author_id, 'post.publish'))
                       ) END AS can_manage
                  FROM posts p
                  LEFT JOIN accounts auth ON auth.id = p.author_id
                  LEFT JOIN authority_accounts aa ON aa.account_id = auth.id
                  LEFT JOIN event_details event ON event.post_id = p.id
                  LEFT JOIN LATERAL (
                      SELECT
                        array_agg(pm.media_id::text ORDER BY pm.ordinal)
                            FILTER (WHERE pm.media_kind = 'post') AS post_media,
                        array_agg(pm.media_id::text ORDER BY pm.ordinal)
                            FILTER (WHERE pm.media_kind = 'resolution') AS resolution_media,
                        array_agg(ma.content_type ORDER BY pm.ordinal)
                            FILTER (WHERE pm.media_kind = 'post') AS post_types,
                        array_agg(ma.content_type ORDER BY pm.ordinal)
                            FILTER (WHERE pm.media_kind = 'resolution') AS resolution_types
                      FROM post_media pm
                      LEFT JOIN media_assets ma ON ma.id = pm.media_id
                     WHERE pm.post_id = p.id
                       AND campussync_can_view_post_media(
                           @user_id, @user_role, p.id, pm.media_id
                       )
                  ) media ON TRUE
                  LEFT JOIN LATERAL (
                      SELECT aa.authority_id
                        FROM authority_assignments aa
                       WHERE aa.post_id = p.id
                       LIMIT 1
                  ) responsibility ON TRUE
                  LEFT JOIN LATERAL (
                      SELECT sp.created_at
                        FROM saved_posts sp
                       WHERE sp.account_id = @user_id AND sp.post_id = p.id
                  ) saved_order ON TRUE
                  CROSS JOIN LATERAL (
                      SELECT
                        CASE WHEN @saved_only THEN
                            COALESCE(saved_order.created_at, TIMESTAMPTZ '0001-01-01 00:00:00+00')
                            ELSE TIMESTAMPTZ '0001-01-01 00:00:00+00'
                        END AS saved_at,
                        CASE WHEN @author_id IS NULL AND NOT @saved_only
                            THEN p.is_official ELSE FALSE
                        END AS is_official,
                        CASE WHEN @author_id IS NULL AND NOT @saved_only THEN
                            CASE
                              WHEN auth.role = 'admin' THEN 0
                              WHEN auth.role = 'authority' THEN 1
                              WHEN @user_id IS NOT NULL AND EXISTS (
                                  SELECT 1 FROM follows f
                                   WHERE f.follower_id = @user_id AND f.followed_id = p.author_id
                              ) THEN 2
                              WHEN p.post_type = 'complaint' AND p.department_name =
                                   (SELECT department_name FROM accounts WHERE id = @user_id) THEN 3
                              WHEN p.post_type = 'complaint' THEN 4
                              ELSE 5
                            END
                            ELSE 0
                        END AS priority,
                        CASE WHEN @author_id IS NULL AND NOT @saved_only
                                   AND auth.role = 'authority'
                            THEN COALESCE(aa.authority_level, -1) ELSE -1
                        END AS authority_level
                  ) ordering
                 WHERE campussync_can_view_post(@user_id, @user_role, p.id)
                    AND ((NOT p.is_removed AND NOT p.is_deleted_by_author) OR @user_role = 'admin')
                    AND (@type IS NULL OR p.post_type = @type)
                    AND (@category IS NULL OR lower(p.category) = lower(@category))
                    AND (@status IS NULL OR p.status = @status)
                    AND (@q IS NULL OR p.search_vector @@ plainto_tsquery('english', @q))
                    AND (@author_id IS NULL OR p.author_id = @author_id)
                    AND (NOT @following_only OR (@user_id IS NOT NULL AND EXISTS (
                        SELECT 1 FROM follows f
                         WHERE f.follower_id = @user_id AND f.followed_id = p.author_id
                    )))
                    AND (NOT @saved_only OR (@user_id IS NOT NULL AND EXISTS (
                        SELECT 1 FROM saved_posts sp
                         WHERE sp.account_id = @user_id AND sp.post_id = p.id
                    )))
                    AND (@event_venue IS NULL OR event.venue ILIKE '%' || @event_venue || '%')
                    AND (@event_department IS NULL OR p.department_name ILIKE '%' || @event_department || '%')
                    AND (@event_from IS NULL OR event.starts_at >= @event_from)
                    AND (@event_to IS NULL OR event.starts_at < @event_to)
                    AND (p.post_type <> 'event' OR event.starts_at IS NULL OR event.ends_at > NOW())
                    AND (
                        NOT @cursor_mode OR @cursor_post_id IS NULL
                        OR ordering.saved_at < @cursor_saved_at
                        OR (ordering.saved_at = @cursor_saved_at
                            AND ordering.is_official < @cursor_is_official)
                        OR (ordering.saved_at = @cursor_saved_at
                            AND ordering.is_official = @cursor_is_official
                            AND ordering.priority > @cursor_priority)
                        OR (ordering.saved_at = @cursor_saved_at
                            AND ordering.is_official = @cursor_is_official
                            AND ordering.priority = @cursor_priority
                            AND ordering.authority_level < @cursor_authority_level)
                        OR (ordering.saved_at = @cursor_saved_at
                            AND ordering.is_official = @cursor_is_official
                            AND ordering.priority = @cursor_priority
                            AND ordering.authority_level = @cursor_authority_level
                            AND p.created_at < @cursor_created_at)
                        OR (ordering.saved_at = @cursor_saved_at
                            AND ordering.is_official = @cursor_is_official
                            AND ordering.priority = @cursor_priority
                            AND ordering.authority_level = @cursor_authority_level
                            AND p.created_at = @cursor_created_at
                            AND p.id < @cursor_post_id)
                    )
                 ORDER BY ordering.saved_at DESC,
                    CASE WHEN @user_id IS NOT NULL AND EXISTS (
                        SELECT 1 FROM post_views pv
                         WHERE pv.post_id = p.id AND pv.account_id = @user_id
                    ) THEN 1 ELSE 0 END ASC,
                    ordering.is_official DESC,
                    ordering.priority,
                    ordering.authority_level DESC,
                    p.created_at DESC,
                    p.id DESC
                 LIMIT @limit OFFSET @offset
                """;
            await using var command = new NpgsqlCommand(sql, connection);
            command.Parameters.Add("user_id", NpgsqlDbType.Uuid).Value =
                user?.Id is Guid id ? id : DBNull.Value;
            command.Parameters.AddWithValue("user_role", user?.Role ?? "");
            command.Parameters.Add("type", NpgsqlDbType.Text).Value =
                (object?)NormalizeFilter(type) ?? DBNull.Value;
            command.Parameters.Add("category", NpgsqlDbType.Text).Value =
                (object?)category ?? DBNull.Value;
            command.Parameters.Add("status", NpgsqlDbType.Text).Value =
                (object?)NormalizeFilter(status) ?? DBNull.Value;
            command.Parameters.Add("q", NpgsqlDbType.Text).Value =
                (object?)NormalizeFilter(q) ?? DBNull.Value;
            command.Parameters.AddWithValue("following_only", followingOnly);
            command.Parameters.Add("author_id", NpgsqlDbType.Uuid).Value =
                authorId is Guid requestedAuthor ? requestedAuthor : DBNull.Value;
            command.Parameters.AddWithValue("saved_only", savedOnly);
            command.Parameters.Add("event_venue", NpgsqlDbType.Text).Value =
                (object?)NormalizeFilter(eventVenue) ?? DBNull.Value;
            command.Parameters.Add("event_department", NpgsqlDbType.Text).Value =
                (object?)NormalizeFilter(eventDepartment) ?? DBNull.Value;
            command.Parameters.Add("event_from", NpgsqlDbType.TimestampTz).Value =
                eventFrom is DateTimeOffset from ? from : DBNull.Value;
            command.Parameters.Add("event_to", NpgsqlDbType.TimestampTz).Value =
                eventTo is DateTimeOffset to ? to : DBNull.Value;
            command.Parameters.AddWithValue(
                "limit", pageSize + (cursorMode ? 1 : 0));
            command.Parameters.AddWithValue(
                "offset", cursorMode || offset < 0 ? 0 : Math.Min(offset, 100000));
            command.Parameters.AddWithValue("cursor_mode", cursorMode);
            command.Parameters.Add("cursor_saved_at", NpgsqlDbType.TimestampTz).Value =
                afterCursor is null ? DBNull.Value : afterCursor.SavedAt;
            command.Parameters.AddWithValue(
                "cursor_is_official",
                afterCursor?.IsOfficial ?? false);
            command.Parameters.AddWithValue(
                "cursor_priority",
                afterCursor?.Priority ?? 0);
            command.Parameters.AddWithValue(
                "cursor_authority_level",
                afterCursor?.AuthorityLevel ?? -1);
            command.Parameters.Add("cursor_created_at", NpgsqlDbType.TimestampTz).Value =
                afterCursor is null ? DBNull.Value : afterCursor.CreatedAt;
            command.Parameters.Add("cursor_post_id", NpgsqlDbType.Uuid).Value =
                afterCursor is null ? DBNull.Value : afterCursor.Id;

            var posts = new List<object>();
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            var hasMore = false;
            string? nextCursor = null;
            while (await reader.ReadAsync(cancellationToken))
            {
                if (cursorMode && posts.Count >= pageSize)
                {
                    hasMore = true;
                    break;
                }
                var postId = reader.GetGuid(0);
                posts.Add(new
                {
                    id = postId,
                    authorId = reader.IsDBNull(1) ? (Guid?)null : reader.GetGuid(1),
                    author = reader.GetString(2),
                    department = reader.GetString(3),
                    type = reader.GetString(4),
                    title = reader.GetString(5),
                    body = reader.GetString(6),
                    category = reader.GetString(7),
                    status = reader.GetString(8),
                    visibility = reader.GetString(9),
                    urgent = reader.GetBoolean(10),
                    sensitive = reader.GetBoolean(11),
                    isOfficial = reader.GetBoolean(12),
                    createdAt = reader.GetDateTime(13),
                    mergedGroupId = reader.IsDBNull(14) ? (Guid?)null : reader.GetGuid(14),
                    authorRole = reader.GetString(15),
                    authorityLevel = reader.GetInt32(16),
                    likes = reader.GetInt32(17),
                    comments = reader.GetInt32(18),
                    severity = reader.GetInt32(19),
                    mediaIds = reader.GetFieldValue<string[]>(20),
                    resolutionMediaIds = reader.GetFieldValue<string[]>(21),
                    authorFollowed = reader.GetBoolean(22),
                    liked = reader.GetBoolean(23),
                    severityRated = reader.GetBoolean(24),
                    mediaTypes = reader.GetFieldValue<string[]>(25),
                    resolutionMediaTypes = reader.GetFieldValue<string[]>(26),
                    responsibleAuthorityId = reader.IsDBNull(27)
                        ? (Guid?)null
                        : reader.GetGuid(27),
                    saved = reader.GetBoolean(28),
                    reshares = reader.GetInt32(33),
                    reshared = reader.GetBoolean(34),
                    eventVenue = reader.IsDBNull(35) ? null : reader.GetString(35),
                    eventStartsAt = reader.IsDBNull(36) ? (DateTime?)null : reader.GetDateTime(36),
                    eventEndsAt = reader.IsDBNull(37) ? (DateTime?)null : reader.GetDateTime(37),
                    eventCategory = reader.IsDBNull(38) ? null : reader.GetString(38),
                    eventStatus = reader.IsDBNull(39) ? null : reader.GetString(39),
                    attendeeCount = reader.GetInt32(40),
                    rsvpResponse = reader.IsDBNull(41) ? null : reader.GetString(41),
                    priority = reader.GetString(42),
                    resolvedAt = reader.IsDBNull(43)
                        ? (DateTime?)null
                        : reader.GetDateTime(43),
                    eventFollowerCount = reader.GetInt32(44),
                    eventFollowed = reader.GetBoolean(45),
                    canManage = reader.GetBoolean(46)
                });
                if (cursorMode)
                {
                    nextCursor = EncodeFeedCursor(new FeedCursor(
                        reader.GetDateTime(29),
                        reader.GetBoolean(30),
                        reader.GetInt32(31),
                        reader.GetInt32(32),
                        reader.GetDateTime(13),
                        postId));
                }
            }

            return cursorMode
                ? Results.Ok(new { posts, nextCursor = hasMore ? nextCursor : null })
                : Results.Ok(posts);
        });

        app.MapPost("/api/v1/posts/views", async (
            ViewPostsRequest request,
            HttpContext context,
            NpgsqlDataSource source,
            CancellationToken cancellationToken) =>
        {
            var user = context.User();
            if (user is null) return Results.Unauthorized();
            if (request.PostIds is not { Count: > 0 and <= 200 })
                return Results.BadRequest(new { error = "Provide 1 to 200 post IDs." });

            Guid[] ids;
            try
            {
                ids = request.PostIds.Select(Guid.Parse).ToArray();
            }
            catch (FormatException)
            {
                return Results.BadRequest(new { error = "One or more post IDs are invalid." });
            }

            await using var connection = await source.OpenConnectionAsync(cancellationToken);
            await using var command = new NpgsqlCommand(
                """
                INSERT INTO post_views (account_id, post_id, viewed_at)
                SELECT @account, unnest(@ids), NOW()
                ON CONFLICT (account_id, post_id) DO UPDATE SET viewed_at = EXCLUDED.viewed_at
                """,
                connection);
            command.Parameters.AddWithValue("account", user.Id);
            command.Parameters.AddWithValue("ids", ids);
            await command.ExecuteNonQueryAsync(cancellationToken);
            return Results.NoContent();
        });

        app.MapPut("/api/v1/posts/{postId:guid}/saved", async (
            Guid postId,
            HttpContext context,
            NpgsqlDataSource source,
            CancellationToken cancellationToken) =>
        {
            var user = context.User();
            if (user is null) return Results.Unauthorized();
            await using var connection = await source.OpenConnectionAsync(cancellationToken);
            await using var visible = new NpgsqlCommand(
                """
                SELECT EXISTS (
                    SELECT 1
                      FROM posts p
                     WHERE p.id = @post
                       AND campussync_can_view_post(@user, @role, p.id)
                       AND ((NOT p.is_removed AND NOT p.is_deleted_by_author)
                            OR @role = 'admin')
                )
                """,
                connection);
            visible.Parameters.AddWithValue("post", postId);
            visible.Parameters.AddWithValue("user", user.Id);
            visible.Parameters.AddWithValue("role", user.Role);
            if (!(bool)(await visible.ExecuteScalarAsync(cancellationToken) ?? false))
                return Results.NotFound(new { error = "Post not found." });

            await using var save = new NpgsqlCommand(
                """
                INSERT INTO saved_posts (account_id, post_id)
                VALUES (@account, @post)
                ON CONFLICT (account_id, post_id) DO NOTHING
                """,
                connection);
            save.Parameters.AddWithValue("account", user.Id);
            save.Parameters.AddWithValue("post", postId);
            await save.ExecuteNonQueryAsync(cancellationToken);
            return Results.NoContent();
        });

        app.MapDelete("/api/v1/posts/{postId:guid}/saved", async (
            Guid postId,
            HttpContext context,
            NpgsqlDataSource source,
            CancellationToken cancellationToken) =>
        {
            var user = context.User();
            if (user is null) return Results.Unauthorized();
            await using var connection = await source.OpenConnectionAsync(cancellationToken);
            await using var command = new NpgsqlCommand(
                "DELETE FROM saved_posts WHERE account_id = @account AND post_id = @post",
                connection);
            command.Parameters.AddWithValue("account", user.Id);
            command.Parameters.AddWithValue("post", postId);
            await command.ExecuteNonQueryAsync(cancellationToken);
            return Results.NoContent();
        });

        app.MapPost("/api/v1/posts", async (
            CreatePostRequest request,
            HttpContext context,
            NpgsqlDataSource source,
            CancellationToken cancellationToken) =>
        {
            var user = context.User();
            if (user is null) return Results.Unauthorized();
            if (string.IsNullOrWhiteSpace(request.Type))
                return Results.BadRequest(new { error = "Choose a post type." });
            var type = request.Type.Trim().ToLowerInvariant();
            if (type is not ("question" or "complaint" or "announcement" or "event" or "society_update") ||
                string.IsNullOrWhiteSpace(request.Title) ||
                string.IsNullOrWhiteSpace(request.Body))
            {
                return Results.BadRequest(new { error = "Choose a post type and enter a title and description." });
            }
            if (request.Title.Trim().Length > 500)
                return Results.BadRequest(new { error = "Title must be 500 characters or fewer." });
            if (request.Body.Trim().Length > 10000)
                return Results.BadRequest(new { error = "Description must be 10,000 characters or fewer." });
            if (type == "complaint" && string.IsNullOrWhiteSpace(request.Category))
                return Results.BadRequest(new { error = "Select a complaint category." });

            if (type == "announcement" &&
                user.Role != "admin" &&
                (user.Role != "authority" || !user.HasPermission("announcement.publish")))
            {
                return ApiResults.Forbidden();
            }
            if (type == "complaint" && user.Role != "student" && user.Role != "admin")
                return ApiResults.Forbidden();
            if (request.SocietyId is not null && type is not ("event" or "society_update"))
                return Results.BadRequest(new { error = "A society can only author its own updates and events." });
            var publishingSocietyId = request.SocietyId ??
                (user.Role == "society" && type is ("event" or "society_update") ? user.Id : null);
            if (type == "event" && user.Role is not ("society" or "admin") && publishingSocietyId is null)
                return ApiResults.Forbidden();
            if (type == "society_update" && publishingSocietyId is null)
                return ApiResults.Forbidden();
            if (request.Sensitive && type != "complaint")
                return Results.BadRequest(new { error = "Only complaints can be marked sensitive." });
            var postPriority = request.Priority?.Trim().ToLowerInvariant() ?? "medium";
            if (type == "complaint" && postPriority is not ("low" or "medium" or "high"))
                return Results.BadRequest(new { error = "Choose a valid complaint priority." });
            var eventTimezoneId = string.IsNullOrWhiteSpace(request.EventTimezoneId)
                ? "Asia/Karachi" : request.EventTimezoneId.Trim();
            var eventLocationMode = string.IsNullOrWhiteSpace(request.EventLocationMode)
                ? "in_person" : request.EventLocationMode.Trim().ToLowerInvariant();
            if (type == "event" &&
                (string.IsNullOrWhiteSpace(request.EventVenue) ||
                 request.EventVenue.Trim().Length > 300 ||
                 string.IsNullOrWhiteSpace(request.EventCategory) ||
                 request.EventCategory.Trim().Length > 100 ||
                 request.EventStartsAt is null ||
                 request.EventEndsAt is null ||
                 request.EventStartsAt <= DateTimeOffset.UtcNow ||
                 request.EventEndsAt <= request.EventStartsAt ||
                 eventTimezoneId.Length > 100 ||
                 eventLocationMode is not ("in_person" or "online" or "hybrid") ||
                 request.EventCapacity is <= 0 ||
                 (request.EventCostLabel?.Length ?? 0) > 100 ||
                 (request.EventAccessibilityNotes?.Length ?? 0) > 2000 ||
                 (request.EventRegistrationUrl is not null &&
                    (!Uri.TryCreate(request.EventRegistrationUrl, UriKind.Absolute, out var registrationUri) ||
                     registrationUri.Scheme is not ("http" or "https")))))
            {
                return Results.BadRequest(new
                {
                    error = "Events need a venue, category, future start time, and end time after the start."
                });
            }
            if (request.MediaIds?.Count > 8)
                return Results.BadRequest(new { error = "A post can include up to 8 media files." });
            // Ignore AuthorityIds sent by older clients. A student selection must
            // never grant complaint access or change the category route.

            var isOfficial = type == "announcement";
            var isPublic = type is "question" or "society_update" || isOfficial || request.IsPublic;
            if (request.Sensitive) isPublic = false;
            var statusValue = type == "question" ? "discussion" : type == "event"
                ? "pending_approval" : "posted";
            var postId = Guid.NewGuid();

            await using var connection = await source.OpenConnectionAsync(cancellationToken);
            await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
            var postAuthorId = user.Id;
            var postAuthorName = user.DisplayName ?? "CampusSync";
            var postDepartment = user.DepartmentName ?? "Campus";
            var trustedSocietyEvent = false;
            if (publishingSocietyId is Guid societyId)
            {
                var societyAction = type == "event" ? "event.manage" : "post.publish";
                await using var society = new NpgsqlCommand(
                    """
                    SELECT a.display_name, a.department_name, sp.can_publish_without_review
                      FROM accounts a JOIN society_profiles sp ON sp.account_id = a.id
                     WHERE a.id = @society AND a.role = 'society'
                       AND sp.status = 'active' AND a.is_verified AND NOT a.is_blocked
                       AND (@role = 'admin' OR campussync_society_can(@actor, a.id, @action))
                    """, connection, transaction);
                society.Parameters.AddWithValue("society", societyId);
                society.Parameters.AddWithValue("role", user.Role);
                society.Parameters.AddWithValue("actor", user.Id);
                society.Parameters.AddWithValue("action", societyAction);
                await using var societyReader = await society.ExecuteReaderAsync(cancellationToken);
                if (!await societyReader.ReadAsync(cancellationToken)) return Results.NotFound();
                postAuthorId = societyId;
                postAuthorName = societyReader.GetString(0);
                postDepartment = societyReader.GetString(1);
                trustedSocietyEvent = type == "event" && societyReader.GetBoolean(2);
            }
            if (trustedSocietyEvent)
            {
                statusValue = "posted";
                isPublic = true;
            }
            if (type == "complaint" &&
                !request.Urgent &&
                !request.Sensitive &&
                user.Role == "student")
            {
                await using (var quotaLock = new NpgsqlCommand(
                    "SELECT pg_advisory_xact_lock(hashtext(@author::text))",
                    connection,
                    transaction))
                {
                    quotaLock.Parameters.AddWithValue("author", user.Id);
                    await quotaLock.ExecuteNonQueryAsync(cancellationToken);
                }
                await using var quota = new NpgsqlCommand(
                    """
                    SELECT count(*) FROM (
                        SELECT created_at
                          FROM complaint_quota_entries
                         WHERE account_id = @author
                           AND date_trunc('month', created_at) = date_trunc('month', NOW())
                        UNION ALL
                        SELECT p.created_at
                          FROM posts p
                         WHERE p.author_id = @author AND p.post_type = 'complaint'
                           AND NOT p.is_urgent AND NOT p.is_sensitive
                           AND date_trunc('month', p.created_at) = date_trunc('month', NOW())
                           AND NOT EXISTS (
                               SELECT 1 FROM complaint_quota_entries q WHERE q.post_id = p.id
                           )
                    ) submitted
                    """,
                    connection,
                    transaction);
                quota.Parameters.AddWithValue("author", user.Id);
                var count = (long)(await quota.ExecuteScalarAsync(cancellationToken)
                    ?? throw new InvalidOperationException("Could not check the complaint quota."));
                if (count >= 5)
                {
                    return Results.Conflict(new
                    {
                        error = "The monthly limit of five ordinary complaints has been reached."
                    });
                }
            }

            Guid? authorityId = null;
            if (type == "complaint")
            {
                await using var category = new NpgsqlCommand(
                    """
                    SELECT lower(@category) = ANY(@base_categories)
                        OR EXISTS (
                            SELECT 1 FROM complaint_routes
                             WHERE lower(category) = lower(@category) AND is_active
                        )
                    """,
                    connection,
                    transaction);
                category.Parameters.AddWithValue("category", request.Category.Trim());
                category.Parameters.AddWithValue("base_categories", BaseComplaintCategories
                    .Select(value => value.ToLowerInvariant()).ToArray());
                if (!(bool)(await category.ExecuteScalarAsync(cancellationToken) ?? false))
                {
                    return Results.BadRequest(new { error = "Choose a listed complaint category." });
                }

            }

            await using (var insert = new NpgsqlCommand(
                """
                INSERT INTO posts (
                    id, author_id, created_by, author_display_name, department_name, post_type,
                    title, body, category, status, visibility, is_urgent, is_sensitive,
                    is_official, priority
                )
                VALUES (
                    @id, @author_id, @created_by, @display, @department, @type, @title, @body,
                    @category, @status, @visibility, @urgent, @sensitive, @official, @priority
                )
                """,
                connection,
                transaction))
            {
                insert.Parameters.AddWithValue("id", postId);
                insert.Parameters.AddWithValue("author_id", postAuthorId);
                insert.Parameters.AddWithValue("created_by", user.Id);
                insert.Parameters.AddWithValue("display", postAuthorName);
                insert.Parameters.AddWithValue("department", postDepartment);
                insert.Parameters.AddWithValue("type", type);
                insert.Parameters.AddWithValue("title", request.Title.Trim());
                insert.Parameters.AddWithValue("body", request.Body.Trim());
                insert.Parameters.AddWithValue("category", type == "complaint"
                    ? request.Category.Trim()
                    : type == "question"
                        ? "Question"
                        : type == "event"
                            ? request.EventCategory!.Trim()
                            : type == "society_update"
                                ? "Society update"
                            : type);
                insert.Parameters.AddWithValue("status", statusValue);
                insert.Parameters.AddWithValue("visibility", isPublic ? "public" : "private");
                insert.Parameters.AddWithValue("urgent", type == "complaint" && request.Urgent);
                insert.Parameters.AddWithValue("sensitive", type == "complaint" && request.Sensitive);
                insert.Parameters.AddWithValue("official", isOfficial);
                insert.Parameters.AddWithValue(
                    "priority",
                    type == "complaint" ? postPriority : "medium");
                await insert.ExecuteNonQueryAsync(cancellationToken);
            }

            if (type == "complaint")
            {
                await using var routeAuthority = new NpgsqlCommand(
                    "SELECT campussync_initial_complaint_authority(@post)",
                    connection,
                    transaction);
                routeAuthority.Parameters.AddWithValue("post", postId);
                var assigned = await routeAuthority.ExecuteScalarAsync(cancellationToken);
                if (assigned is not Guid configuredAuthority)
                {
                    return Results.Conflict(new
                    {
                        error = "No eligible authority or administrator review queue can receive this complaint."
                    });
                }
                authorityId = configuredAuthority;
            }

            if (type == "complaint" && !request.Urgent && !request.Sensitive)
            {
                await using var quotaEntry = new NpgsqlCommand(
                    """
                    INSERT INTO complaint_quota_entries (post_id, account_id)
                    VALUES (@post, @account)
                    """,
                    connection,
                    transaction);
                quotaEntry.Parameters.AddWithValue("post", postId);
                quotaEntry.Parameters.AddWithValue("account", user.Id);
                await quotaEntry.ExecuteNonQueryAsync(cancellationToken);
            }

            if (type == "event")
            {
                await using var eventSubmission = new NpgsqlCommand(
                    "INSERT INTO event_submissions (post_id, approval_status) VALUES (@post, @approval)",
                    connection,
                    transaction);
                eventSubmission.Parameters.AddWithValue("post", postId);
                eventSubmission.Parameters.AddWithValue("approval", trustedSocietyEvent ? "approved" : "pending");
                await eventSubmission.ExecuteNonQueryAsync(cancellationToken);

                await using var eventDetails = new NpgsqlCommand(
                    """
                    INSERT INTO event_details (
                        post_id, venue, starts_at, ends_at, category, timezone_id,
                        location_mode, registration_url, capacity, cost_label,
                        accessibility_notes
                    ) VALUES (
                        @post, @venue, @starts_at, @ends_at, @category, @timezone,
                        @location_mode, @registration, @capacity, @cost, @accessibility
                    )
                    """,
                    connection,
                    transaction);
                eventDetails.Parameters.AddWithValue("post", postId);
                eventDetails.Parameters.AddWithValue("venue", request.EventVenue!.Trim());
                eventDetails.Parameters.AddWithValue("starts_at", request.EventStartsAt!.Value);
                eventDetails.Parameters.AddWithValue("ends_at", request.EventEndsAt!.Value);
                eventDetails.Parameters.AddWithValue("category", request.EventCategory!.Trim());
                eventDetails.Parameters.AddWithValue("timezone", eventTimezoneId);
                eventDetails.Parameters.AddWithValue("location_mode", eventLocationMode);
                eventDetails.Parameters.AddWithValue("registration", (object?)request.EventRegistrationUrl?.Trim() ?? DBNull.Value);
                eventDetails.Parameters.AddWithValue("capacity", (object?)request.EventCapacity ?? DBNull.Value);
                eventDetails.Parameters.AddWithValue("cost", string.IsNullOrWhiteSpace(request.EventCostLabel)
                    ? "Free" : request.EventCostLabel.Trim());
                eventDetails.Parameters.AddWithValue("accessibility", request.EventAccessibilityNotes?.Trim() ?? "");
                await eventDetails.ExecuteNonQueryAsync(cancellationToken);

                await using var revision = new NpgsqlCommand(
                    """
                    INSERT INTO event_revisions (
                        id, post_id, version, changed_by, change_summary,
                        previous_values, new_values
                    ) VALUES (
                        @id, @post, 1, @actor, 'Event created.', '{}'::jsonb, @values::jsonb
                    )
                    """, connection, transaction);
                revision.Parameters.AddWithValue("id", Guid.NewGuid());
                revision.Parameters.AddWithValue("post", postId);
                revision.Parameters.AddWithValue("actor", user.Id);
                revision.Parameters.AddWithValue("values", System.Text.Json.JsonSerializer.Serialize(new
                {
                    title = request.Title.Trim(),
                    body = request.Body.Trim(),
                    venue = request.EventVenue!.Trim(),
                    startsAt = request.EventStartsAt.Value,
                    endsAt = request.EventEndsAt.Value,
                    category = request.EventCategory!.Trim(),
                    timezoneId = eventTimezoneId,
                    locationMode = eventLocationMode,
                    registrationUrl = request.EventRegistrationUrl?.Trim(),
                    capacity = request.EventCapacity,
                    costLabel = request.EventCostLabel?.Trim() ?? "Free",
                    accessibilityNotes = request.EventAccessibilityNotes?.Trim() ?? ""
                }));
                await revision.ExecuteNonQueryAsync(cancellationToken);
            }

            if (authorityId is Guid assignedAuthority)
            {
                await using var assign = new NpgsqlCommand(
                    """
                    INSERT INTO authority_assignments (post_id, authority_id)
                    VALUES (@post, @authority)
                    """,
                    connection,
                    transaction);
                assign.Parameters.AddWithValue("post", postId);
                assign.Parameters.AddWithValue("authority", assignedAuthority);
                await assign.ExecuteNonQueryAsync(cancellationToken);

                await using var assignmentHistory = new NpgsqlCommand(
                    """
                    INSERT INTO complaint_assignment_history (
                        id, post_id, to_authority_id, changed_by, source, reason
                    )
                    VALUES (@id, @post, @authority, @actor, @source, @reason)
                    """,
                    connection,
                    transaction);
                assignmentHistory.Parameters.AddWithValue("id", Guid.NewGuid());
                assignmentHistory.Parameters.AddWithValue("post", postId);
                assignmentHistory.Parameters.AddWithValue("authority", assignedAuthority);
                assignmentHistory.Parameters.AddWithValue("actor", user.Id);
                await using var assignedRole = new NpgsqlCommand(
                    "SELECT role FROM accounts WHERE id = @authority",
                    connection,
                    transaction);
                assignedRole.Parameters.AddWithValue("authority", assignedAuthority);
                var routeRole = (string?)await assignedRole.ExecuteScalarAsync(cancellationToken);
                var isAdminFallback = routeRole == "admin";
                assignmentHistory.Parameters.AddWithValue(
                    "source",
                    isAdminFallback ? "admin" : "category_route");
                assignmentHistory.Parameters.AddWithValue(
                    "reason",
                    isAdminFallback
                        ? "No eligible category authority; assigned to the administrator review queue."
                        : "Initial category route.");
                await assignmentHistory.ExecuteNonQueryAsync(cancellationToken);

                await using var notification = new NpgsqlCommand(
                    """
                    INSERT INTO authority_notifications (id, authority_id, post_id, notification_type)
                    VALUES (@id, @authority, @post, 'new_complaint')
                    ON CONFLICT (authority_id, post_id, notification_type)
                    DO UPDATE SET read_at = NULL, created_at = NOW()
                    """,
                    connection,
                    transaction);
                notification.Parameters.AddWithValue("id", Guid.NewGuid());
                notification.Parameters.AddWithValue("authority", assignedAuthority);
                notification.Parameters.AddWithValue("post", postId);
                await notification.ExecuteNonQueryAsync(cancellationToken);
            }

            if (request.MediaIds is { Count: > 0 })
            {
                var mediaResult = await AttachMediaAsync(
                    connection, transaction, user.Id, postId, request.MediaIds, "post",
                    false, cancellationToken);
                if (!mediaResult) return Results.BadRequest(new { error = "One or more media files are unavailable." });
            }

            if (type == "society_update" || trustedSocietyEvent)
            {
                await using var followers = new NpgsqlCommand(
                    """
                    INSERT INTO user_notifications (
                        id, account_id, post_id, notification_type, body
                    )
                    SELECT gen_random_uuid(), follow.follower_id, @post, @notification, @body
                      FROM follows follow
                     WHERE follow.followed_id = @society
                       AND follow.follower_id <> @actor
                    """, connection, transaction);
                followers.Parameters.AddWithValue("post", postId);
                followers.Parameters.AddWithValue("notification", type == "society_update" ? "society_post" : "event_update");
                followers.Parameters.AddWithValue("body", type == "society_update"
                    ? $"{postAuthorName} shared a new update."
                    : $"{postAuthorName} published a new event.");
                followers.Parameters.AddWithValue("society", postAuthorId);
                followers.Parameters.AddWithValue("actor", user.Id);
                await followers.ExecuteNonQueryAsync(cancellationToken);
            }

            await transaction.CommitAsync(cancellationToken);
            return Results.Created($"/api/v1/posts/{postId}", new { id = postId, status = statusValue });
        });

        app.MapDelete("/api/v1/posts/{postId:guid}", async (
            Guid postId,
            HttpContext context,
            NpgsqlDataSource source,
            CancellationToken cancellationToken) =>
        {
            var user = context.User();
            if (user is null) return Results.Unauthorized();
            await using var connection = await source.OpenConnectionAsync(cancellationToken);
            await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
            await using var target = new NpgsqlCommand(
                """
                SELECT merged_group_id,
                       EXISTS (
                           SELECT 1 FROM complaint_groups cg
                            WHERE cg.id = posts.merged_group_id
                              AND cg.canonical_post_id = posts.id
                       )
                  FROM posts
                 WHERE id = @post AND (
                       author_id = @user OR @is_admin
                       OR (post_type = 'society_update' AND campussync_society_can(
                           @user, author_id, 'post.publish'))
                 )
                 FOR UPDATE
                """,
                connection,
                transaction);
            target.Parameters.AddWithValue("post", postId);
            target.Parameters.AddWithValue("user", user.Id);
            target.Parameters.AddWithValue("is_admin", user.Role == "admin");
            await using var targetReader = await target.ExecuteReaderAsync(cancellationToken);
            if (!await targetReader.ReadAsync(cancellationToken))
                return Results.NotFound();
            var groupId = targetReader.IsDBNull(0) ? (Guid?)null : targetReader.GetGuid(0);
            var wasCanonical = targetReader.GetBoolean(1);
            await targetReader.CloseAsync();

            Guid? replacementCanonical = null;
            if (groupId is Guid currentGroup && wasCanonical)
            {
                await using var replacement = new NpgsqlCommand(
                    """
                    SELECT post_id FROM complaint_group_members gm
                    JOIN posts p ON p.id = gm.post_id
                     WHERE gm.group_id = @group AND gm.post_id <> @post
                       AND NOT p.is_removed AND NOT p.is_deleted_by_author
                     ORDER BY p.created_at LIMIT 1
                    """,
                    connection,
                    transaction);
                replacement.Parameters.AddWithValue("group", currentGroup);
                replacement.Parameters.AddWithValue("post", postId);
                var replacementId = await replacement.ExecuteScalarAsync(cancellationToken);
                if (replacementId is Guid nextCanonical)
                    replacementCanonical = nextCanonical;

                if (replacementCanonical is Guid newCanonical)
                {
                    await using var canonicalCommand = new NpgsqlCommand(
                    """
                    UPDATE complaint_groups
                       SET canonical_post_id = @replacement
                     WHERE id = @group AND canonical_post_id = @post
                    """,
                    connection,
                    transaction);
                    canonicalCommand.Parameters.AddWithValue("replacement", newCanonical);
                    canonicalCommand.Parameters.AddWithValue("group", currentGroup);
                    canonicalCommand.Parameters.AddWithValue("post", postId);
                    await canonicalCommand.ExecuteNonQueryAsync(cancellationToken);

                    await using var transferAssignment = new NpgsqlCommand(
                        """
                        INSERT INTO authority_assignments (post_id, authority_id, assigned_at)
                        SELECT @replacement, authority_id, NOW()
                          FROM authority_assignments WHERE post_id = @post
                        ON CONFLICT (post_id) DO NOTHING
                        RETURNING authority_id
                        """,
                        connection,
                        transaction);
                    transferAssignment.Parameters.AddWithValue("replacement", newCanonical);
                    transferAssignment.Parameters.AddWithValue("post", postId);
                    var transferredAuthority = await transferAssignment.ExecuteScalarAsync(cancellationToken);
                    if (transferredAuthority is Guid transferredId)
                    {
                        await using var transferHistory = new NpgsqlCommand(
                            """
                            INSERT INTO complaint_assignment_history (
                                id, post_id, to_authority_id, changed_by, source, reason
                            )
                            VALUES (
                                @id, @post, @authority, @actor, 'canonical_transfer',
                                'Canonical complaint was deleted by its author or an administrator.'
                            )
                            """,
                            connection,
                            transaction);
                        transferHistory.Parameters.AddWithValue("id", Guid.NewGuid());
                        transferHistory.Parameters.AddWithValue("post", newCanonical);
                        transferHistory.Parameters.AddWithValue("authority", transferredId);
                        transferHistory.Parameters.AddWithValue("actor", user.Id);
                        await transferHistory.ExecuteNonQueryAsync(cancellationToken);
                    }
                    await using (var endOldHistory = new NpgsqlCommand(
                        """
                        UPDATE complaint_assignment_history SET ended_at = NOW()
                         WHERE post_id = @post AND ended_at IS NULL
                        """,
                        connection,
                        transaction))
                    {
                        endOldHistory.Parameters.AddWithValue("post", postId);
                        await endOldHistory.ExecuteNonQueryAsync(cancellationToken);
                    }
                    await using var removeOldAssignment = new NpgsqlCommand(
                        "DELETE FROM authority_assignments WHERE post_id = @post",
                        connection,
                        transaction);
                    removeOldAssignment.Parameters.AddWithValue("post", postId);
                    await removeOldAssignment.ExecuteNonQueryAsync(cancellationToken);
                    await using var canonicalEvent = new NpgsqlCommand(
                        """
                        INSERT INTO complaint_merge_events (
                            id, group_id, post_id, action, actor_id, reason
                        )
                        VALUES (
                            @id, @group, @post, 'canonical_changed', @actor,
                            'Canonical complaint was deleted by its author or an administrator.'
                        )
                        """,
                        connection,
                        transaction);
                    canonicalEvent.Parameters.AddWithValue("id", Guid.NewGuid());
                    canonicalEvent.Parameters.AddWithValue("group", currentGroup);
                    canonicalEvent.Parameters.AddWithValue("post", newCanonical);
                    canonicalEvent.Parameters.AddWithValue("actor", user.Id);
                    await canonicalEvent.ExecuteNonQueryAsync(cancellationToken);
                }
            }

            await using (var endAssignmentHistory = new NpgsqlCommand(
                """
                UPDATE complaint_assignment_history SET ended_at = NOW()
                 WHERE post_id = @post AND ended_at IS NULL
                """,
                connection,
                transaction))
            {
                endAssignmentHistory.Parameters.AddWithValue("post", postId);
                await endAssignmentHistory.ExecuteNonQueryAsync(cancellationToken);
            }
            await using (var removeAssignment = new NpgsqlCommand(
                "DELETE FROM authority_assignments WHERE post_id = @post",
                connection,
                transaction))
            {
                removeAssignment.Parameters.AddWithValue("post", postId);
                await removeAssignment.ExecuteNonQueryAsync(cancellationToken);
            }

            await using var delete = new NpgsqlCommand(
                user.Role == "admin"
                    ? "UPDATE posts SET is_removed = TRUE, updated_at = NOW() WHERE id = @post"
                    : "UPDATE posts SET is_deleted_by_author = TRUE, updated_at = NOW() WHERE id = @post",
                connection,
                transaction);
            delete.Parameters.AddWithValue("post", postId);
            await delete.ExecuteNonQueryAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return Results.NoContent();
        });

        app.MapPost("/api/v1/posts/{postId:guid}/report", async (
            Guid postId,
            CommentRequest request,
            HttpContext context,
            NpgsqlDataSource source,
            CancellationToken cancellationToken) =>
        {
            var user = context.User();
            if (user is null) return Results.Unauthorized();
            if (string.IsNullOrWhiteSpace(request.Body))
                return Results.BadRequest(new { error = "A report reason is required." });
            await using var connection = await source.OpenConnectionAsync(cancellationToken);
            if (!await CanSeePostAsync(connection, user, postId, cancellationToken))
                return Results.NotFound();

            await using var command = new NpgsqlCommand(
                """
                INSERT INTO post_reports (id, reporter_id, post_id, reason)
                VALUES (@id, @reporter, @post, @reason)
                ON CONFLICT DO NOTHING
                """,
                connection);
            command.Parameters.AddWithValue("id", Guid.NewGuid());
            command.Parameters.AddWithValue("reporter", user.Id);
            command.Parameters.AddWithValue("post", postId);
            command.Parameters.AddWithValue("reason", request.Body.Trim());
            await command.ExecuteNonQueryAsync(cancellationToken);
            return Results.Accepted();
        });

        app.MapPost("/api/v1/comments/{commentId:guid}/report", async (
            Guid commentId,
            CommentRequest request,
            HttpContext context,
            NpgsqlDataSource source,
            CancellationToken cancellationToken) =>
        {
            var user = context.User();
            if (user is null) return Results.Unauthorized();
            if (string.IsNullOrWhiteSpace(request.Body) || request.Body.Trim().Length > 500)
                return Results.BadRequest(new { error = "A report reason of 1 to 500 characters is required." });
            await using var connection = await source.OpenConnectionAsync(cancellationToken);
            await using var target = new NpgsqlCommand(
                """
                SELECT c.post_id, c.author_id
                  FROM post_comments c
                 WHERE c.id = @comment AND NOT c.is_hidden
                """,
                connection);
            target.Parameters.AddWithValue("comment", commentId);
            await using var targetReader = await target.ExecuteReaderAsync(cancellationToken);
            if (!await targetReader.ReadAsync(cancellationToken)) return Results.NotFound();
            var postId = targetReader.GetGuid(0);
            var authorId = targetReader.IsDBNull(1) ? (Guid?)null : targetReader.GetGuid(1);
            await targetReader.CloseAsync();
            if (authorId == user.Id || !await CanSeePostAsync(connection, user, postId, cancellationToken))
                return Results.NotFound();

            await using var report = new NpgsqlCommand(
                """
                INSERT INTO comment_reports (id, reporter_id, comment_id, reason)
                VALUES (@id, @reporter, @comment, @reason)
                ON CONFLICT DO NOTHING
                """,
                connection);
            report.Parameters.AddWithValue("id", Guid.NewGuid());
            report.Parameters.AddWithValue("reporter", user.Id);
            report.Parameters.AddWithValue("comment", commentId);
            report.Parameters.AddWithValue("reason", request.Body.Trim());
            await report.ExecuteNonQueryAsync(cancellationToken);
            return Results.Accepted();
        });

        app.MapGet("/api/v1/posts/{postId:guid}/comments", async (
            Guid postId,
            HttpContext context,
            NpgsqlDataSource source,
            CancellationToken cancellationToken) =>
        {
            await using var connection = await source.OpenConnectionAsync(cancellationToken);
            if (!await CanSeePostAsync(connection, context.User(), postId, cancellationToken))
                return Results.NotFound();
            await using var command = new NpgsqlCommand(
                """
                SELECT id, author_id, author_display_name, body, created_at, is_hidden
                  FROM post_comments
                 WHERE post_id = @post
                   AND (NOT is_hidden OR @is_admin)
                 ORDER BY created_at
                """,
                connection);
            command.Parameters.AddWithValue("post", postId);
            command.Parameters.AddWithValue("is_admin", context.User()?.Role == "admin");
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            var comments = new List<object>();
            while (await reader.ReadAsync(cancellationToken))
            {
                comments.Add(new
                {
                    id = reader.GetGuid(0),
                    authorId = reader.IsDBNull(1) ? (Guid?)null : reader.GetGuid(1),
                    author = reader.GetString(2),
                    body = reader.GetString(3),
                    createdAt = reader.GetDateTime(4),
                    isHidden = reader.GetBoolean(5)
                });
            }
            return Results.Ok(comments);
        });

        app.MapPost("/api/v1/posts/{postId:guid}/comments", async (
            Guid postId,
            CommentRequest request,
            HttpContext context,
            NpgsqlDataSource source,
            CancellationToken cancellationToken) =>
        {
            var user = context.User();
            if (user is null) return Results.Unauthorized();
            if (string.IsNullOrWhiteSpace(request.Body) || request.Body.Trim().Length > 2000)
                return Results.BadRequest(new { error = "Comment must be between 1 and 2,000 characters." });
            await using var connection = await source.OpenConnectionAsync(cancellationToken);
            if (!await CanSeePostAsync(connection, user, postId, cancellationToken))
                return Results.NotFound();
            var id = Guid.NewGuid();
            await using var command = new NpgsqlCommand(
                """
                INSERT INTO post_comments (id, post_id, author_id, author_display_name, body)
                VALUES (@id, @post, @author, @display, @body)
                """,
                connection);
            command.Parameters.AddWithValue("id", id);
            command.Parameters.AddWithValue("post", postId);
            command.Parameters.AddWithValue("author", user.Id);
            command.Parameters.AddWithValue("display", user.DisplayName);
            command.Parameters.AddWithValue("body", request.Body.Trim());
            await command.ExecuteNonQueryAsync(cancellationToken);

            if (user.Role == "student")
            {
                Guid? resumedGroupId = null;
                var resumedComplaint = false;
                await using (var resume = new NpgsqlCommand(
                    """
                    UPDATE posts
                       SET status = 'working', updated_at = NOW()
                     WHERE id = @post AND post_type = 'complaint'
                       AND status = 'awaiting_student'
                    RETURNING merged_group_id
                    """, connection))
                {
                    resume.Parameters.AddWithValue("post", postId);
                    await using var resumedReader = await resume.ExecuteReaderAsync(cancellationToken);
                    if (await resumedReader.ReadAsync(cancellationToken))
                    {
                        resumedComplaint = true;
                        resumedGroupId = resumedReader.IsDBNull(0)
                            ? null
                            : resumedReader.GetGuid(0);
                    }
                }
                if (resumedComplaint && resumedGroupId is Guid group)
                {
                    await using var resumeGroup = new NpgsqlCommand(
                        "UPDATE complaint_groups SET status = 'working' WHERE id = @group",
                        connection);
                    resumeGroup.Parameters.AddWithValue("group", group);
                    await resumeGroup.ExecuteNonQueryAsync(cancellationToken);
                    await using var resumeMembers = new NpgsqlCommand(
                        """
                        UPDATE posts SET status = 'working', updated_at = NOW()
                         WHERE merged_group_id = @group AND status = 'awaiting_student'
                        """, connection);
                    resumeMembers.Parameters.AddWithValue("group", group);
                    await resumeMembers.ExecuteNonQueryAsync(cancellationToken);
                    await using var statusHistory = new NpgsqlCommand(
                        """
                        INSERT INTO complaint_action_history (
                            id, post_id, actor_id, action_type, old_value, new_value, note
                        )
                        SELECT gen_random_uuid(), member.post_id, @actor,
                               'student_replied', 'awaiting_student', 'working',
                               'Student replied; the response window resumed.'
                          FROM complaint_group_members member WHERE member.group_id = @group
                        """, connection);
                    statusHistory.Parameters.AddWithValue("actor", user.Id);
                    statusHistory.Parameters.AddWithValue("group", group);
                    await statusHistory.ExecuteNonQueryAsync(cancellationToken);
                }
                else if (resumedComplaint)
                {
                    await using var statusHistory = new NpgsqlCommand(
                        """
                        INSERT INTO complaint_action_history (
                            id, post_id, actor_id, action_type, old_value, new_value, note
                        )
                        SELECT gen_random_uuid(), id, @actor, 'student_replied',
                               'awaiting_student', 'working',
                               'Student replied; the response window resumed.'
                          FROM posts WHERE id = @post AND status = 'working'
                            AND post_type = 'complaint'
                        """, connection);
                    statusHistory.Parameters.AddWithValue("actor", user.Id);
                    statusHistory.Parameters.AddWithValue("post", postId);
                    await statusHistory.ExecuteNonQueryAsync(cancellationToken);
                }
            }

            await using var postOwner = new NpgsqlCommand(
                "SELECT author_id FROM posts WHERE id = @post",
                connection);
            postOwner.Parameters.AddWithValue("post", postId);
            var ownerValue = await postOwner.ExecuteScalarAsync(cancellationToken);
            if (ownerValue is Guid ownerId && ownerId != user.Id)
            {
                await using var ownerNotification = new NpgsqlCommand(
                    """
                    INSERT INTO user_notifications (
                        id, account_id, post_id, notification_type, body
                    )
                    VALUES (@id, @account, @post, 'comment', @body)
                    """,
                    connection);
                ownerNotification.Parameters.AddWithValue("id", Guid.NewGuid());
                ownerNotification.Parameters.AddWithValue("account", ownerId);
                ownerNotification.Parameters.AddWithValue("post", postId);
                ownerNotification.Parameters.AddWithValue("body", $"{user.DisplayName} commented on your post.");
                await ownerNotification.ExecuteNonQueryAsync(cancellationToken);
            }
            if (user.Role == "student")
            {
                await using var authorityNotification = new NpgsqlCommand(
                    """
                    INSERT INTO authority_notifications (id, authority_id, post_id, notification_type)
                    SELECT @id, aa.authority_id, aa.post_id, 'student_reply'
                      FROM authority_assignments aa
                     WHERE aa.post_id = @post
                    ON CONFLICT (authority_id, post_id, notification_type)
                    DO UPDATE SET read_at = NULL, created_at = NOW()
                    """,
                    connection);
                authorityNotification.Parameters.AddWithValue("id", Guid.NewGuid());
                authorityNotification.Parameters.AddWithValue("post", postId);
                await authorityNotification.ExecuteNonQueryAsync(cancellationToken);
            }
            return Results.Created($"/api/v1/posts/{postId}/comments", new { id });
        });

        app.MapGet("/api/v1/posts/{postId:guid}/updates", async (
            Guid postId,
            HttpContext context,
            NpgsqlDataSource source,
            CancellationToken cancellationToken) =>
        {
            await using var connection = await source.OpenConnectionAsync(cancellationToken);
            if (!await CanSeePostAsync(connection, context.User(), postId, cancellationToken))
                return Results.NotFound();
            await using var command = new NpgsqlCommand(
                """
                SELECT cu.id, COALESCE(a.display_name, '[deleted]'), cu.body, cu.created_at,
                       cu.is_internal
                  FROM complaint_updates cu
                  LEFT JOIN accounts a ON a.id = cu.author_id
                 WHERE cu.post_id = @post
                   AND (NOT cu.is_internal OR @role = 'admin'
                        OR campussync_can_update_complaint(@viewer_id, @role, @post))
                   AND (
                       NOT cu.is_group_shared
                       OR campussync_can_view_group_shared_material(@viewer_id, @role, @post)
                   )
                 ORDER BY cu.created_at
                """,
                connection);
            command.Parameters.AddWithValue("post", postId);
            command.Parameters.Add("viewer_id", NpgsqlDbType.Uuid).Value =
                context.User()?.Id is Guid updateViewerId ? updateViewerId : DBNull.Value;
            command.Parameters.AddWithValue("role", context.User()?.Role ?? "");
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            var updates = new List<object>();
            while (await reader.ReadAsync(cancellationToken))
            {
                updates.Add(new
                {
                    id = reader.GetGuid(0),
                    author = reader.GetString(1),
                    body = reader.GetString(2),
                    createdAt = reader.GetDateTime(3),
                    isInternal = reader.GetBoolean(4)
                });
            }
            await reader.CloseAsync();
            await using var mediaCommand = new NpgsqlCommand(
                """
                SELECT pm.media_id::text, ma.content_type
                  FROM post_media pm
                  JOIN media_assets ma ON ma.id = pm.media_id
                 WHERE pm.post_id = @post AND pm.media_kind = 'resolution'
                   AND campussync_can_view_post_media(
                       @viewer_id, @role, @post, pm.media_id
                   )
                 ORDER BY pm.ordinal
                """,
                connection);
            mediaCommand.Parameters.AddWithValue("post", postId);
            mediaCommand.Parameters.Add("viewer_id", NpgsqlDbType.Uuid).Value =
                context.User()?.Id is Guid viewerId ? viewerId : DBNull.Value;
            mediaCommand.Parameters.AddWithValue("role", context.User()?.Role ?? "");
            await using var mediaReader = await mediaCommand.ExecuteReaderAsync(cancellationToken);
            var resolutionMedia = new List<object>();
            while (await mediaReader.ReadAsync(cancellationToken))
            {
                resolutionMedia.Add(new
                {
                    id = mediaReader.GetString(0),
                    contentType = mediaReader.GetString(1)
                });
            }
            return Results.Ok(new { updates, resolutionMedia });
        });

        app.MapPut("/api/v1/posts/{postId:guid}/interactions/{kind}", async (
            Guid postId,
            string kind,
            HttpContext context,
            NpgsqlDataSource source,
            CancellationToken cancellationToken) =>
        {
            var user = context.User();
            if (user is null) return Results.Unauthorized();
            if (kind is not ("like" or "severity"))
                return Results.BadRequest(new { error = "Interaction must be like or severity." });
            await using var connection = await source.OpenConnectionAsync(cancellationToken);
            if (!await CanSeePostAsync(connection, user, postId, cancellationToken))
                return Results.NotFound();
            await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
            await using var command = new NpgsqlCommand(
                """
                INSERT INTO post_interactions (account_id, post_id, interaction_type)
                VALUES (@account, @post, @kind)
                ON CONFLICT DO NOTHING
                """,
                connection,
                transaction);
            command.Parameters.AddWithValue("account", user.Id);
            command.Parameters.AddWithValue("post", postId);
            command.Parameters.AddWithValue("kind", kind);
            var changed = await command.ExecuteNonQueryAsync(cancellationToken);
            if (changed == 0)
            {
                await using var delete = new NpgsqlCommand(
                    """
                    DELETE FROM post_interactions
                     WHERE account_id = @account AND post_id = @post AND interaction_type = @kind
                    """,
                    connection,
                    transaction);
                delete.Parameters.AddWithValue("account", user.Id);
                delete.Parameters.AddWithValue("post", postId);
                delete.Parameters.AddWithValue("kind", kind);
                await delete.ExecuteNonQueryAsync(cancellationToken);
                await transaction.CommitAsync(cancellationToken);
                return Results.Ok(new { active = false });
            }
            await transaction.CommitAsync(cancellationToken);
            return Results.Ok(new { active = true });
        });

        app.MapPost("/api/v1/posts/{postId:guid}/reshares", async (
            Guid postId,
            HttpContext context,
            NpgsqlDataSource source,
            CancellationToken cancellationToken) =>
        {
            var user = context.User();
            if (user is null) return Results.Unauthorized();
            await using var connection = await source.OpenConnectionAsync(cancellationToken);
            if (!await CanSeePostAsync(connection, user, postId, cancellationToken))
                return Results.NotFound();
            await using var command = new NpgsqlCommand(
                """
                INSERT INTO post_reshares (account_id, post_id)
                VALUES (@account, @post)
                ON CONFLICT DO NOTHING
                """,
                connection);
            command.Parameters.AddWithValue("account", user.Id);
            command.Parameters.AddWithValue("post", postId);
            await command.ExecuteNonQueryAsync(cancellationToken);
            return Results.Ok(new { active = true });
        });

        app.MapDelete("/api/v1/posts/{postId:guid}/reshares", async (
            Guid postId,
            HttpContext context,
            NpgsqlDataSource source,
            CancellationToken cancellationToken) =>
        {
            var user = context.User();
            if (user is null) return Results.Unauthorized();
            await using var connection = await source.OpenConnectionAsync(cancellationToken);
            if (!await CanSeePostAsync(connection, user, postId, cancellationToken))
                return Results.NotFound();
            await using var command = new NpgsqlCommand(
                """
                DELETE FROM post_reshares
                 WHERE account_id = @account AND post_id = @post
                """,
                connection);
            command.Parameters.AddWithValue("account", user.Id);
            command.Parameters.AddWithValue("post", postId);
            await command.ExecuteNonQueryAsync(cancellationToken);
            return Results.Ok(new { active = false });
        });

        app.MapGet("/api/v1/posts/{postId:guid}/merged", async (
            Guid postId,
            HttpContext context,
            NpgsqlDataSource source,
            CancellationToken cancellationToken) =>
        {
            await using var connection = await source.OpenConnectionAsync(cancellationToken);
            if (!await CanSeePostAsync(connection, context.User(), postId, cancellationToken))
                return Results.NotFound();
            await using var groupQuery = new NpgsqlCommand(
                "SELECT merged_group_id FROM posts WHERE id = @post",
                connection);
            groupQuery.Parameters.AddWithValue("post", postId);
            var value = await groupQuery.ExecuteScalarAsync(cancellationToken);
            if (value is not Guid groupId) return Results.Ok(Array.Empty<object>());
            await using var command = new NpgsqlCommand(
                """
                SELECT p.id, p.author_display_name, p.title, p.category, p.status, p.created_at
                  FROM complaint_group_members gm
                  JOIN posts p ON p.id = gm.post_id
                 WHERE gm.group_id = @group
                    AND NOT p.is_removed AND NOT p.is_deleted_by_author
                    AND campussync_can_view_post(@user_id, @role, p.id)
                 ORDER BY p.created_at
                """,
                connection);
            command.Parameters.AddWithValue("group", groupId);
            command.Parameters.AddWithValue("role", context.User()?.Role ?? "");
            command.Parameters.Add("user_id", NpgsqlDbType.Uuid).Value =
                context.User()?.Id is Guid currentUser ? currentUser : DBNull.Value;
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            var members = new List<object>();
            while (await reader.ReadAsync(cancellationToken))
            {
                members.Add(new
                {
                    id = reader.GetGuid(0),
                    author = reader.GetString(1),
                    title = reader.GetString(2),
                    category = reader.GetString(3),
                    status = reader.GetString(4),
                    createdAt = reader.GetDateTime(5)
                });
            }
            return Results.Ok(members);
        });

        app.MapPost("/api/v1/accounts/{accountId:guid}/follow", async (
            Guid accountId,
            HttpContext context,
            NpgsqlDataSource source,
            CancellationToken cancellationToken) =>
        {
            var user = context.User();
            if (user is null) return Results.Unauthorized();
            if (user.Id == accountId)
                return Results.BadRequest(new { error = "You cannot follow your own account." });
            await using var connection = await source.OpenConnectionAsync(cancellationToken);
            await using var exists = new NpgsqlCommand(
                "SELECT EXISTS (SELECT 1 FROM accounts WHERE id = @followed AND is_verified)",
                connection);
            exists.Parameters.AddWithValue("followed", accountId);
            if (!(bool)(await exists.ExecuteScalarAsync(cancellationToken) ?? false))
                return Results.NotFound(new { error = "Account not found." });
            await using var command = new NpgsqlCommand(
                """
                INSERT INTO follows (follower_id, followed_id)
                SELECT @follower, id FROM accounts WHERE id = @followed AND is_verified
                ON CONFLICT DO NOTHING
                """,
                connection);
            command.Parameters.AddWithValue("follower", user.Id);
            command.Parameters.AddWithValue("followed", accountId);
            await command.ExecuteNonQueryAsync(cancellationToken);
            return Results.NoContent();
        });

        app.MapDelete("/api/v1/accounts/{accountId:guid}/follow", async (
            Guid accountId,
            HttpContext context,
            NpgsqlDataSource source,
            CancellationToken cancellationToken) =>
        {
            var user = context.User();
            if (user is null) return Results.Unauthorized();
            await using var connection = await source.OpenConnectionAsync(cancellationToken);
            await using var command = new NpgsqlCommand(
                "DELETE FROM follows WHERE follower_id = @follower AND followed_id = @followed",
                connection);
            command.Parameters.AddWithValue("follower", user.Id);
            command.Parameters.AddWithValue("followed", accountId);
            await command.ExecuteNonQueryAsync(cancellationToken);
            return Results.NoContent();
        });

        app.MapGet("/api/v1/accounts/{accountId:guid}/followers", (
            Guid accountId,
            NpgsqlDataSource source,
            CancellationToken cancellationToken) =>
            GetAccountConnectionsAsync(accountId, true, source, cancellationToken));

        app.MapGet("/api/v1/accounts/{accountId:guid}/following", (
            Guid accountId,
            NpgsqlDataSource source,
            CancellationToken cancellationToken) =>
            GetAccountConnectionsAsync(accountId, false, source, cancellationToken));

        app.MapGet("/api/v1/accounts/{accountId:guid}", async (
            Guid accountId,
            HttpContext context,
            NpgsqlDataSource source,
            CancellationToken cancellationToken) =>
        {
            await using var connection = await source.OpenConnectionAsync(cancellationToken);
            await using var command = new NpgsqlCommand(
                """
                SELECT a.id, a.username, a.display_name, a.department_name, a.bio,
                       a.avatar_url, a.role,
                       (SELECT count(*) FROM follows f WHERE f.followed_id = a.id) AS followers,
                       (SELECT count(*) FROM follows f WHERE f.follower_id = a.id) AS following,
                       CASE WHEN @viewer IS NULL THEN FALSE
                            ELSE EXISTS (SELECT 1 FROM follows f
                                          WHERE f.follower_id = @viewer AND f.followed_id = a.id)
                       END AS is_following,
                       sp.slug, sp.society_type, sp.description, sp.website_url,
                       sp.contact_email, sp.status, sp.verified_at
                  FROM accounts a
                  LEFT JOIN society_profiles sp ON sp.account_id = a.id
                 WHERE a.id = @account AND a.is_verified AND NOT a.is_blocked
                   AND (a.banned_until IS NULL OR a.banned_until <= NOW())
                """,
                connection);
            command.Parameters.AddWithValue("account", accountId);
            command.Parameters.Add("viewer", NpgsqlDbType.Uuid).Value =
                context.User()?.Id is Guid viewer ? viewer : DBNull.Value;
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            if (!await reader.ReadAsync(cancellationToken)) return Results.NotFound();
            var response = new Dictionary<string, object?>
            {
                ["id"] = reader.GetGuid(0),
                ["username"] = reader.GetString(1),
                ["displayName"] = reader.GetString(2),
                ["department"] = reader.GetString(3),
                ["bio"] = reader.GetString(4),
                ["avatarUrl"] = reader.IsDBNull(5) ? null : reader.GetString(5),
                ["role"] = reader.GetString(6),
                ["followers"] = reader.GetInt64(7),
                ["following"] = reader.GetInt64(8),
                ["isFollowing"] = reader.GetBoolean(9)
            };
            if (!reader.IsDBNull(10))
            {
                response["societySlug"] = reader.GetString(10);
                response["societyType"] = reader.GetString(11);
                response["societyDescription"] = reader.GetString(12);
                response["societyWebsiteUrl"] = reader.IsDBNull(13) ? null : reader.GetString(13);
                response["societyContactEmail"] = reader.IsDBNull(14) ? null : reader.GetString(14);
                response["societyStatus"] = reader.GetString(15);
                response["societyVerifiedAt"] = reader.GetDateTime(16);
            }
            return Results.Ok(response);
        });

        app.MapGet("/api/v1/accounts/{accountId:guid}/complaints", async (
            Guid accountId,
            HttpContext context,
            NpgsqlDataSource source,
            CancellationToken cancellationToken) =>
        {
            var viewer = context.User();
            await using var connection = await source.OpenConnectionAsync(cancellationToken);
            await using var command = new NpgsqlCommand(
                """
                SELECT p.id, p.title, p.body, p.category, p.status, p.visibility,
                       p.is_urgent, p.is_sensitive, p.created_at, p.merged_group_id
                  FROM posts p
                 WHERE p.author_id = @account AND p.post_type = 'complaint'
                   AND ((NOT p.is_removed AND NOT p.is_deleted_by_author) OR @role = 'admin')
                   AND campussync_can_view_post(@viewer, @role, p.id)
                 ORDER BY p.created_at DESC
                 LIMIT 200
                """,
                connection);
            command.Parameters.AddWithValue("account", accountId);
            command.Parameters.Add("viewer", NpgsqlDbType.Uuid).Value =
                viewer?.Id is Guid viewerId ? viewerId : DBNull.Value;
            command.Parameters.AddWithValue("role", viewer?.Role ?? "");
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            var complaints = new List<object>();
            while (await reader.ReadAsync(cancellationToken))
            {
                complaints.Add(new
                {
                    id = reader.GetGuid(0),
                    title = reader.GetString(1),
                    body = reader.GetString(2),
                    category = reader.GetString(3),
                    status = reader.GetString(4),
                    visibility = reader.GetString(5),
                    urgent = reader.GetBoolean(6),
                    sensitive = reader.GetBoolean(7),
                    createdAt = reader.GetDateTime(8),
                    mergedGroupId = reader.IsDBNull(9) ? (Guid?)null : reader.GetGuid(9)
                });
            }
            return Results.Ok(complaints);
        });

        app.MapGet("/api/v1/accounts/search", async (
            string q,
            HttpContext context,
            NpgsqlDataSource source,
            CancellationToken cancellationToken) =>
        {
            if (string.IsNullOrWhiteSpace(q) || q.Trim().Length < 2)
                return Results.BadRequest(new { error = "Enter at least two search characters." });
            var viewer = context.User();
            await using var connection = await source.OpenConnectionAsync(cancellationToken);
            await using var command = new NpgsqlCommand(
                """
                SELECT a.id, a.username, a.display_name, a.department_name, a.role,
                       a.avatar_url,
                       CASE WHEN @viewer IS NULL THEN FALSE
                            ELSE EXISTS (SELECT 1 FROM follows f
                                          WHERE f.follower_id = @viewer AND f.followed_id = a.id)
                       END AS is_following
                  FROM accounts a
                 WHERE a.is_verified AND NOT a.is_blocked
                   AND (a.username ILIKE @term OR a.display_name ILIKE @term
                        OR a.department_name ILIKE @term
                        OR a.registration_number = @exact_registration)
                 ORDER BY a.role = 'authority' DESC, a.username
                 LIMIT 50
                """,
                connection);
            command.Parameters.Add("viewer", NpgsqlDbType.Uuid).Value =
                viewer?.Id is Guid viewerId ? viewerId : DBNull.Value;
            command.Parameters.AddWithValue("term", $"%{q.Trim()}%");
            command.Parameters.AddWithValue("exact_registration", q.Trim());
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            var accounts = new List<object>();
            while (await reader.ReadAsync(cancellationToken))
            {
                accounts.Add(new
                {
                    id = reader.GetGuid(0),
                    username = reader.GetString(1),
                    displayName = reader.GetString(2),
                    department = reader.GetString(3),
                    role = reader.GetString(4),
                    avatarUrl = reader.IsDBNull(5) ? null : reader.GetString(5),
                    isFollowing = reader.GetBoolean(6)
                });
            }
            return Results.Ok(accounts);
        });

        app.MapGet("/api/v1/authorities", async (
            NpgsqlDataSource source,
            CancellationToken cancellationToken) =>
        {
            await using var connection = await source.OpenConnectionAsync(cancellationToken);
            await using var command = new NpgsqlCommand(
                """
                SELECT a.id, a.display_name, aa.department_name, aa.authority_level, aa.is_team
                  FROM authority_accounts aa
                  JOIN accounts a ON a.id = aa.account_id
                  WHERE a.role = 'authority'
                    AND a.is_verified AND NOT a.is_blocked AND NOT a.is_demo
                    AND (a.banned_until IS NULL OR a.banned_until <= NOW())
                    AND EXISTS (
                        SELECT 1 FROM authority_permission_grants g
                         WHERE g.account_id = a.id
                           AND g.permission_key IN (
                               'complaint.view_assigned',
                               'complaint.view_department',
                               'complaint.view_branch'
                           )
                    )
                 ORDER BY aa.authority_level DESC, aa.department_name
                """,
                connection);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            var authorities = new List<object>();
            while (await reader.ReadAsync(cancellationToken))
            {
                authorities.Add(new
                {
                    id = reader.GetGuid(0),
                    displayName = reader.GetString(1),
                    department = reader.GetString(2),
                    level = reader.GetInt32(3),
                    isTeam = reader.GetBoolean(4)
                });
            }
            return Results.Ok(authorities);
        });

        app.MapGet("/api/v1/complaint-categories", async (
            NpgsqlDataSource source,
            CancellationToken cancellationToken) =>
        {
            await using var connection = await source.OpenConnectionAsync(cancellationToken);
            await using var command = new NpgsqlCommand(
                """
                SELECT category FROM complaint_routes WHERE is_active
                UNION
                SELECT unnest(@base_categories::text[])
                ORDER BY category
                """,
                connection);
            command.Parameters.AddWithValue("base_categories", BaseComplaintCategories);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            var categories = new List<string>();
            while (await reader.ReadAsync(cancellationToken))
                categories.Add(reader.GetString(0));
            return Results.Ok(categories);
        });

        app.MapPost("/api/v1/authority/complaints/{postId:guid}/assign", async (
            Guid postId,
            ComplaintAssignmentRequest request,
            HttpContext context,
            NpgsqlDataSource source,
            CancellationToken cancellationToken) =>
        {
            var user = context.User();
            if (user is null) return Results.Unauthorized();
            if (user.Role is not ("authority" or "admin")) return ApiResults.Forbidden();
            var reason = request.Reason?.Trim();
            if (string.IsNullOrWhiteSpace(reason) || reason.Length > 1000)
                return Results.BadRequest(new { error = "A reassignment reason of 1 to 1,000 characters is required." });

            await using var connection = await source.OpenConnectionAsync(cancellationToken);
            await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
            Guid? fromAuthorityId;
            await using (var current = new NpgsqlCommand(
                """
                SELECT aa.authority_id
                  FROM posts p
                  LEFT JOIN authority_assignments aa ON aa.post_id = p.id
                 WHERE p.id = @post AND p.post_type = 'complaint'
                   AND ( @role = 'admin'
                         OR (campussync_can_view_post(@actor, @role, p.id)
                             AND campussync_authority_grant_matches(
                                 @actor, 'complaint.reassign_department', p.id)))
                 FOR UPDATE OF p
                """, connection, transaction))
            {
                current.Parameters.AddWithValue("post", postId);
                current.Parameters.AddWithValue("role", user.Role);
                current.Parameters.AddWithValue("actor", user.Id);
                await using var reader = await current.ExecuteReaderAsync(cancellationToken);
                if (!await reader.ReadAsync(cancellationToken)) return Results.NotFound();
                fromAuthorityId = reader.IsDBNull(0) ? null : reader.GetGuid(0);
            }
            await using (var validTarget = new NpgsqlCommand(
                """
                SELECT campussync_authority_can_receive_complaint(@target, @post)
                   AND (@role = 'admin' OR campussync_authority_can_reassign_to(@actor, @target))
                """,
                connection, transaction))
            {
                validTarget.Parameters.AddWithValue("target", request.AuthorityId);
                validTarget.Parameters.AddWithValue("post", postId);
                validTarget.Parameters.AddWithValue("role", user.Role);
                validTarget.Parameters.AddWithValue("actor", user.Id);
                if (!(bool)(await validTarget.ExecuteScalarAsync(cancellationToken) ?? false))
                    return Results.BadRequest(new { error = "The target office cannot receive this complaint." });
            }
            if (fromAuthorityId == request.AuthorityId)
                return Results.Conflict(new { error = "The complaint is already assigned to this office." });

            await using (var update = new NpgsqlCommand(
                """
                INSERT INTO authority_assignments (post_id, authority_id, assigned_at, handler_account_id)
                VALUES (@post, @target, NOW(), NULL)
                ON CONFLICT (post_id) DO UPDATE
                    SET authority_id = EXCLUDED.authority_id,
                        assigned_at = EXCLUDED.assigned_at,
                        handler_account_id = NULL
                """, connection, transaction))
            {
                update.Parameters.AddWithValue("post", postId);
                update.Parameters.AddWithValue("target", request.AuthorityId);
                await update.ExecuteNonQueryAsync(cancellationToken);
            }
            await using (var close = new NpgsqlCommand(
                "UPDATE complaint_assignment_history SET ended_at = NOW() WHERE post_id = @post AND ended_at IS NULL",
                connection, transaction))
            {
                close.Parameters.AddWithValue("post", postId);
                await close.ExecuteNonQueryAsync(cancellationToken);
            }
            await using (var history = new NpgsqlCommand(
                """
                INSERT INTO complaint_assignment_history (
                    id, post_id, from_authority_id, to_authority_id, changed_by,
                    source, reason, assigned_at
                ) VALUES (@id, @post, @from, @target, @actor, 'authority_reassign', @reason, NOW())
                """, connection, transaction))
            {
                history.Parameters.AddWithValue("id", Guid.NewGuid());
                history.Parameters.AddWithValue("post", postId);
                history.Parameters.Add("from", NpgsqlDbType.Uuid).Value = (object?)fromAuthorityId ?? DBNull.Value;
                history.Parameters.AddWithValue("target", request.AuthorityId);
                history.Parameters.AddWithValue("actor", user.Id);
                history.Parameters.AddWithValue("reason", reason);
                await history.ExecuteNonQueryAsync(cancellationToken);
            }
            await using (var notification = new NpgsqlCommand(
                """
                INSERT INTO authority_notifications (id, authority_id, post_id, notification_type)
                VALUES (@id, @target, @post, 'new_complaint')
                ON CONFLICT (authority_id, post_id, notification_type)
                DO UPDATE SET read_at = NULL, created_at = NOW()
                """, connection, transaction))
            {
                notification.Parameters.AddWithValue("id", Guid.NewGuid());
                notification.Parameters.AddWithValue("target", request.AuthorityId);
                notification.Parameters.AddWithValue("post", postId);
                await notification.ExecuteNonQueryAsync(cancellationToken);
            }
            await using (var action = new NpgsqlCommand(
                """
                INSERT INTO complaint_action_history (id, post_id, actor_id, action_type, old_value, new_value, note)
                VALUES (@id, @post, @actor, 'assignment_changed', @from, @target, @reason)
                """, connection, transaction))
            {
                action.Parameters.AddWithValue("id", Guid.NewGuid());
                action.Parameters.AddWithValue("post", postId);
                action.Parameters.AddWithValue("actor", user.Id);
                action.Parameters.AddWithValue("from", fromAuthorityId?.ToString() ?? "unassigned");
                action.Parameters.AddWithValue("target", request.AuthorityId.ToString());
                action.Parameters.AddWithValue("reason", reason);
                await action.ExecuteNonQueryAsync(cancellationToken);
            }
            await transaction.CommitAsync(cancellationToken);
            return Results.NoContent();
        });

        app.MapGet("/api/v1/authority/complaints", async (
            string? status,
            string? queue,
            HttpContext context,
            NpgsqlDataSource source,
            CancellationToken cancellationToken) =>
        {
            var user = context.User();
            if (user is null) return Results.Unauthorized();
            if (user.Role is not ("authority" or "admin")) return ApiResults.Forbidden();
            var queueType = string.IsNullOrWhiteSpace(queue) ? "assigned" : queue.Trim().ToLowerInvariant();
            if (queueType is not ("assigned" or "oversight" or "escalated"))
                return Results.BadRequest(new
                {
                    error = "Queue must be assigned, oversight, or escalated."
                });
            await using var connection = await source.OpenConnectionAsync(cancellationToken);
            await using var command = new NpgsqlCommand(
                """
                SELECT p.id, p.title, p.body, p.category, p.status, p.created_at,
                       COALESCE(engagement.total, 0) AS engagement,
                       p.is_urgent, p.is_sensitive, current_assignment.assigned_at,
                       last_update.updated_at,
                       COALESCE(escalated.is_escalated, FALSE) AS is_escalated,
                       campussync_can_update_complaint(@authority, @role, p.id) AS can_update,
                       campussync_can_merge_complaint(@authority, @role, p.id) AS can_merge,
                       (@role = 'admin' OR campussync_authority_grant_matches(
                           @authority, 'complaint.reassign_department', p.id
                       )) AS can_reassign,
                       p.priority,
                       current_assignment.handler_account_id,
                       handler.display_name,
                       COALESCE(owner_authority.is_team, FALSE) AS is_team_queue
                  FROM posts p
                  LEFT JOIN authority_assignments current_assignment ON current_assignment.post_id = p.id
                  LEFT JOIN authority_accounts owner_authority
                    ON owner_authority.account_id = current_assignment.authority_id
                  LEFT JOIN accounts handler ON handler.id = current_assignment.handler_account_id
                  LEFT JOIN LATERAL (
                      SELECT (SELECT count(*) FROM post_interactions i WHERE i.post_id = p.id)
                           + (SELECT count(*) FROM post_comments c WHERE c.post_id = p.id) AS total
                  ) engagement ON TRUE
                  LEFT JOIN LATERAL (
                      SELECT max(cu.created_at) AS updated_at
                        FROM complaint_updates cu
                       WHERE cu.post_id = p.id
                         AND (cu.author_id = current_assignment.authority_id OR EXISTS (
                             SELECT 1 FROM authority_team_memberships tm
                              WHERE tm.team_account_id = current_assignment.authority_id
                                AND tm.member_account_id = cu.author_id
                         ))
                        AND NOT cu.is_internal
                        AND cu.created_at >= current_assignment.assigned_at
                  ) last_update ON TRUE
                  LEFT JOIN LATERAL (
                      SELECT TRUE AS is_escalated
                        FROM complaint_escalations ce
                       WHERE ce.post_id = p.id
                         AND ce.to_authority_id = current_assignment.authority_id
                       LIMIT 1
                  ) escalated ON TRUE
                 WHERE p.post_type = 'complaint'
                   AND NOT p.is_removed AND NOT p.is_deleted_by_author
                   AND campussync_can_view_authority_queue(
                       @authority, @role, @queue, p.id,
                       current_assignment.authority_id,
                       COALESCE(escalated.is_escalated, FALSE)
                   )
                   AND (@status IS NULL OR p.status = @status)
                 ORDER BY p.is_urgent DESC,
                          escalated.is_escalated DESC NULLS LAST,
                          CASE p.priority
                              WHEN 'high' THEN 3
                              WHEN 'medium' THEN 2
                              ELSE 1
                          END DESC,
                          CASE WHEN last_update.updated_at IS NULL THEN 0 ELSE 1 END,
                          COALESCE(last_update.updated_at, current_assignment.assigned_at, p.created_at),
                          p.severity_count DESC, p.comments_count DESC, p.created_at DESC
                 LIMIT 200
                """,
                connection);
            BindAuthorityComplaintsParameters(command, user.Id, user.Role, queueType, status);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            var complaints = new List<object>();
            while (await reader.ReadAsync(cancellationToken))
            {
                complaints.Add(new
                {
                    id = reader.GetGuid(0),
                    title = reader.GetString(1),
                    body = reader.GetString(2),
                    category = reader.GetString(3),
                    status = reader.GetString(4),
                    createdAt = reader.GetDateTime(5),
                    interactions = reader.GetInt64(6),
                    urgent = reader.GetBoolean(7),
                    sensitive = reader.GetBoolean(8),
                    assignedAt = reader.IsDBNull(9) ? (DateTime?)null : reader.GetDateTime(9),
                    lastAuthorityUpdateAt = reader.IsDBNull(10)
                        ? (DateTime?)null
                        : reader.GetDateTime(10),
                    isEscalated = reader.GetBoolean(11),
                    canUpdate = reader.GetBoolean(12),
                    canMerge = reader.GetBoolean(13),
                    canReassign = reader.GetBoolean(14),
                    priority = reader.GetString(15),
                    handlerId = reader.IsDBNull(16) ? (Guid?)null : reader.GetGuid(16),
                    handlerName = reader.IsDBNull(17) ? null : reader.GetString(17),
                    isTeamQueue = reader.GetBoolean(18),
                    canClaim = reader.GetBoolean(18) &&
                        reader.IsDBNull(16) &&
                        reader.GetBoolean(12),
                    isCurrentHandler = !reader.IsDBNull(16) && reader.GetGuid(16) == user.Id
                });
            }
            return Results.Ok(complaints);
        });

        app.MapPost("/api/v1/authority/complaints/{postId:guid}/claim", async (
            Guid postId,
            AuthorityClaimRequest request,
            HttpContext context,
            NpgsqlDataSource source,
            CancellationToken cancellationToken) =>
        {
            var user = context.User();
            if (user is null) return Results.Unauthorized();
            if (user.Role != "authority") return ApiResults.Forbidden();
            await using var connection = await source.OpenConnectionAsync(cancellationToken);
            await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
            await using var command = new NpgsqlCommand(
                request.Claim
                    ? """
                      UPDATE authority_assignments assignment
                         SET handler_account_id = @actor
                        FROM authority_accounts team
                       WHERE assignment.post_id = @post
                         AND team.account_id = assignment.authority_id AND team.is_team
                         AND (assignment.handler_account_id IS NULL OR assignment.handler_account_id = @actor)
                         AND EXISTS (
                             SELECT 1 FROM authority_team_memberships tm
                              WHERE tm.team_account_id = team.account_id
                                AND tm.member_account_id = @actor
                         )
                         AND campussync_can_update_complaint(@actor, 'authority', assignment.post_id)
                      """
                    : """
                      UPDATE authority_assignments assignment
                         SET handler_account_id = NULL
                        FROM authority_accounts team
                       WHERE assignment.post_id = @post
                         AND team.account_id = assignment.authority_id AND team.is_team
                         AND assignment.handler_account_id = @actor
                         AND EXISTS (
                             SELECT 1 FROM authority_team_memberships tm
                              WHERE tm.team_account_id = team.account_id
                                AND tm.member_account_id = @actor
                         )
                      """,
                connection,
                transaction);
            command.Parameters.AddWithValue("post", postId);
            command.Parameters.AddWithValue("actor", user.Id);
            if (await command.ExecuteNonQueryAsync(cancellationToken) == 0)
            {
                await transaction.RollbackAsync(cancellationToken);
                return Results.Conflict(new { error = "This complaint is not available to claim, or another team member is handling it." });
            }
            await using var history = new NpgsqlCommand(
                """
                INSERT INTO complaint_action_history (
                    id, post_id, actor_id, action_type, note
                )
                SELECT @id, @post, @actor, @action,
                       CASE WHEN @claim THEN 'Team handling claimed.' ELSE 'Team handling released.' END
                 WHERE EXISTS (SELECT 1 FROM posts WHERE id = @post AND post_type = 'complaint')
                """, connection, transaction);
            history.Parameters.AddWithValue("id", Guid.NewGuid());
            history.Parameters.AddWithValue("post", postId);
            history.Parameters.AddWithValue("actor", user.Id);
            history.Parameters.AddWithValue("action", request.Claim ? "handler_claimed" : "handler_released");
            history.Parameters.AddWithValue("claim", request.Claim);
            await history.ExecuteNonQueryAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return Results.NoContent();
        });

        app.MapPost("/api/v1/authority/complaints/{postId:guid}/update", async (
            Guid postId,
            ComplaintUpdateRequest request,
            HttpContext context,
            NpgsqlDataSource source,
            CancellationToken cancellationToken) =>
        {
            var user = context.User();
            if (user is null) return Results.Unauthorized();
            if (user.Role is not ("authority" or "admin")) return ApiResults.Forbidden();
            if (string.IsNullOrWhiteSpace(request.Body) ||
                request.Body.Length > 4000)
            {
                return Results.BadRequest(new
                {
                    error = "Provide an update or internal note of at most 4000 characters."
                });
            }
            var requestedStatus = request.Status?.Trim().ToLowerInvariant();
            if (!request.IsInternal && requestedStatus is not ("working" or "awaiting_student" or "resolved"))
            {
                return Results.BadRequest(new
                {
                    error = "Choose working, awaiting student, or resolved for a public update."
                });
            }
            if (request.IsInternal && request.MediaIds is { Count: > 0 })
                return Results.BadRequest(new { error = "Internal notes cannot include public media attachments." });

            await using var connection = await source.OpenConnectionAsync(cancellationToken);
            await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
            await using var target = new NpgsqlCommand(
                """
                SELECT p.author_id, p.merged_group_id, p.status
                  FROM posts p
                 WHERE p.id = @post AND p.post_type = 'complaint'
                   AND campussync_can_update_complaint(@authority, @role, p.id)
                 FOR UPDATE
                """,
                connection,
                transaction);
            target.Parameters.AddWithValue("post", postId);
            target.Parameters.AddWithValue("role", user.Role);
            target.Parameters.AddWithValue("authority", user.Id);
            await using var reader = await target.ExecuteReaderAsync(cancellationToken);
            if (!await reader.ReadAsync(cancellationToken)) return Results.NotFound();
            var studentId = reader.IsDBNull(0) ? (Guid?)null : reader.GetGuid(0);
            var groupId = reader.IsDBNull(1) ? (Guid?)null : reader.GetGuid(1);
            var previousStatus = reader.GetString(2);
            await reader.CloseAsync();
            var nextStatus = request.IsInternal ? previousStatus : requestedStatus!;
            if (previousStatus == "resolved")
            {
                return Results.Conflict(new
                {
                    error = "A resolved complaint can only be reopened by its author or an administrator."
                });
            }

            if (!request.IsInternal && groupId is Guid mergedGroup)
            {
                await using var updateGroup = new NpgsqlCommand(
                    "UPDATE complaint_groups SET status = @status WHERE id = @group",
                    connection,
                    transaction);
                updateGroup.Parameters.AddWithValue("status", nextStatus);
                updateGroup.Parameters.AddWithValue("group", mergedGroup);
                await updateGroup.ExecuteNonQueryAsync(cancellationToken);

                await using var updateGroupPosts = new NpgsqlCommand(
                    """
                    UPDATE posts
                       SET status = @status,
                           resolved_at = CASE WHEN @status = 'resolved' THEN NOW() ELSE NULL END,
                           updated_at = NOW()
                     WHERE merged_group_id = @group
                    """,
                    connection,
                    transaction);
                updateGroupPosts.Parameters.AddWithValue("status", nextStatus);
                updateGroupPosts.Parameters.AddWithValue("group", mergedGroup);
                await updateGroupPosts.ExecuteNonQueryAsync(cancellationToken);
            }
            else if (!request.IsInternal)
            {
                await using var updatePost = new NpgsqlCommand(
                    """
                    UPDATE posts
                       SET status = @status,
                           resolved_at = CASE WHEN @status = 'resolved' THEN NOW() ELSE NULL END,
                           updated_at = NOW()
                     WHERE id = @post
                    """,
                    connection,
                    transaction);
                updatePost.Parameters.AddWithValue("status", nextStatus);
                updatePost.Parameters.AddWithValue("post", postId);
                await updatePost.ExecuteNonQueryAsync(cancellationToken);
            }

            var memberIds = new List<Guid> { postId };
            if (groupId is Guid currentGroup)
            {
                await using var membersQuery = new NpgsqlCommand(
                    "SELECT post_id FROM complaint_group_members WHERE group_id = @group",
                    connection,
                    transaction);
                membersQuery.Parameters.AddWithValue("group", currentGroup);
                await using var membersReader = await membersQuery.ExecuteReaderAsync(cancellationToken);
                while (await membersReader.ReadAsync(cancellationToken))
                    memberIds.Add(membersReader.GetGuid(0));
                await membersReader.CloseAsync();
            }
            memberIds = memberIds.Distinct().ToList();
            if (request.IsInternal)
            {
                await using var noteHistory = new NpgsqlCommand(
                    """
                    INSERT INTO complaint_action_history (
                        id, post_id, actor_id, action_type, note
                    ) VALUES (@id, @post, @actor, 'internal_note', @note)
                    """,
                    connection,
                    transaction);
                noteHistory.Parameters.AddWithValue("id", Guid.NewGuid());
                noteHistory.Parameters.AddWithValue("post", postId);
                noteHistory.Parameters.AddWithValue("actor", user.Id);
                noteHistory.Parameters.AddWithValue("note", request.Body.Trim());
                await noteHistory.ExecuteNonQueryAsync(cancellationToken);
            }
            else if (previousStatus != nextStatus)
            {
                foreach (var memberId in memberIds)
                {
                    await using var statusHistory = new NpgsqlCommand(
                        """
                        INSERT INTO complaint_action_history (
                            id, post_id, actor_id, action_type, old_value, new_value, note
                        )
                        VALUES (@id, @post, @actor, 'status_changed', @old, @new, @note)
                        """,
                        connection,
                        transaction);
                    statusHistory.Parameters.AddWithValue("id", Guid.NewGuid());
                    statusHistory.Parameters.AddWithValue("post", memberId);
                    statusHistory.Parameters.AddWithValue("actor", user.Id);
                    statusHistory.Parameters.AddWithValue("old", previousStatus);
                    statusHistory.Parameters.AddWithValue("new", nextStatus);
                    statusHistory.Parameters.AddWithValue("note", request.Body.Trim());
                    await statusHistory.ExecuteNonQueryAsync(cancellationToken);
                }
            }
            var groupMaterialShareable = false;
            if (!request.IsInternal && groupId is Guid sharedGroup)
            {
                await using var shareableGroup = new NpgsqlCommand(
                    "SELECT campussync_can_share_group_resolution(@group)",
                    connection,
                    transaction);
                shareableGroup.Parameters.AddWithValue("group", sharedGroup);
                groupMaterialShareable =
                    (bool)(await shareableGroup.ExecuteScalarAsync(cancellationToken) ?? false);
            }

            if (!request.IsInternal && request.MediaIds is { Count: > 0 })
            {
                if (request.MediaIds.Count > 8)
                    return Results.BadRequest(new { error = "An update can include up to 8 media files." });
                var mediaTargets = groupMaterialShareable
                    ? memberIds
                    : new List<Guid> { postId };
                var mediaIsGroupShared = groupMaterialShareable && mediaTargets.Count > 1;
                foreach (var memberId in mediaTargets)
                {
                    if (!await AttachMediaAsync(
                            connection, transaction, user.Id, memberId, request.MediaIds,
                            "resolution", mediaIsGroupShared, cancellationToken))
                    {
                        return Results.BadRequest(new { error = "One or more media files are unavailable." });
                    }
                }
            }

            var updateTargets = !request.IsInternal && groupMaterialShareable
                ? memberIds
                : new List<Guid> { postId };
            foreach (var memberId in updateTargets)
            {
                await using (var update = new NpgsqlCommand(
                    """
                    INSERT INTO complaint_updates (
                        id, post_id, author_id, body, is_group_shared, is_internal
                    )
                    VALUES (@id, @post, @author, @body, @shared, @internal)
                    """,
                    connection,
                    transaction))
                {
                    update.Parameters.AddWithValue("id", Guid.NewGuid());
                    update.Parameters.AddWithValue("post", memberId);
                    update.Parameters.AddWithValue("author", user.Id);
                    update.Parameters.AddWithValue("body", request.Body.Trim());
                    update.Parameters.AddWithValue("shared", groupMaterialShareable);
                    update.Parameters.AddWithValue("internal", request.IsInternal);
                    await update.ExecuteNonQueryAsync(cancellationToken);
                }
            }

            if (!request.IsInternal)
            foreach (var memberId in memberIds)
            {
                await using var studentNotification = new NpgsqlCommand(
                    """
                    INSERT INTO user_notifications (
                        id, account_id, post_id, notification_type, body
                    )
                    SELECT @id, author_id, @post, 'complaint_update', @body
                      FROM posts WHERE id = @post AND author_id IS NOT NULL
                    ON CONFLICT DO NOTHING
                    """,
                    connection,
                    transaction);
                studentNotification.Parameters.AddWithValue("id", Guid.NewGuid());
                studentNotification.Parameters.AddWithValue("post", memberId);
                studentNotification.Parameters.AddWithValue(
                    "body",
                    $"Your complaint status is now {nextStatus}.");
                await studentNotification.ExecuteNonQueryAsync(cancellationToken);
            }
            await transaction.CommitAsync(cancellationToken);
            return Results.Ok(new { postId, status = nextStatus, studentId, isInternal = request.IsInternal });
        });

        app.MapPost("/api/v1/posts/{postId:guid}/reopen", async (
            Guid postId,
            ComplaintReopenRequest request,
            HttpContext context,
            NpgsqlDataSource source,
            CancellationToken cancellationToken) =>
        {
            var user = context.User();
            if (user is null) return Results.Unauthorized();
            if (user.Role is not ("student" or "admin")) return ApiResults.Forbidden();
            if (string.IsNullOrWhiteSpace(request.Reason))
                return Results.BadRequest(new
                {
                    error = "Explain why the complaint needs more work (10 to 1000 characters)."
                });
            var reason = request.Reason.Trim();
            if (reason.Length is < 10 or > 1000)
            {
                return Results.BadRequest(new
                {
                    error = "Explain why the complaint needs more work (10 to 1000 characters)."
                });
            }

            await using var connection = await source.OpenConnectionAsync(cancellationToken);
            await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
            await using var target = new NpgsqlCommand(
                """
                SELECT author_id, merged_group_id, status, resolved_at
                  FROM posts
                 WHERE id = @post AND post_type = 'complaint'
                 FOR UPDATE
                """,
                connection,
                transaction);
            target.Parameters.AddWithValue("post", postId);
            await using var reader = await target.ExecuteReaderAsync(cancellationToken);
            if (!await reader.ReadAsync(cancellationToken)) return Results.NotFound();
            var authorId = reader.IsDBNull(0) ? (Guid?)null : reader.GetGuid(0);
            var groupId = reader.IsDBNull(1) ? (Guid?)null : reader.GetGuid(1);
            var status = reader.GetString(2);
            var resolvedAt = reader.IsDBNull(3) ? (DateTime?)null : reader.GetDateTime(3);
            await reader.CloseAsync();

            if (user.Role == "student" && authorId != user.Id) return Results.NotFound();
            if (status != "resolved")
            {
                return Results.Conflict(new
                {
                    error = "Only a resolved complaint can be reopened."
                });
            }
            if (user.Role != "admin" &&
                (resolvedAt is null || resolvedAt < DateTime.UtcNow.AddDays(-7)))
            {
                return Results.Conflict(new
                {
                    error = "The author can reopen a complaint within seven days of resolution. Contact an administrator after that."
                });
            }

            var memberIds = new List<Guid> { postId };
            if (groupId is Guid mergedGroupId)
            {
                await using var members = new NpgsqlCommand(
                    "SELECT post_id FROM complaint_group_members WHERE group_id = @group",
                    connection,
                    transaction);
                members.Parameters.AddWithValue("group", mergedGroupId);
                await using var membersReader = await members.ExecuteReaderAsync(cancellationToken);
                while (await membersReader.ReadAsync(cancellationToken))
                    memberIds.Add(membersReader.GetGuid(0));
                await membersReader.CloseAsync();
                memberIds = memberIds.Distinct().ToList();

                await using var updateGroup = new NpgsqlCommand(
                    "UPDATE complaint_groups SET status = 'working' WHERE id = @group",
                    connection,
                    transaction);
                updateGroup.Parameters.AddWithValue("group", mergedGroupId);
                await updateGroup.ExecuteNonQueryAsync(cancellationToken);

                await using var updatePosts = new NpgsqlCommand(
                    """
                    UPDATE posts
                       SET status = 'working', resolved_at = NULL, updated_at = NOW()
                     WHERE merged_group_id = @group
                    """,
                    connection,
                    transaction);
                updatePosts.Parameters.AddWithValue("group", mergedGroupId);
                await updatePosts.ExecuteNonQueryAsync(cancellationToken);
            }
            else
            {
                await using var updatePost = new NpgsqlCommand(
                    """
                    UPDATE posts
                       SET status = 'working', resolved_at = NULL, updated_at = NOW()
                     WHERE id = @post
                    """,
                    connection,
                    transaction);
                updatePost.Parameters.AddWithValue("post", postId);
                await updatePost.ExecuteNonQueryAsync(cancellationToken);
            }

            foreach (var memberId in memberIds)
            {
                await using (var history = new NpgsqlCommand(
                    """
                    INSERT INTO complaint_action_history (
                        id, post_id, actor_id, action_type, old_value, new_value, note
                    )
                    VALUES (@id, @post, @actor, 'reopened', 'resolved', 'working', @reason)
                    """,
                    connection,
                    transaction))
                {
                    history.Parameters.AddWithValue("id", Guid.NewGuid());
                    history.Parameters.AddWithValue("post", memberId);
                    history.Parameters.AddWithValue("actor", user.Id);
                    history.Parameters.AddWithValue("reason", reason);
                    await history.ExecuteNonQueryAsync(cancellationToken);
                }

                await using (var studentNotification = new NpgsqlCommand(
                    """
                    INSERT INTO user_notifications (
                        id, account_id, post_id, notification_type, body
                    )
                    SELECT @id, author_id, @post, 'complaint_update', @body
                      FROM posts
                     WHERE id = @post AND author_id IS NOT NULL AND author_id <> @actor
                    """,
                    connection,
                    transaction))
                {
                    studentNotification.Parameters.AddWithValue("id", Guid.NewGuid());
                    studentNotification.Parameters.AddWithValue("post", memberId);
                    studentNotification.Parameters.AddWithValue("actor", user.Id);
                    studentNotification.Parameters.AddWithValue(
                        "body",
                        user.Role == "admin"
                            ? "An administrator reopened this complaint."
                            : "A complaint author reopened this shared issue.");
                    await studentNotification.ExecuteNonQueryAsync(cancellationToken);
                }

                await using var authorityNotification = new NpgsqlCommand(
                    """
                    INSERT INTO authority_notifications (
                        id, authority_id, post_id, notification_type
                    )
                    SELECT gen_random_uuid(), recipients.authority_id, @post,
                           recipients.notification_type
                      FROM (
                          SELECT authority_id, 'complaint_reopened'::text AS notification_type
                            FROM authority_assignments
                           WHERE post_id = @post
                          UNION
                          SELECT tag.authority_id, 'tagged_reopened'::text AS notification_type
                            FROM post_authority_tags tag
                           WHERE tag.post_id = @post
                             AND NOT EXISTS (
                                 SELECT 1 FROM authority_assignments assigned
                                  WHERE assigned.post_id = tag.post_id
                                    AND assigned.authority_id = tag.authority_id
                             )
                      ) recipients
                    ON CONFLICT (authority_id, post_id, notification_type)
                    DO UPDATE SET read_at = NULL, created_at = NOW()
                    """,
                    connection,
                    transaction);
                authorityNotification.Parameters.AddWithValue("post", memberId);
                await authorityNotification.ExecuteNonQueryAsync(cancellationToken);
            }

            await transaction.CommitAsync(cancellationToken);
            return Results.Ok(new { postId, status = "working" });
        });

        app.MapPost("/api/v1/posts/{postId:guid}/rate-authority", async (
            Guid postId,
            RatingRequest request,
            HttpContext context,
            NpgsqlDataSource source,
            CancellationToken cancellationToken) =>
        {
            var user = context.User();
            if (user is null) return Results.Unauthorized();
            if (user.Role != "student" || request.Score is < 1 or > 5)
                return Results.BadRequest(new { error = "Students can rate an authority from 1 through 5." });
            await using var connection = await source.OpenConnectionAsync(cancellationToken);
            await using var command = new NpgsqlCommand(
                """
                INSERT INTO authority_ratings (id, post_id, student_id, authority_id, score)
                SELECT @id, p.id, @student, @authority, @score
                  FROM posts p
                 WHERE p.id = @post
                   AND campussync_can_rate_complaint(@student, p.id, @authority)
                ON CONFLICT (post_id, student_id, authority_id)
                DO UPDATE SET score = EXCLUDED.score, created_at = NOW()
                """,
                connection);
            command.Parameters.AddWithValue("id", Guid.NewGuid());
            command.Parameters.AddWithValue("post", postId);
            command.Parameters.AddWithValue("student", user.Id);
            command.Parameters.AddWithValue("authority", request.AuthorityId);
            command.Parameters.AddWithValue("score", request.Score);
            if (await command.ExecuteNonQueryAsync(cancellationToken) == 0)
                return Results.Conflict(new { error = "Ratings are available after an assigned complaint is resolved." });
            return Results.NoContent();
        });

        app.MapGet("/api/v1/authority/leaderboard", async (
            HttpContext context,
            NpgsqlDataSource source,
            CancellationToken cancellationToken) =>
        {
            var user = context.User();
            if (user is null) return Results.Unauthorized();
            if (user.Role is not ("admin" or "authority") ||
                (user.Role != "admin" && !user.HasPermission("leaderboard.view")))
                return ApiResults.Forbidden();
            await using var connection = await source.OpenConnectionAsync(cancellationToken);
            await using var command = new NpgsqlCommand(
                """
                SELECT a.id, a.display_name, aa.department_name,
                       COALESCE(avg(r.score), 0)::numeric(3,2) AS average_rating,
                       count(r.id)::int AS rating_count
                  FROM authority_accounts aa
                  JOIN accounts a ON a.id = aa.account_id
                  LEFT JOIN authority_ratings r ON r.authority_id = a.id
                 GROUP BY a.id, a.display_name, aa.department_name
                 ORDER BY average_rating DESC, rating_count DESC, a.display_name
                """,
                connection);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            var rows = new List<object>();
            while (await reader.ReadAsync(cancellationToken))
            {
                rows.Add(new
                {
                    id = reader.GetGuid(0),
                    name = reader.GetString(1),
                    department = reader.GetString(2),
                    averageRating = reader.GetDecimal(3),
                    ratings = reader.GetInt32(4)
                });
            }
            return Results.Ok(rows);
        });
    }

    internal static async Task<bool> CanSeePostAsync(
        NpgsqlConnection connection,
        ApiUser? user,
        Guid postId,
        CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand(
            """
            SELECT EXISTS (
                SELECT 1 FROM posts p
                 WHERE p.id = @post
                   AND campussync_can_view_post(@user_id, @role, p.id)
            )
            """,
            connection);
        command.Parameters.Add("post", NpgsqlDbType.Uuid).Value = postId;
        command.Parameters.Add("user_id", NpgsqlDbType.Uuid).Value =
            user?.Id is Guid userId ? userId : DBNull.Value;
        command.Parameters.AddWithValue("role", user?.Role ?? "");
        return (bool)(await command.ExecuteScalarAsync(cancellationToken) ?? false);
    }

    internal static bool HasValidSignature(string contentType, byte[] bytes, int length) =>
        contentType switch
        {
            "image/jpeg" => length >= 3 && bytes[0] == 0xFF && bytes[1] == 0xD8 && bytes[2] == 0xFF,
            "image/png" => length >= 8 &&
                bytes.AsSpan(0, 8).SequenceEqual(
                    new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A }),
            "image/webp" => length >= 12 &&
                Encoding.ASCII.GetString(bytes, 0, 4) == "RIFF" &&
                Encoding.ASCII.GetString(bytes, 8, 4) == "WEBP",
            "video/mp4" or "video/quicktime" => length >= 12 &&
                Encoding.ASCII.GetString(bytes, 4, 4) == "ftyp",
            _ => false
        };

    private static async Task<bool> AttachMediaAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        Guid ownerId,
        Guid postId,
        IReadOnlyList<Guid> mediaIds,
        string kind,
        bool isGroupShared,
        CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand(
            """
            SELECT count(*) FROM media_assets
             WHERE owner_id = @owner AND id = ANY(@ids)
            """,
            connection,
            transaction);
        command.Parameters.AddWithValue("owner", ownerId);
        command.Parameters.AddWithValue("ids", mediaIds.ToArray());
        var owned = (long)(await command.ExecuteScalarAsync(cancellationToken)
            ?? throw new InvalidOperationException("Could not validate media attachments."));
        if (owned != mediaIds.Count) return false;

        await using var insert = new NpgsqlCommand(
            """
            INSERT INTO post_media (
                post_id, media_id, media_kind, ordinal, is_group_shared
            )
            SELECT @post, item, @kind, ordinality::int, @is_group_shared
              FROM unnest(@ids) WITH ORDINALITY AS media(item, ordinality)
            """,
            connection,
            transaction);
        insert.Parameters.AddWithValue("post", postId);
        insert.Parameters.AddWithValue("kind", kind);
        insert.Parameters.AddWithValue("is_group_shared", isGroupShared);
        insert.Parameters.AddWithValue("ids", mediaIds.ToArray());
        await insert.ExecuteNonQueryAsync(cancellationToken);
        return true;
    }

    internal static async Task AddGroupMemberAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        Guid groupId,
        Guid postId,
        CancellationToken cancellationToken)
    {
        await using var member = new NpgsqlCommand(
            "INSERT INTO complaint_group_members (group_id, post_id) VALUES (@group, @post) ON CONFLICT DO NOTHING",
            connection,
            transaction);
        member.Parameters.AddWithValue("group", groupId);
        member.Parameters.AddWithValue("post", postId);
        await member.ExecuteNonQueryAsync(cancellationToken);
    }

    private static async Task<IResult> GetAccountConnectionsAsync(
        Guid accountId,
        bool followers,
        NpgsqlDataSource source,
        CancellationToken cancellationToken)
    {
        var relationshipColumn = followers ? "f.followed_id" : "f.follower_id";
        var accountColumn = followers ? "f.follower_id" : "f.followed_id";
        await using var connection = await source.OpenConnectionAsync(cancellationToken);
        await using var command = new NpgsqlCommand(
            $"""
            SELECT a.id, a.username, a.display_name, a.department_name,
                   a.avatar_url, a.role
              FROM follows f
              JOIN accounts a ON a.id = {accountColumn}
             WHERE {relationshipColumn} = @account
               AND a.is_verified AND NOT a.is_blocked
               AND (a.banned_until IS NULL OR a.banned_until <= NOW())
             ORDER BY f.created_at DESC
             LIMIT 200
            """,
            connection);
        command.Parameters.AddWithValue("account", accountId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        var accounts = new List<object>();
        while (await reader.ReadAsync(cancellationToken))
        {
            accounts.Add(new
            {
                id = reader.GetGuid(0),
                username = reader.GetString(1),
                displayName = reader.GetString(2),
                department = reader.GetString(3),
                avatarUrl = reader.IsDBNull(4) ? null : reader.GetString(4),
                role = reader.GetString(5)
            });
        }
        return Results.Ok(accounts);
    }

    private sealed record FeedCursor(
        DateTime SavedAt,
        bool IsOfficial,
        int Priority,
        int AuthorityLevel,
        DateTime CreatedAt,
        Guid Id);

    private static string EncodeFeedCursor(FeedCursor cursor) =>
        Convert.ToBase64String(JsonSerializer.SerializeToUtf8Bytes(cursor))
            .TrimEnd('=')
            .Replace('+', '-')
            .Replace('/', '_');

    private static FeedCursor DecodeFeedCursor(string encoded)
    {
        var value = encoded.Replace('-', '+').Replace('_', '/');
        value += new string('=', (4 - value.Length % 4) % 4);
        return JsonSerializer.Deserialize<FeedCursor>(Convert.FromBase64String(value))
            ?? throw new InvalidDataException("Cursor payload is empty.");
    }

    internal static void BindAuthorityComplaintsParameters(
        NpgsqlCommand command,
        Guid authorityId,
        string role,
        string queueType,
        string? status)
    {
        command.Parameters.AddWithValue("role", role);
        command.Parameters.AddWithValue("authority", authorityId);
        command.Parameters.AddWithValue("queue", queueType);
        command.Parameters.Add("status", NpgsqlDbType.Text).Value =
            (object?)NormalizeFilter(status) ?? DBNull.Value;
    }

    private static string? NormalizeFilter(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim().ToLowerInvariant();
}
