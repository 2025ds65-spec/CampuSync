using Npgsql;

namespace CampusSync.Api;

internal static class SocietyEndpoints
{
    public static void MapSocietyEndpoints(this WebApplication app)
    {
        app.MapGet("/api/v1/me/societies", async (
            HttpContext context,
            NpgsqlDataSource source,
            CancellationToken cancellationToken) =>
        {
            var user = context.User();
            if (user is null) return Results.Unauthorized();
            await using var connection = await source.OpenConnectionAsync(cancellationToken);
            await using var command = new NpgsqlCommand(
                """
                SELECT a.id, a.display_name, a.username, a.department_name,
                       sp.slug, sp.society_type, sp.description, sp.website_url,
                       sp.status, membership.member_role
                  FROM society_memberships membership
                  JOIN society_profiles sp ON sp.account_id = membership.society_account_id
                  JOIN accounts a ON a.id = sp.account_id
                 WHERE membership.member_account_id = @actor
                   AND membership.is_active AND sp.status = 'active'
                   AND a.is_verified AND NOT a.is_blocked
                 ORDER BY a.display_name
                """, connection);
            command.Parameters.AddWithValue("actor", user.Id);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            var societies = new List<object>();
            while (await reader.ReadAsync(cancellationToken))
                societies.Add(new
                {
                    id = reader.GetGuid(0),
                    displayName = reader.GetString(1),
                    username = reader.GetString(2),
                    department = reader.GetString(3),
                    slug = reader.GetString(4),
                    societyType = reader.GetString(5),
                    description = reader.GetString(6),
                    websiteUrl = reader.IsDBNull(7) ? null : reader.GetString(7),
                    status = reader.GetString(8),
                    memberRole = reader.GetString(9)
                });
            return Results.Ok(societies);
        });

        app.MapGet("/api/v1/societies/{societyId:guid}/dashboard", async (
            Guid societyId,
            HttpContext context,
            NpgsqlDataSource source,
            CancellationToken cancellationToken) =>
        {
            var user = context.User();
            if (user is null) return Results.Unauthorized();
            await using var connection = await source.OpenConnectionAsync(cancellationToken);
            await using var allowed = new NpgsqlCommand(
                """
                SELECT EXISTS (
                    SELECT 1 FROM society_memberships membership
                    JOIN society_profiles profile ON profile.account_id = membership.society_account_id
                     WHERE membership.society_account_id = @society
                       AND membership.member_account_id = @actor AND membership.is_active
                       AND profile.status = 'active'
                ) OR @role = 'admin'
                """, connection);
            allowed.Parameters.AddWithValue("society", societyId);
            allowed.Parameters.AddWithValue("actor", user.Id);
            allowed.Parameters.AddWithValue("role", user.Role);
            if (!(bool)(await allowed.ExecuteScalarAsync(cancellationToken) ?? false))
                return Results.NotFound();

            await using var command = new NpgsqlCommand(
                """
                SELECT p.id, p.title, p.body, p.post_type, p.status, p.created_at,
                       p.visibility, ed.venue, ed.starts_at, ed.ends_at, ed.category,
                       ed.event_status, es.approval_status,
                       (SELECT count(*) FROM event_rsvps rsvp WHERE rsvp.post_id = p.id),
                       (SELECT count(*) FROM event_subscriptions sub WHERE sub.post_id = p.id)
                  FROM posts p
                  LEFT JOIN event_submissions es ON es.post_id = p.id
                  LEFT JOIN event_details ed ON ed.post_id = p.id
                 WHERE p.author_id = @society
                   AND p.post_type IN ('event', 'society_update')
                 ORDER BY p.created_at DESC LIMIT 100
                """, connection);
            command.Parameters.AddWithValue("society", societyId);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            var posts = new List<object>();
            while (await reader.ReadAsync(cancellationToken))
                posts.Add(new
                {
                    id = reader.GetGuid(0),
                    title = reader.GetString(1),
                    body = reader.GetString(2),
                    type = reader.GetString(3),
                    status = reader.GetString(4),
                    createdAt = reader.GetDateTime(5),
                    visibility = reader.GetString(6),
                    venue = reader.IsDBNull(7) ? null : reader.GetString(7),
                    startsAt = reader.IsDBNull(8) ? (DateTime?)null : reader.GetDateTime(8),
                    endsAt = reader.IsDBNull(9) ? (DateTime?)null : reader.GetDateTime(9),
                    category = reader.IsDBNull(10) ? null : reader.GetString(10),
                    eventStatus = reader.IsDBNull(11) ? null : reader.GetString(11),
                    approvalStatus = reader.IsDBNull(12) ? null : reader.GetString(12),
                    rsvps = reader.GetInt64(13),
                    eventFollowers = reader.GetInt64(14)
                });
            return Results.Ok(posts);
        });

        app.MapPut("/api/v1/societies/{societyId:guid}/profile", async (
            Guid societyId,
            SocietyProfileRequest request,
            HttpContext context,
            NpgsqlDataSource source,
            CancellationToken cancellationToken) =>
        {
            var user = context.User();
            if (user is null) return Results.Unauthorized();
            var displayName = request.DisplayName?.Trim();
            var slug = string.IsNullOrWhiteSpace(request.Slug)
                ? null
                : request.Slug.Trim().ToLowerInvariant();
            var website = request.WebsiteUrl?.Trim();
            var contactEmail = request.ContactEmail?.Trim();
            if (string.IsNullOrWhiteSpace(displayName) || displayName.Length > 120 ||
                (request.Bio?.Length ?? 0) > 500 || (request.Description?.Length ?? 0) > 2000 ||
                (request.SocietyType?.Trim().Length ?? 0) > 80 ||
                (slug is not null && (slug.Length > 80 ||
                    !System.Text.RegularExpressions.Regex.IsMatch(slug, "^[a-z0-9]+(?:-[a-z0-9]+)*$"))) ||
                (website is not null && website.Length > 300) ||
                (contactEmail is not null && contactEmail.Length > 320))
                return Results.BadRequest(new { error = "Check the society profile fields and their length limits." });
            if (website is not null &&
                (!Uri.TryCreate(website, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https")))
                return Results.BadRequest(new { error = "Website URL must use HTTP or HTTPS." });
            if (contactEmail is not null && !System.Net.Mail.MailAddress.TryCreate(contactEmail, out _))
                return Results.BadRequest(new { error = "Enter a valid contact email." });

            await using var connection = await source.OpenConnectionAsync(cancellationToken);
            await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
            await using var authorized = new NpgsqlCommand(
                "SELECT @role = 'admin' OR campussync_society_can(@actor, @society, 'profile.edit')",
                connection, transaction);
            authorized.Parameters.AddWithValue("role", user.Role);
            authorized.Parameters.AddWithValue("actor", user.Id);
            authorized.Parameters.AddWithValue("society", societyId);
            if (!(bool)(await authorized.ExecuteScalarAsync(cancellationToken) ?? false))
                return Results.NotFound();

            if (slug is not null)
            {
                await using var duplicate = new NpgsqlCommand(
                    "SELECT EXISTS (SELECT 1 FROM society_profiles WHERE lower(slug) = lower(@slug) AND account_id <> @society)",
                    connection, transaction);
                duplicate.Parameters.AddWithValue("slug", slug);
                duplicate.Parameters.AddWithValue("society", societyId);
                if ((bool)(await duplicate.ExecuteScalarAsync(cancellationToken) ?? false))
                    return Results.Conflict(new { error = "That society profile URL is already in use." });
            }
            await using (var account = new NpgsqlCommand(
                """
                UPDATE accounts SET display_name = @name, bio = @bio
                 WHERE id = @society AND role = 'society'
                """, connection, transaction))
            {
                account.Parameters.AddWithValue("name", displayName);
                account.Parameters.AddWithValue("bio", request.Bio?.Trim() ?? "");
                account.Parameters.AddWithValue("society", societyId);
                await account.ExecuteNonQueryAsync(cancellationToken);
            }
            await using (var profile = new NpgsqlCommand(
                """
                UPDATE society_profiles
                   SET slug = COALESCE(@slug, slug),
                       society_type = COALESCE(@type, society_type),
                       description = COALESCE(@description, description),
                       website_url = @website,
                       contact_email = @contact,
                       updated_at = NOW()
                 WHERE account_id = @society
                """, connection, transaction))
            {
                profile.Parameters.AddWithValue("slug", (object?)slug ?? DBNull.Value);
                profile.Parameters.AddWithValue("type", (object?)request.SocietyType?.Trim() ?? DBNull.Value);
                profile.Parameters.AddWithValue("description", (object?)request.Description?.Trim() ?? DBNull.Value);
                profile.Parameters.AddWithValue("website", (object?)website ?? DBNull.Value);
                profile.Parameters.AddWithValue("contact", (object?)contactEmail ?? DBNull.Value);
                profile.Parameters.AddWithValue("society", societyId);
                await profile.ExecuteNonQueryAsync(cancellationToken);
            }
            await transaction.CommitAsync(cancellationToken);
            return Results.NoContent();
        });

        app.MapGet("/api/v1/societies/{societyId:guid}/members", async (
            Guid societyId,
            HttpContext context,
            NpgsqlDataSource source,
            CancellationToken cancellationToken) =>
        {
            var user = context.User();
            if (user is null) return Results.Unauthorized();
            await using var connection = await source.OpenConnectionAsync(cancellationToken);
            await using var allowed = new NpgsqlCommand(
                "SELECT @role = 'admin' OR campussync_society_can(@actor, @society, 'members.manage')",
                connection);
            allowed.Parameters.AddWithValue("role", user.Role);
            allowed.Parameters.AddWithValue("actor", user.Id);
            allowed.Parameters.AddWithValue("society", societyId);
            if (!(bool)(await allowed.ExecuteScalarAsync(cancellationToken) ?? false))
                return Results.NotFound();
            await using var command = new NpgsqlCommand(
                """
                SELECT a.id, a.display_name, a.username, membership.member_role,
                       membership.created_at
                  FROM society_memberships membership
                  JOIN accounts a ON a.id = membership.member_account_id
                 WHERE membership.society_account_id = @society AND membership.is_active
                 ORDER BY CASE membership.member_role WHEN 'owner' THEN 0 ELSE 1 END,
                          a.display_name
                """, connection);
            command.Parameters.AddWithValue("society", societyId);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            var members = new List<object>();
            while (await reader.ReadAsync(cancellationToken))
                members.Add(new
                {
                    id = reader.GetGuid(0),
                    displayName = reader.GetString(1),
                    username = reader.GetString(2),
                    role = reader.GetString(3),
                    joinedAt = reader.GetDateTime(4)
                });
            return Results.Ok(members);
        });

        app.MapPut("/api/v1/societies/{societyId:guid}/members", async (
            Guid societyId,
            SocietyMemberRequest request,
            HttpContext context,
            NpgsqlDataSource source,
            CancellationToken cancellationToken) =>
        {
            var user = context.User();
            if (user is null) return Results.Unauthorized();
            var memberRole = request.MemberRole.Trim().ToLowerInvariant();
            if (memberRole is not ("owner" or "editor" or "event_manager" or "viewer"))
                return Results.BadRequest(new { error = "Choose owner, editor, event manager, or viewer." });
            if (request.MemberAccountId == societyId)
                return Results.BadRequest(new { error = "The society identity cannot be added as a staff member again." });

            await using var connection = await source.OpenConnectionAsync(cancellationToken);
            await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
            await using var allowed = new NpgsqlCommand(
                "SELECT @role = 'admin' OR campussync_society_can(@actor, @society, 'members.manage')",
                connection, transaction);
            allowed.Parameters.AddWithValue("role", user.Role);
            allowed.Parameters.AddWithValue("actor", user.Id);
            allowed.Parameters.AddWithValue("society", societyId);
            if (!(bool)(await allowed.ExecuteScalarAsync(cancellationToken) ?? false))
                return Results.NotFound();

            await using (var lockSociety = new NpgsqlCommand(
                "SELECT 1 FROM society_profiles WHERE account_id = @society FOR UPDATE",
                connection, transaction))
            {
                lockSociety.Parameters.AddWithValue("society", societyId);
                if (await lockSociety.ExecuteScalarAsync(cancellationToken) is null)
                    return Results.NotFound();
            }

            await using var memberExists = new NpgsqlCommand(
                """
                SELECT EXISTS (SELECT 1 FROM accounts WHERE id = @member
                    AND role IN ('student', 'authority') AND is_verified AND NOT is_blocked
                    AND (banned_until IS NULL OR banned_until <= NOW()))
                """, connection, transaction);
            memberExists.Parameters.AddWithValue("member", request.MemberAccountId);
            if (!(bool)(await memberExists.ExecuteScalarAsync(cancellationToken) ?? false))
                return Results.BadRequest(new { error = "Choose an active student or authority account." });

            await using var existing = new NpgsqlCommand(
                "SELECT EXISTS (SELECT 1 FROM society_memberships WHERE society_account_id = @society AND member_account_id = @member AND is_active)",
                connection, transaction);
            existing.Parameters.AddWithValue("society", societyId);
            existing.Parameters.AddWithValue("member", request.MemberAccountId);
            var wasActive = (bool)(await existing.ExecuteScalarAsync(cancellationToken) ?? false);

            await using var update = new NpgsqlCommand(
                """
                INSERT INTO society_memberships (
                    society_account_id, member_account_id, member_role, is_active, granted_by
                ) VALUES (@society, @member, @member_role, TRUE, @actor)
                ON CONFLICT (society_account_id, member_account_id) DO UPDATE
                    SET member_role = EXCLUDED.member_role,
                        is_active = TRUE, granted_by = EXCLUDED.granted_by, updated_at = NOW()
                """, connection, transaction);
            update.Parameters.AddWithValue("society", societyId);
            update.Parameters.AddWithValue("member", request.MemberAccountId);
            update.Parameters.AddWithValue("member_role", memberRole);
            update.Parameters.AddWithValue("actor", user.Id);
            await update.ExecuteNonQueryAsync(cancellationToken);
            await using var audit = new NpgsqlCommand(
                """
                INSERT INTO society_membership_audit (
                    id, society_account_id, member_account_id, action, member_role, changed_by
                ) VALUES (@id, @society, @member, @action, @member_role, @actor)
                """, connection, transaction);
            audit.Parameters.AddWithValue("id", Guid.NewGuid());
            audit.Parameters.AddWithValue("society", societyId);
            audit.Parameters.AddWithValue("member", request.MemberAccountId);
            audit.Parameters.AddWithValue("member_role", memberRole);
            audit.Parameters.AddWithValue("action", wasActive ? "role_changed" : "added");
            audit.Parameters.AddWithValue("actor", user.Id);
            await audit.ExecuteNonQueryAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return Results.NoContent();
        });

        app.MapDelete("/api/v1/societies/{societyId:guid}/members/{memberAccountId:guid}", async (
            Guid societyId,
            Guid memberAccountId,
            HttpContext context,
            NpgsqlDataSource source,
            CancellationToken cancellationToken) =>
        {
            var user = context.User();
            if (user is null) return Results.Unauthorized();
            if (memberAccountId == societyId)
                return Results.Conflict(new { error = "The society owner identity cannot be removed." });
            await using var connection = await source.OpenConnectionAsync(cancellationToken);
            await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
            await using var allowed = new NpgsqlCommand(
                "SELECT @role = 'admin' OR campussync_society_can(@actor, @society, 'members.manage')",
                connection, transaction);
            allowed.Parameters.AddWithValue("role", user.Role);
            allowed.Parameters.AddWithValue("actor", user.Id);
            allowed.Parameters.AddWithValue("society", societyId);
            if (!(bool)(await allowed.ExecuteScalarAsync(cancellationToken) ?? false))
                return Results.NotFound();

            await using (var lockSociety = new NpgsqlCommand(
                "SELECT 1 FROM society_profiles WHERE account_id = @society FOR UPDATE",
                connection, transaction))
            {
                lockSociety.Parameters.AddWithValue("society", societyId);
                if (await lockSociety.ExecuteScalarAsync(cancellationToken) is null)
                    return Results.NotFound();
            }
            await using var ownerCheck = new NpgsqlCommand(
                """
                SELECT membership.member_role, (SELECT count(*) FROM society_memberships owners
                  WHERE owners.society_account_id = @society AND owners.is_active
                    AND owners.member_role = 'owner')
                  FROM society_memberships membership
                 WHERE membership.society_account_id = @society
                   AND membership.member_account_id = @member AND membership.is_active
                 FOR UPDATE
                """, connection, transaction);
            ownerCheck.Parameters.AddWithValue("society", societyId);
            ownerCheck.Parameters.AddWithValue("member", memberAccountId);
            await using var reader = await ownerCheck.ExecuteReaderAsync(cancellationToken);
            if (!await reader.ReadAsync(cancellationToken)) return Results.NotFound();
            var isOwner = reader.GetString(0) == "owner";
            var ownerCount = reader.GetInt64(1);
            await reader.CloseAsync();
            if (isOwner && ownerCount <= 1)
                return Results.Conflict(new { error = "A society must keep at least one active owner." });

            await using var remove = new NpgsqlCommand(
                "UPDATE society_memberships SET is_active = FALSE, updated_at = NOW() WHERE society_account_id = @society AND member_account_id = @member",
                connection, transaction);
            remove.Parameters.AddWithValue("society", societyId);
            remove.Parameters.AddWithValue("member", memberAccountId);
            await remove.ExecuteNonQueryAsync(cancellationToken);
            await using var audit = new NpgsqlCommand(
                """
                INSERT INTO society_membership_audit (
                    id, society_account_id, member_account_id, action, changed_by
                ) VALUES (@id, @society, @member, 'removed', @actor)
                """, connection, transaction);
            audit.Parameters.AddWithValue("id", Guid.NewGuid());
            audit.Parameters.AddWithValue("society", societyId);
            audit.Parameters.AddWithValue("member", memberAccountId);
            audit.Parameters.AddWithValue("actor", user.Id);
            await audit.ExecuteNonQueryAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return Results.NoContent();
        });

        app.MapGet("/api/v1/admin/societies", async (
            HttpContext context,
            NpgsqlDataSource source,
            CancellationToken cancellationToken) =>
        {
            if (context.User()?.Role != "admin") return ApiResults.Forbidden();
            await using var connection = await source.OpenConnectionAsync(cancellationToken);
            await using var command = new NpgsqlCommand(
                """
                SELECT a.id, a.display_name, a.username, a.email, a.department_name,
                       sp.slug, sp.society_type, sp.description, sp.status,
                       sp.can_publish_without_review,
                       (SELECT count(*) FROM follows f WHERE f.followed_id = a.id) AS followers,
                       (SELECT count(*) FROM society_memberships sm
                         WHERE sm.society_account_id = a.id AND sm.is_active) AS members
                  FROM society_profiles sp JOIN accounts a ON a.id = sp.account_id
                 ORDER BY CASE sp.status WHEN 'active' THEN 0 ELSE 1 END, a.display_name
                """, connection);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            var societies = new List<object>();
            while (await reader.ReadAsync(cancellationToken))
                societies.Add(new
                {
                    id = reader.GetGuid(0),
                    displayName = reader.GetString(1),
                    username = reader.GetString(2),
                    email = reader.GetString(3),
                    department = reader.GetString(4),
                    slug = reader.GetString(5),
                    societyType = reader.GetString(6),
                    description = reader.GetString(7),
                    status = reader.GetString(8),
                    canPublishWithoutReview = reader.GetBoolean(9),
                    followers = reader.GetInt64(10),
                    members = reader.GetInt64(11)
                });
            return Results.Ok(societies);
        });

        app.MapPut("/api/v1/admin/societies/{societyId:guid}/settings", async (
            Guid societyId,
            SocietySettingsRequest request,
            HttpContext context,
            NpgsqlDataSource source,
            CancellationToken cancellationToken) =>
        {
            var admin = context.User();
            if (admin?.Role != "admin") return ApiResults.Forbidden();
            if (request.Status is not ("active" or "suspended" or "archived"))
                return Results.BadRequest(new { error = "Status must be active, suspended, or archived." });
            await using var connection = await source.OpenConnectionAsync(cancellationToken);
            await using var command = new NpgsqlCommand(
                """
                UPDATE society_profiles
                   SET status = @status,
                       can_publish_without_review = @publish,
                       updated_at = NOW()
                 WHERE account_id = @society
                """, connection);
            command.Parameters.AddWithValue("status", request.Status);
            command.Parameters.AddWithValue("publish", request.CanPublishWithoutReview);
            command.Parameters.AddWithValue("society", societyId);
            if (await command.ExecuteNonQueryAsync(cancellationToken) == 0)
                return Results.NotFound();
            return Results.NoContent();
        });
    }
}
