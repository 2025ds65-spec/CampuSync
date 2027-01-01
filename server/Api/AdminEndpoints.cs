using System.Net.Mail;
using System.Text.RegularExpressions;
using Npgsql;

namespace CampusSync.Api;

internal static class AdminEndpoints
{
    public static void MapAdminEndpoints(this WebApplication app)
    {
        app.MapGet("/api/v1/admin/authorities", async (
            HttpContext context,
            NpgsqlDataSource source,
            CancellationToken cancellationToken) =>
        {
            var admin = context.User();
            if (admin?.Role != "admin") return ApiResults.Forbidden();
            await using var connection = await source.OpenConnectionAsync(cancellationToken);
            await using var command = new NpgsqlCommand(
                """
                SELECT a.id, a.email, a.username, a.display_name, aa.department_name,
                       aa.authority_level, aa.parent_account_id, a.can_announce,
                       a.can_view_leaderboard, aa.is_team,
                       (SELECT count(*) FROM authority_team_memberships tm
                         WHERE tm.team_account_id = aa.account_id) AS member_count
                  FROM authority_accounts aa JOIN accounts a ON a.id = aa.account_id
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
                    email = reader.GetString(1),
                    username = reader.GetString(2),
                    displayName = reader.GetString(3),
                    department = reader.GetString(4),
                    level = reader.GetInt32(5),
                    parentId = reader.IsDBNull(6) ? (Guid?)null : reader.GetGuid(6),
                    canAnnounce = reader.GetBoolean(7),
                    canViewLeaderboard = reader.GetBoolean(8),
                    isTeam = reader.GetBoolean(9),
                    memberCount = reader.GetInt64(10)
                });
            }
            return Results.Ok(authorities);
        });

        app.MapPost("/api/v1/admin/authority-teams", async (
            AuthorityTeamCreateRequest request,
            HttpContext context,
            NpgsqlDataSource source,
            CancellationToken cancellationToken) =>
        {
            var admin = context.User();
            if (admin?.Role != "admin") return ApiResults.Forbidden();
            if (string.IsNullOrWhiteSpace(request.DisplayName) || request.DisplayName.Trim().Length > 120 ||
                string.IsNullOrWhiteSpace(request.DepartmentName) || request.DepartmentName.Trim().Length > 120 ||
                request.AuthorityLevel < 1 || request.MemberAccountIds.Count == 0)
                return Results.BadRequest(new { error = "Enter a team name, department, positive level, and at least one member." });

            var members = request.MemberAccountIds.Distinct().ToArray();
            var id = Guid.NewGuid();
            var email = $"team-{id:N}@teams.campussync.invalid";
            var username = $"team_{id:N}";
            await using var connection = await source.OpenConnectionAsync(cancellationToken);
            await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
            await using var hierarchyLock = new NpgsqlCommand(
                "LOCK TABLE authority_accounts IN SHARE ROW EXCLUSIVE MODE", connection, transaction);
            await hierarchyLock.ExecuteNonQueryAsync(cancellationToken);

            if (request.ParentAuthorityId is Guid parentId)
            {
                await using var parent = new NpgsqlCommand(
                    "SELECT EXISTS (SELECT 1 FROM authority_accounts WHERE account_id = @parent)",
                    connection, transaction);
                parent.Parameters.AddWithValue("parent", parentId);
                if (!(bool)(await parent.ExecuteScalarAsync(cancellationToken) ?? false))
                    return Results.BadRequest(new { error = "Choose an existing reporting parent." });
            }
            else
            {
                await using var root = new NpgsqlCommand(
                    "SELECT EXISTS (SELECT 1 FROM authority_accounts WHERE parent_account_id IS NULL)",
                    connection, transaction);
                if ((bool)(await root.ExecuteScalarAsync(cancellationToken) ?? false))
                    return Results.Conflict(new { error = "There is already a top-level authority." });
            }

            await using var validMembers = new NpgsqlCommand(
                """
                SELECT count(*) FROM authority_accounts aa
                  JOIN accounts a ON a.id = aa.account_id
                 WHERE aa.account_id = ANY(@members) AND NOT aa.is_team
                   AND a.role = 'authority' AND a.is_verified AND NOT a.is_blocked
                   AND (a.banned_until IS NULL OR a.banned_until <= NOW())
                """, connection, transaction);
            validMembers.Parameters.AddWithValue("members", members);
            if ((long)(await validMembers.ExecuteScalarAsync(cancellationToken) ?? 0L) != members.Length)
                return Results.BadRequest(new { error = "Every team member must be an active individual authority." });

            await using (var account = new NpgsqlCommand(
                """
                INSERT INTO accounts (
                    id, email, username, display_name, department_name, role,
                    is_verified, is_admin_created, password_hash
                ) VALUES (@id, @email, @username, @display, @department, 'authority', TRUE, TRUE, NULL)
                """, connection, transaction))
            {
                account.Parameters.AddWithValue("id", id);
                account.Parameters.AddWithValue("email", email);
                account.Parameters.AddWithValue("username", username);
                account.Parameters.AddWithValue("display", request.DisplayName.Trim());
                account.Parameters.AddWithValue("department", request.DepartmentName.Trim());
                await account.ExecuteNonQueryAsync(cancellationToken);
            }
            await using (var team = new NpgsqlCommand(
                """
                INSERT INTO authority_accounts (
                    account_id, authority_level, department_name, parent_account_id, is_team
                ) VALUES (@id, @level, @department, @parent, TRUE)
                """, connection, transaction))
            {
                team.Parameters.AddWithValue("id", id);
                team.Parameters.AddWithValue("level", request.AuthorityLevel);
                team.Parameters.AddWithValue("department", request.DepartmentName.Trim());
                team.Parameters.AddWithValue("parent", (object?)request.ParentAuthorityId ?? DBNull.Value);
                await team.ExecuteNonQueryAsync(cancellationToken);
            }
            foreach (var memberId in members)
            {
                await using var membership = new NpgsqlCommand(
                    """
                    INSERT INTO authority_team_memberships (team_account_id, member_account_id, granted_by)
                    VALUES (@team, @member, @admin)
                    """, connection, transaction);
                membership.Parameters.AddWithValue("team", id);
                membership.Parameters.AddWithValue("member", memberId);
                membership.Parameters.AddWithValue("admin", admin.Id);
                await membership.ExecuteNonQueryAsync(cancellationToken);
                await using var audit = new NpgsqlCommand(
                    """
                    INSERT INTO authority_team_membership_audit (
                        id, team_account_id, member_account_id, action, changed_by
                    ) VALUES (@id, @team, @member, 'added', @admin)
                    """, connection, transaction);
                audit.Parameters.AddWithValue("id", Guid.NewGuid());
                audit.Parameters.AddWithValue("team", id);
                audit.Parameters.AddWithValue("member", memberId);
                audit.Parameters.AddWithValue("admin", admin.Id);
                await audit.ExecuteNonQueryAsync(cancellationToken);
            }
            foreach (var grant in new[] { "complaint.view_assigned", "complaint.update_assigned" })
            {
                var permissionId = Guid.NewGuid();
                await using var permission = new NpgsqlCommand(
                    """
                    INSERT INTO authority_permission_grants (
                        id, account_id, permission_key, scope_type, granted_by
                    ) VALUES (@id, @team, @permission, 'assigned', @admin)
                    """, connection, transaction);
                permission.Parameters.AddWithValue("id", permissionId);
                permission.Parameters.AddWithValue("team", id);
                permission.Parameters.AddWithValue("permission", grant);
                permission.Parameters.AddWithValue("admin", admin.Id);
                await permission.ExecuteNonQueryAsync(cancellationToken);
                await using var permissionAudit = new NpgsqlCommand(
                    """
                    INSERT INTO authority_permission_audit (
                        id, source_grant_id, account_id, permission_key, scope_type,
                        action, changed_by
                    )
                    SELECT gen_random_uuid(), id, account_id, permission_key, scope_type,
                           'granted', @admin
                      FROM authority_permission_grants
                     WHERE id = @id
                    """, connection, transaction);
                permissionAudit.Parameters.AddWithValue("id", permissionId);
                permissionAudit.Parameters.AddWithValue("admin", admin.Id);
                await permissionAudit.ExecuteNonQueryAsync(cancellationToken);
            }
            await transaction.CommitAsync(cancellationToken);
            return Results.Created($"/api/v1/admin/authority-teams/{id}/members", new { id, isTeam = true });
        });

        app.MapGet("/api/v1/admin/authority-teams/{teamId:guid}/members", async (
            Guid teamId,
            HttpContext context,
            NpgsqlDataSource source,
            CancellationToken cancellationToken) =>
        {
            var admin = context.User();
            if (admin?.Role != "admin") return ApiResults.Forbidden();
            await using var connection = await source.OpenConnectionAsync(cancellationToken);
            await using var command = new NpgsqlCommand(
                """
                SELECT a.id, a.display_name, a.department_name
                  FROM authority_team_memberships tm
                  JOIN accounts a ON a.id = tm.member_account_id
                 WHERE tm.team_account_id = @team
                 ORDER BY a.display_name
                """, connection);
            command.Parameters.AddWithValue("team", teamId);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            var members = new List<object>();
            while (await reader.ReadAsync(cancellationToken))
                members.Add(new { id = reader.GetGuid(0), displayName = reader.GetString(1), department = reader.GetString(2) });
            await reader.CloseAsync();
            await using var exists = new NpgsqlCommand(
                "SELECT EXISTS (SELECT 1 FROM authority_accounts WHERE account_id = @team AND is_team)", connection);
            exists.Parameters.AddWithValue("team", teamId);
            if (!(bool)(await exists.ExecuteScalarAsync(cancellationToken) ?? false)) return Results.NotFound();
            return Results.Ok(members);
        });

        app.MapPut("/api/v1/admin/authority-teams/{teamId:guid}/members", async (
            Guid teamId,
            AuthorityTeamMembersRequest request,
            HttpContext context,
            NpgsqlDataSource source,
            CancellationToken cancellationToken) =>
        {
            var admin = context.User();
            if (admin?.Role != "admin") return ApiResults.Forbidden();
            var members = request.MemberAccountIds.Distinct().ToArray();
            if (members.Length == 0) return Results.BadRequest(new { error = "A team must have at least one active member." });
            await using var connection = await source.OpenConnectionAsync(cancellationToken);
            await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
            await using var team = new NpgsqlCommand(
                "SELECT EXISTS (SELECT 1 FROM authority_accounts WHERE account_id = @team AND is_team) AND @team <> ALL(@members)",
                connection, transaction);
            team.Parameters.AddWithValue("team", teamId);
            team.Parameters.AddWithValue("members", members);
            if (!(bool)(await team.ExecuteScalarAsync(cancellationToken) ?? false)) return Results.NotFound();
            await using var validMembers = new NpgsqlCommand(
                """
                SELECT count(*) FROM authority_accounts aa JOIN accounts a ON a.id = aa.account_id
                 WHERE aa.account_id = ANY(@members) AND NOT aa.is_team
                   AND a.role = 'authority' AND a.is_verified AND NOT a.is_blocked
                   AND (a.banned_until IS NULL OR a.banned_until <= NOW())
                """, connection, transaction);
            validMembers.Parameters.AddWithValue("members", members);
            if ((long)(await validMembers.ExecuteScalarAsync(cancellationToken) ?? 0L) != members.Length)
                return Results.BadRequest(new { error = "Every team member must be an active individual authority." });

            await using (var releasedHandlerAudit = new NpgsqlCommand(
                """
                INSERT INTO complaint_action_history (
                    id, post_id, actor_id, action_type, old_value, note
                )
                SELECT gen_random_uuid(), assignment.post_id, @admin, 'handler_released',
                       assignment.handler_account_id::text,
                       'Handler released because team membership changed.'
                  FROM authority_assignments assignment
                 WHERE assignment.authority_id = @team
                   AND assignment.handler_account_id IS NOT NULL
                   AND NOT (assignment.handler_account_id = ANY(@members))
                """, connection, transaction))
            {
                releasedHandlerAudit.Parameters.AddWithValue("admin", admin.Id);
                releasedHandlerAudit.Parameters.AddWithValue("team", teamId);
                releasedHandlerAudit.Parameters.AddWithValue("members", members);
                await releasedHandlerAudit.ExecuteNonQueryAsync(cancellationToken);
            }
            await using (var releaseHandlers = new NpgsqlCommand(
                """
                UPDATE authority_assignments assignment
                   SET handler_account_id = NULL
                 WHERE assignment.authority_id = @team
                   AND assignment.handler_account_id IS NOT NULL
                   AND NOT (assignment.handler_account_id = ANY(@members))
                """, connection, transaction))
            {
                releaseHandlers.Parameters.AddWithValue("team", teamId);
                releaseHandlers.Parameters.AddWithValue("members", members);
                await releaseHandlers.ExecuteNonQueryAsync(cancellationToken);
            }

            await using (var removed = new NpgsqlCommand(
                """
                INSERT INTO authority_team_membership_audit (
                    id, team_account_id, member_account_id, action, changed_by
                ) SELECT gen_random_uuid(), team_account_id, member_account_id, 'removed', @admin
                    FROM authority_team_memberships WHERE team_account_id = @team
                     AND NOT (member_account_id = ANY(@members))
                """, connection, transaction))
            {
                removed.Parameters.AddWithValue("admin", admin.Id);
                removed.Parameters.AddWithValue("team", teamId);
                removed.Parameters.AddWithValue("members", members);
                await removed.ExecuteNonQueryAsync(cancellationToken);
            }
            await using (var added = new NpgsqlCommand(
                """
                INSERT INTO authority_team_membership_audit (
                    id, team_account_id, member_account_id, action, changed_by
                ) SELECT gen_random_uuid(), @team, requested.member_id, 'added', @admin
                    FROM unnest(@members::uuid[]) requested(member_id)
                   WHERE NOT EXISTS (
                       SELECT 1 FROM authority_team_memberships current
                        WHERE current.team_account_id = @team
                          AND current.member_account_id = requested.member_id
                   )
                """, connection, transaction))
            {
                added.Parameters.AddWithValue("team", teamId);
                added.Parameters.AddWithValue("members", members);
                added.Parameters.AddWithValue("admin", admin.Id);
                await added.ExecuteNonQueryAsync(cancellationToken);
            }
            await using (var replace = new NpgsqlCommand(
                "DELETE FROM authority_team_memberships WHERE team_account_id = @team",
                connection, transaction))
            {
                replace.Parameters.AddWithValue("team", teamId);
                await replace.ExecuteNonQueryAsync(cancellationToken);
            }
            await using (var addMembers = new NpgsqlCommand(
                """
                INSERT INTO authority_team_memberships (team_account_id, member_account_id, granted_by)
                SELECT @team, member_id, @admin FROM unnest(@members::uuid[]) member_id
                """, connection, transaction))
            {
                addMembers.Parameters.AddWithValue("team", teamId);
                addMembers.Parameters.AddWithValue("members", members);
                addMembers.Parameters.AddWithValue("admin", admin.Id);
                await addMembers.ExecuteNonQueryAsync(cancellationToken);
            }
            await transaction.CommitAsync(cancellationToken);
            return Results.NoContent();
        });

        app.MapGet("/api/v1/admin/authorities/{accountId:guid}/permissions", async (
            Guid accountId,
            HttpContext context,
            NpgsqlDataSource source,
            CancellationToken cancellationToken) =>
        {
            var admin = context.User();
            if (admin?.Role != "admin") return ApiResults.Forbidden();
            await using var connection = await source.OpenConnectionAsync(cancellationToken);
            await using var command = new NpgsqlCommand(
                """
                SELECT g.permission_key, g.scope_type, g.scope_department, g.created_at,
                       g.granted_by, a.display_name
                  FROM authority_permission_grants g
                  LEFT JOIN accounts a ON a.id = g.granted_by
                 WHERE g.account_id = @account
                 ORDER BY g.permission_key, g.scope_type, g.scope_department
                """,
                connection);
            command.Parameters.AddWithValue("account", accountId);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            var grants = new List<object>();
            while (await reader.ReadAsync(cancellationToken))
            {
                grants.Add(new
                {
                    permissionKey = reader.GetString(0),
                    scopeType = reader.GetString(1),
                    scopeDepartment = reader.IsDBNull(2) ? null : reader.GetString(2),
                    createdAt = reader.GetDateTime(3),
                    grantedBy = reader.IsDBNull(4) ? null : reader.GetString(5)
                });
            }
            if (grants.Count == 0)
            {
                await reader.CloseAsync();
                await using var exists = new NpgsqlCommand(
                    "SELECT EXISTS (SELECT 1 FROM authority_accounts WHERE account_id = @account)",
                    connection);
                exists.Parameters.AddWithValue("account", accountId);
                if (!(bool)(await exists.ExecuteScalarAsync(cancellationToken) ?? false))
                    return Results.NotFound();
            }
            return Results.Ok(grants);
        });

        app.MapPut("/api/v1/admin/authorities/{accountId:guid}/permissions", async (
            Guid accountId,
            AuthorityPermissionsRequest request,
            HttpContext context,
            NpgsqlDataSource source,
            CancellationToken cancellationToken) =>
        {
            var admin = context.User();
            if (admin?.Role != "admin") return ApiResults.Forbidden();
            if (request.Grants is null || request.Grants.Count > 40 ||
                request.Grants.Any(grant => grant is null || !IsValidPermissionGrant(grant)) ||
                request.Grants.Select(grant =>
                    $"{grant.PermissionKey.Trim()}|{grant.ScopeType.Trim()}|{grant.ScopeDepartment?.Trim().ToLowerInvariant()}")
                    .Distinct(StringComparer.Ordinal).Count() != request.Grants.Count)
            {
                return Results.BadRequest(new { error = "One or more permission grants are invalid or duplicated." });
            }

            await using var connection = await source.OpenConnectionAsync(cancellationToken);
            await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
            await using var authorityExists = new NpgsqlCommand(
                "SELECT EXISTS (SELECT 1 FROM authority_accounts WHERE account_id = @account)",
                connection,
                transaction);
            authorityExists.Parameters.AddWithValue("account", accountId);
            if (!(bool)(await authorityExists.ExecuteScalarAsync(cancellationToken) ?? false))
                return Results.NotFound();

            await using (var auditRevoked = new NpgsqlCommand(
                """
                INSERT INTO authority_permission_audit (
                    id, source_grant_id, account_id, permission_key, scope_type,
                    scope_department, action, changed_by
                )
                SELECT gen_random_uuid(), g.id, g.account_id, g.permission_key,
                       g.scope_type, g.scope_department, 'revoked', @admin
                  FROM authority_permission_grants g
                 WHERE g.account_id = @account
                ON CONFLICT DO NOTHING
                """,
                connection,
                transaction))
            {
                auditRevoked.Parameters.AddWithValue("account", accountId);
                auditRevoked.Parameters.AddWithValue("admin", admin.Id);
                await auditRevoked.ExecuteNonQueryAsync(cancellationToken);
            }

            await using (var delete = new NpgsqlCommand(
                "DELETE FROM authority_permission_grants WHERE account_id = @account",
                connection,
                transaction))
            {
                delete.Parameters.AddWithValue("account", accountId);
                await delete.ExecuteNonQueryAsync(cancellationToken);
            }
            foreach (var grant in request.Grants)
            {
                var grantId = Guid.NewGuid();
                await using var insert = new NpgsqlCommand(
                    """
                    INSERT INTO authority_permission_grants (
                        id, account_id, permission_key, scope_type, scope_department, granted_by
                    )
                    VALUES (@id, @account, @key, @scope, @department, @admin)
                    """,
                    connection,
                    transaction);
                insert.Parameters.AddWithValue("id", grantId);
                insert.Parameters.AddWithValue("account", accountId);
                insert.Parameters.AddWithValue("key", grant.PermissionKey.Trim());
                insert.Parameters.AddWithValue("scope", grant.ScopeType.Trim());
                insert.Parameters.AddWithValue(
                    "department",
                    (object?)grant.ScopeDepartment?.Trim() ?? DBNull.Value);
                insert.Parameters.AddWithValue("admin", admin.Id);
                await insert.ExecuteNonQueryAsync(cancellationToken);
                await using var auditGranted = new NpgsqlCommand(
                    """
                    INSERT INTO authority_permission_audit (
                        id, source_grant_id, account_id, permission_key, scope_type,
                        scope_department, action, changed_by
                    )
                    VALUES (@id, @grant, @account, @key, @scope, @department, 'granted', @admin)
                    """,
                    connection,
                    transaction);
                auditGranted.Parameters.AddWithValue("id", Guid.NewGuid());
                auditGranted.Parameters.AddWithValue("grant", grantId);
                auditGranted.Parameters.AddWithValue("account", accountId);
                auditGranted.Parameters.AddWithValue("key", grant.PermissionKey.Trim());
                auditGranted.Parameters.AddWithValue("scope", grant.ScopeType.Trim());
                auditGranted.Parameters.AddWithValue(
                    "department",
                    (object?)grant.ScopeDepartment?.Trim() ?? DBNull.Value);
                auditGranted.Parameters.AddWithValue("admin", admin.Id);
                await auditGranted.ExecuteNonQueryAsync(cancellationToken);
            }

            await using (var updateLegacyFlags = new NpgsqlCommand(
                """
                UPDATE accounts
                   SET can_announce = EXISTS (
                           SELECT 1 FROM authority_permission_grants
                            WHERE account_id = @account
                              AND permission_key = 'announcement.publish'
                       ),
                       can_view_leaderboard = EXISTS (
                           SELECT 1 FROM authority_permission_grants
                            WHERE account_id = @account
                              AND permission_key = 'leaderboard.view'
                       )
                 WHERE id = @account
                """,
                connection,
                transaction))
            {
                updateLegacyFlags.Parameters.AddWithValue("account", accountId);
                await updateLegacyFlags.ExecuteNonQueryAsync(cancellationToken);
            }
            await transaction.CommitAsync(cancellationToken);
            return Results.NoContent();
        });

        app.MapGet("/api/v1/admin/complaint-routes", async (
            HttpContext context,
            NpgsqlDataSource source,
            CancellationToken cancellationToken) =>
        {
            if (context.User()?.Role != "admin") return ApiResults.Forbidden();
            await using var connection = await source.OpenConnectionAsync(cancellationToken);
            await using var command = new NpgsqlCommand(
                """
                SELECT cr.category, cr.authority_id, a.display_name, a.department_name,
                       cr.backup_authority_id, backup.display_name, cr.is_active,
                       cr.acknowledgement_days, cr.response_days, cr.updated_at
                  FROM complaint_routes cr
                  JOIN accounts a ON a.id = cr.authority_id
                  LEFT JOIN accounts backup ON backup.id = cr.backup_authority_id
                 ORDER BY cr.category
                """,
                connection);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            var routes = new List<object>();
            while (await reader.ReadAsync(cancellationToken))
            {
                routes.Add(new
                {
                    category = reader.GetString(0),
                    authorityId = reader.GetGuid(1),
                    authority = reader.GetString(2),
                    department = reader.GetString(3),
                    backupAuthorityId = reader.IsDBNull(4) ? (Guid?)null : reader.GetGuid(4),
                    backupAuthority = reader.IsDBNull(5) ? null : reader.GetString(5),
                    isActive = reader.GetBoolean(6),
                    acknowledgementDays = reader.GetInt32(7),
                    responseDays = reader.GetInt32(8),
                    updatedAt = reader.GetDateTime(9)
                });
            }
            return Results.Ok(routes);
        });

        app.MapGet("/api/v1/admin/complaint-routes/{category}/history", async (
            string category,
            HttpContext context,
            NpgsqlDataSource source,
            CancellationToken cancellationToken) =>
        {
            if (context.User()?.Role != "admin") return ApiResults.Forbidden();
            await using var connection = await source.OpenConnectionAsync(cancellationToken);
            await using var command = new NpgsqlCommand(
                """
                SELECT h.previous_authority_id, previous.display_name,
                       h.new_authority_id, current.display_name,
                       h.previous_backup_id, previous_backup.display_name,
                       h.new_backup_id, new_backup.display_name,
                       h.changed_by, actor.display_name, h.reason, h.changed_at
                  FROM complaint_route_history h
                  LEFT JOIN accounts previous ON previous.id = h.previous_authority_id
                  LEFT JOIN accounts current ON current.id = h.new_authority_id
                  LEFT JOIN accounts previous_backup ON previous_backup.id = h.previous_backup_id
                  LEFT JOIN accounts new_backup ON new_backup.id = h.new_backup_id
                  LEFT JOIN accounts actor ON actor.id = h.changed_by
                 WHERE lower(h.category) = lower(@category)
                 ORDER BY h.changed_at DESC
                 LIMIT 100
                """,
                connection);
            command.Parameters.AddWithValue("category", category);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            var history = new List<object>();
            while (await reader.ReadAsync(cancellationToken))
            {
                history.Add(new
                {
                    previousAuthorityId = reader.IsDBNull(0) ? (Guid?)null : reader.GetGuid(0),
                    previousAuthority = reader.IsDBNull(1) ? null : reader.GetString(1),
                    authorityId = reader.IsDBNull(2) ? (Guid?)null : reader.GetGuid(2),
                    authority = reader.IsDBNull(3) ? null : reader.GetString(3),
                    previousBackupId = reader.IsDBNull(4) ? (Guid?)null : reader.GetGuid(4),
                    previousBackup = reader.IsDBNull(5) ? null : reader.GetString(5),
                    backupAuthorityId = reader.IsDBNull(6) ? (Guid?)null : reader.GetGuid(6),
                    backupAuthority = reader.IsDBNull(7) ? null : reader.GetString(7),
                    actorId = reader.IsDBNull(8) ? (Guid?)null : reader.GetGuid(8),
                    actor = reader.IsDBNull(9) ? null : reader.GetString(9),
                    reason = reader.GetString(10),
                    changedAt = reader.GetDateTime(11)
                });
            }
            return Results.Ok(history);
        });

        app.MapGet("/api/v1/admin/complaints/{postId:guid}/assignments", async (
            Guid postId,
            HttpContext context,
            NpgsqlDataSource source,
            CancellationToken cancellationToken) =>
        {
            if (context.User()?.Role != "admin") return ApiResults.Forbidden();
            await using var connection = await source.OpenConnectionAsync(cancellationToken);
            await using var command = new NpgsqlCommand(
                """
                SELECT h.from_authority_id, from_account.display_name,
                       h.to_authority_id, to_account.display_name,
                       h.changed_by, actor.display_name, h.source, h.reason,
                       h.assigned_at, h.ended_at
                  FROM complaint_assignment_history h
                  LEFT JOIN accounts from_account ON from_account.id = h.from_authority_id
                  LEFT JOIN accounts to_account ON to_account.id = h.to_authority_id
                  LEFT JOIN accounts actor ON actor.id = h.changed_by
                 WHERE h.post_id = @post
                 ORDER BY h.assigned_at DESC
                 LIMIT 100
                """,
                connection);
            command.Parameters.AddWithValue("post", postId);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            var history = new List<object>();
            while (await reader.ReadAsync(cancellationToken))
            {
                history.Add(new
                {
                    fromAuthorityId = reader.IsDBNull(0) ? (Guid?)null : reader.GetGuid(0),
                    fromAuthority = reader.IsDBNull(1) ? null : reader.GetString(1),
                    toAuthorityId = reader.IsDBNull(2) ? (Guid?)null : reader.GetGuid(2),
                    toAuthority = reader.IsDBNull(3) ? null : reader.GetString(3),
                    changedById = reader.IsDBNull(4) ? (Guid?)null : reader.GetGuid(4),
                    changedBy = reader.IsDBNull(5) ? null : reader.GetString(5),
                    source = reader.GetString(6),
                    reason = reader.GetString(7),
                    assignedAt = reader.GetDateTime(8),
                    endedAt = reader.IsDBNull(9) ? (DateTime?)null : reader.GetDateTime(9)
                });
            }
            return Results.Ok(history);
        });

        app.MapGet("/api/v1/admin/complaints/{postId:guid}/merge-history", async (
            Guid postId,
            HttpContext context,
            NpgsqlDataSource source,
            CancellationToken cancellationToken) =>
        {
            if (context.User()?.Role != "admin") return ApiResults.Forbidden();
            await using var connection = await source.OpenConnectionAsync(cancellationToken);
            await using var command = new NpgsqlCommand(
                """
                SELECT e.group_id, e.action, e.actor_id, a.display_name, e.reason, e.created_at
                  FROM complaint_merge_events e
                  LEFT JOIN accounts a ON a.id = e.actor_id
                 WHERE e.post_id = @post
                 ORDER BY e.created_at DESC
                 LIMIT 100
                """,
                connection);
            command.Parameters.AddWithValue("post", postId);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            var events = new List<object>();
            while (await reader.ReadAsync(cancellationToken))
            {
                events.Add(new
                {
                    groupId = reader.IsDBNull(0) ? (Guid?)null : reader.GetGuid(0),
                    action = reader.GetString(1),
                    actorId = reader.IsDBNull(2) ? (Guid?)null : reader.GetGuid(2),
                    actor = reader.IsDBNull(3) ? null : reader.GetString(3),
                    reason = reader.GetString(4),
                    createdAt = reader.GetDateTime(5)
                });
            }
            return Results.Ok(events);
        });

        app.MapPost("/api/v1/admin/accounts", async (
            AdminAccountCreateRequest request,
            HttpContext context,
            NpgsqlDataSource source,
            CancellationToken cancellationToken) =>
        {
            var admin = context.User();
            if (admin?.Role != "admin") return ApiResults.Forbidden();
            if (!MailAddress.TryCreate(request.Email?.Trim(), out var emailAddress) ||
                string.IsNullOrWhiteSpace(request.Username) ||
                string.IsNullOrWhiteSpace(request.DisplayName) ||
                string.IsNullOrWhiteSpace(request.DepartmentName) ||
                string.IsNullOrWhiteSpace(request.Role) ||
                string.IsNullOrWhiteSpace(request.Password) ||
                request.Password.Length < 8 ||
                request.Password.Length > 256)
            {
                return Results.BadRequest(new
                {
                    error = "Enter a valid email, username, display name, department, and password of at least 8 characters."
                });
            }
            var role = request.Role.Trim().ToLowerInvariant();
            if (role is not ("student" or "authority" or "society" or "admin"))
                return Results.BadRequest(new { error = "Choose a valid account role." });
            if (role == "authority" &&
                (request.AuthorityLevel is null or < 1))
                return Results.BadRequest(new { error = "Set a positive authority level." });
            if (role != "authority" &&
                (request.AuthorityLevel is not null || request.ParentAuthorityId is not null))
                return Results.BadRequest(new { error = "Only authority accounts can have a hierarchy." });

            var societySlug = role == "society"
                ? Regex.Replace(request.SocietySlug ?? request.Username, "[^a-zA-Z0-9]+", "-")
                    .Trim('-').ToLowerInvariant()
                : null;
            if (role == "society" &&
                (string.IsNullOrWhiteSpace(societySlug) || societySlug.Length > 80 ||
                 (request.SocietyType?.Trim().Length ?? 0) > 80 ||
                 (request.SocietyDescription?.Trim().Length ?? 0) > 2000))
                return Results.BadRequest(new { error = "Enter a valid society profile name, type, and description." });
            if (role == "society" && !string.IsNullOrWhiteSpace(request.SocietyWebsiteUrl) &&
                (!Uri.TryCreate(request.SocietyWebsiteUrl.Trim(), UriKind.Absolute, out var societyUri) ||
                 societyUri.Scheme is not ("http" or "https")))
                return Results.BadRequest(new { error = "Society website must be a valid HTTP or HTTPS URL." });

            var email = emailAddress.Address.Trim().ToLowerInvariant();
            var id = Guid.NewGuid();
            await using var connection = await source.OpenConnectionAsync(cancellationToken);
            await using var transaction = await connection.BeginTransactionAsync(cancellationToken);

            if (role == "society")
            {
                await using var slug = new NpgsqlCommand(
                    "SELECT EXISTS (SELECT 1 FROM society_profiles WHERE lower(slug) = lower(@slug))",
                    connection, transaction);
                slug.Parameters.AddWithValue("slug", societySlug!);
                if ((bool)(await slug.ExecuteScalarAsync(cancellationToken) ?? false))
                    return Results.Conflict(new { error = "That society profile URL is already in use." });
            }

            if (role == "authority")
            {
                await using var hierarchyLock = new NpgsqlCommand(
                    "LOCK TABLE authority_accounts IN SHARE ROW EXCLUSIVE MODE",
                    connection,
                    transaction);
                await hierarchyLock.ExecuteNonQueryAsync(cancellationToken);

                if (request.ParentAuthorityId is Guid parentId)
                {
                    await using var parent = new NpgsqlCommand(
                        "SELECT EXISTS (SELECT 1 FROM authority_accounts WHERE account_id = @parent)",
                        connection,
                        transaction);
                    parent.Parameters.AddWithValue("parent", parentId);
                    if (!(bool)(await parent.ExecuteScalarAsync(cancellationToken) ?? false))
                        return Results.BadRequest(new
                        {
                            error = "Choose an existing reporting parent."
                        });
                }
                else
                {
                    await using var root = new NpgsqlCommand(
                        """
                        SELECT EXISTS (
                            SELECT 1 FROM authority_accounts WHERE parent_account_id IS NULL
                        )
                        """,
                        connection,
                        transaction);
                    if ((bool)(await root.ExecuteScalarAsync(cancellationToken) ?? false))
                    {
                        return Results.BadRequest(new
                        {
                            error = "There can be only one top-level authority in the reporting tree."
                        });
                    }
                }
            }

            await using (var duplicate = new NpgsqlCommand(
                """
                SELECT EXISTS (
                    SELECT 1 FROM accounts
                     WHERE lower(email) = @email
                        OR lower(username) = lower(@username)
                        OR (@registration::text IS NOT NULL AND registration_number = @registration)
                )
                """,
                connection,
                transaction))
            {
                duplicate.Parameters.AddWithValue("email", email);
                duplicate.Parameters.AddWithValue("username", request.Username.Trim());
                duplicate.Parameters.AddWithValue(
                    "registration",
                    (object?)request.RegistrationNumber?.Trim() ?? DBNull.Value);
                if ((bool)(await duplicate.ExecuteScalarAsync(cancellationToken) ?? false))
                    return Results.Conflict(new { error = "Email, username, or registration number is already in use." });
            }

            await using (var account = new NpgsqlCommand(
                """
                INSERT INTO accounts (
                    id, email, registration_number, username, display_name, department_name,
                    role, is_verified, password_hash, is_admin_created
                )
                VALUES (
                    @id, @email, @registration, @username, @display, @department,
                    @role, TRUE, @password_hash, TRUE
                )
                """,
                connection,
                transaction))
            {
                account.Parameters.AddWithValue("id", id);
                account.Parameters.AddWithValue("email", email);
                account.Parameters.AddWithValue(
                    "registration",
                    (object?)request.RegistrationNumber?.Trim() ?? DBNull.Value);
                account.Parameters.AddWithValue("username", request.Username.Trim());
                account.Parameters.AddWithValue("display", request.DisplayName.Trim());
                account.Parameters.AddWithValue("department", request.DepartmentName.Trim());
                account.Parameters.AddWithValue("role", role);
                account.Parameters.AddWithValue("password_hash", ApiSupport.HashPassword(request.Password));
                await account.ExecuteNonQueryAsync(cancellationToken);
            }

            if (role == "authority")
            {
                await using var authority = new NpgsqlCommand(
                """
                INSERT INTO authority_accounts (
                    account_id, authority_level, department_name, parent_account_id
                )
                VALUES (@id, @level, @department, @parent)
                """,
                connection,
                transaction);
                authority.Parameters.AddWithValue("id", id);
                authority.Parameters.AddWithValue("level", request.AuthorityLevel!.Value);
                authority.Parameters.AddWithValue("department", request.DepartmentName.Trim());
                authority.Parameters.AddWithValue(
                    "parent",
                    (object?)request.ParentAuthorityId ?? DBNull.Value);
                await authority.ExecuteNonQueryAsync(cancellationToken);
            }
            else if (role == "society")
            {
                await using var profile = new NpgsqlCommand(
                    """
                    INSERT INTO society_profiles (
                        account_id, slug, society_type, description, website_url,
                        contact_email, status, verified_by, verified_at
                    ) VALUES (@account, @slug, @type, @description, @website,
                              @contact, 'active', @admin, NOW())
                    """, connection, transaction);
                profile.Parameters.AddWithValue("account", id);
                profile.Parameters.AddWithValue("slug", societySlug!);
                profile.Parameters.AddWithValue("type", string.IsNullOrWhiteSpace(request.SocietyType)
                    ? "General" : request.SocietyType.Trim());
                profile.Parameters.AddWithValue("description", request.SocietyDescription?.Trim() ?? "");
                profile.Parameters.AddWithValue("website", (object?)request.SocietyWebsiteUrl?.Trim() ?? DBNull.Value);
                profile.Parameters.AddWithValue("contact", email);
                profile.Parameters.AddWithValue("admin", admin.Id);
                await profile.ExecuteNonQueryAsync(cancellationToken);

                await using var membership = new NpgsqlCommand(
                    """
                    INSERT INTO society_memberships (
                        society_account_id, member_account_id, member_role, granted_by
                    ) VALUES (@society, @member, 'owner', @admin)
                    """, connection, transaction);
                membership.Parameters.AddWithValue("society", id);
                membership.Parameters.AddWithValue("member", id);
                membership.Parameters.AddWithValue("admin", admin.Id);
                await membership.ExecuteNonQueryAsync(cancellationToken);

                await using var audit = new NpgsqlCommand(
                    """
                    INSERT INTO society_membership_audit (
                        id, society_account_id, member_account_id, action, member_role, changed_by
                    ) VALUES (@id, @society, @member, 'added', 'owner', @admin)
                    """, connection, transaction);
                audit.Parameters.AddWithValue("id", Guid.NewGuid());
                audit.Parameters.AddWithValue("society", id);
                audit.Parameters.AddWithValue("member", id);
                audit.Parameters.AddWithValue("admin", admin.Id);
                await audit.ExecuteNonQueryAsync(cancellationToken);
            }
            await transaction.CommitAsync(cancellationToken);
            return Results.Created($"/api/v1/accounts/{id}", new { id, role });
        });

        app.MapPut("/api/v1/admin/authorities/{accountId:guid}/hierarchy", async (
            Guid accountId,
            AuthorityHierarchyRequest request,
            HttpContext context,
            NpgsqlDataSource source,
            CancellationToken cancellationToken) =>
        {
            if (context.User()?.Role != "admin") return ApiResults.Forbidden();
            if (request.AuthorityLevel < 1 || request.ParentAuthorityId == accountId)
                return Results.BadRequest(new { error = "Choose a valid hierarchy and authority level." });

            await using var connection = await source.OpenConnectionAsync(cancellationToken);
            await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
            await using var hierarchyLock = new NpgsqlCommand(
                "LOCK TABLE authority_accounts IN SHARE ROW EXCLUSIVE MODE",
                connection,
                transaction);
            await hierarchyLock.ExecuteNonQueryAsync(cancellationToken);

            await using var target = new NpgsqlCommand(
                """
                SELECT EXISTS (SELECT 1 FROM authority_accounts WHERE account_id = @account)
                """,
                connection,
                transaction);
            target.Parameters.AddWithValue("account", accountId);
            if (!(bool)(await target.ExecuteScalarAsync(cancellationToken) ?? false)) return Results.NotFound();

            if (request.ParentAuthorityId is Guid parentId)
            {
                await using var parent = new NpgsqlCommand(
                    "SELECT EXISTS (SELECT 1 FROM authority_accounts WHERE account_id = @parent)",
                    connection,
                    transaction);
                parent.Parameters.AddWithValue("parent", parentId);
                if (!(bool)(await parent.ExecuteScalarAsync(cancellationToken) ?? false))
                    return Results.BadRequest(new
                    {
                        error = "Choose an existing reporting parent."
                    });

                await using var cycle = new NpgsqlCommand(
                    """
                    WITH RECURSIVE descendants(account_id) AS (
                        SELECT account_id FROM authority_accounts
                         WHERE parent_account_id = @account
                        UNION ALL
                        SELECT child.account_id
                          FROM authority_accounts child
                          JOIN descendants d ON child.parent_account_id = d.account_id
                    )
                    SELECT EXISTS (
                        SELECT 1 FROM descendants WHERE account_id = @parent
                    )
                    """,
                    connection,
                    transaction);
                cycle.Parameters.AddWithValue("account", accountId);
                cycle.Parameters.AddWithValue("parent", parentId);
                if ((bool)(await cycle.ExecuteScalarAsync(cancellationToken) ?? false))
                    return Results.BadRequest(new { error = "An authority cannot report to one of its descendants." });

            }
            else
            {
                await using var root = new NpgsqlCommand(
                    """
                    SELECT EXISTS (
                        SELECT 1 FROM authority_accounts
                         WHERE parent_account_id IS NULL AND account_id <> @account
                    )
                    """,
                    connection,
                    transaction);
                root.Parameters.AddWithValue("account", accountId);
                if ((bool)(await root.ExecuteScalarAsync(cancellationToken) ?? false))
                    return Results.Conflict(new { error = "There is already a top-level authority." });
            }

            await using var update = new NpgsqlCommand(
                """
                UPDATE authority_accounts
                   SET authority_level = @level,
                       parent_account_id = @parent,
                       department_name = (
                           SELECT department_name FROM accounts WHERE id = @account
                       )
                 WHERE account_id = @account
                """,
                connection,
                transaction);
            update.Parameters.AddWithValue("level", request.AuthorityLevel);
            update.Parameters.AddWithValue(
                "parent",
                (object?)request.ParentAuthorityId ?? DBNull.Value);
            update.Parameters.AddWithValue("account", accountId);
            await update.ExecuteNonQueryAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return Results.NoContent();
        });

        app.MapPut("/api/v1/admin/accounts/{accountId:guid}/announcements", async (
            Guid accountId,
            AnnouncementPermissionRequest request,
            HttpContext context,
            NpgsqlDataSource source,
            CancellationToken cancellationToken) =>
        {
            var admin = context.User();
            if (admin?.Role != "admin") return ApiResults.Forbidden();
            await using var connection = await source.OpenConnectionAsync(cancellationToken);
            await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
            await using var account = new NpgsqlCommand(
                "UPDATE accounts SET can_announce = @allowed WHERE id = @account AND role = 'authority'",
                connection,
                transaction);
            account.Parameters.AddWithValue("allowed", request.Allowed);
            account.Parameters.AddWithValue("account", accountId);
            if (await account.ExecuteNonQueryAsync(cancellationToken) == 0) return Results.NotFound();
            if (!request.Allowed)
            {
                await RecordPermissionRemovalsAsync(
                    connection, transaction, accountId, "announcement.publish", admin.Id,
                    cancellationToken);
            }
            var grantId = Guid.NewGuid();
            await using var grant = new NpgsqlCommand(
                request.Allowed
                    ? """
                      INSERT INTO authority_permission_grants (
                          id, account_id, permission_key, scope_type, granted_by
                      ) VALUES (@id, @account, 'announcement.publish', 'global', @admin)
                      ON CONFLICT DO NOTHING
                      """
                    : """
                      DELETE FROM authority_permission_grants
                       WHERE account_id = @account AND permission_key = 'announcement.publish'
                      """,
                connection,
                transaction);
            grant.Parameters.AddWithValue("account", accountId);
            if (request.Allowed)
            {
                grant.Parameters.AddWithValue("id", grantId);
                grant.Parameters.AddWithValue("admin", admin.Id);
            }
            var changed = await grant.ExecuteNonQueryAsync(cancellationToken);
            if (request.Allowed && changed > 0)
            {
                await RecordPermissionGrantAsync(
                    connection, transaction, grantId, accountId, "announcement.publish",
                    "global", null, admin.Id, cancellationToken);
            }
            await transaction.CommitAsync(cancellationToken);
            return Results.NoContent();
        });

        app.MapPut("/api/v1/admin/accounts/{accountId:guid}/leaderboard-access", async (
            Guid accountId,
            LeaderboardPermissionRequest request,
            HttpContext context,
            NpgsqlDataSource source,
            CancellationToken cancellationToken) =>
        {
            var admin = context.User();
            if (admin?.Role != "admin") return ApiResults.Forbidden();
            await using var connection = await source.OpenConnectionAsync(cancellationToken);
            await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
            await using var command = new NpgsqlCommand(
                """
                UPDATE accounts SET can_view_leaderboard = @allowed
                 WHERE id = @account AND role = 'authority'
                """,
                connection,
                transaction);
            command.Parameters.AddWithValue("allowed", request.Allowed);
            command.Parameters.AddWithValue("account", accountId);
            if (await command.ExecuteNonQueryAsync(cancellationToken) == 0) return Results.NotFound();
            if (!request.Allowed)
            {
                await RecordPermissionRemovalsAsync(
                    connection, transaction, accountId, "leaderboard.view", admin.Id,
                    cancellationToken);
            }
            var grantId = Guid.NewGuid();
            await using var grant = new NpgsqlCommand(
                request.Allowed
                    ? """
                      INSERT INTO authority_permission_grants (
                          id, account_id, permission_key, scope_type, granted_by
                      ) VALUES (@id, @account, 'leaderboard.view', 'global', @admin)
                      ON CONFLICT DO NOTHING
                      """
                    : """
                      DELETE FROM authority_permission_grants
                       WHERE account_id = @account AND permission_key = 'leaderboard.view'
                      """,
                connection,
                transaction);
            grant.Parameters.AddWithValue("account", accountId);
            if (request.Allowed)
            {
                grant.Parameters.AddWithValue("id", grantId);
                grant.Parameters.AddWithValue("admin", admin.Id);
            }
            var changed = await grant.ExecuteNonQueryAsync(cancellationToken);
            if (request.Allowed && changed > 0)
            {
                await RecordPermissionGrantAsync(
                    connection, transaction, grantId, accountId, "leaderboard.view",
                    "global", null, admin.Id, cancellationToken);
            }
            await transaction.CommitAsync(cancellationToken);
            return Results.NoContent();
        });

        app.MapPut("/api/v1/admin/complaint-routes/{category}", async (
            string category,
            ComplaintRouteRequest request,
            HttpContext context,
            NpgsqlDataSource source,
            CancellationToken cancellationToken) =>
        {
            var admin = context.User();
            if (admin?.Role != "admin") return ApiResults.Forbidden();
            if (string.IsNullOrWhiteSpace(category) || category.Trim().Length > 120 ||
                request.AcknowledgementDays is < 1 or > 30 ||
                request.ResponseDays is < 1 or > 30 ||
                request.AcknowledgementDays >= request.ResponseDays ||
                request.BackupAuthorityId == request.AuthorityId ||
                request.Reason?.Trim().Length > 1000)
                return Results.BadRequest(new { error = "Provide a valid category, distinct authorities, and response policy." });
            await using var connection = await source.OpenConnectionAsync(cancellationToken);
            await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
            await using var targetAuthorities = new NpgsqlCommand(
                """
                SELECT count(*) FROM authority_accounts aa
                  JOIN accounts a ON a.id = aa.account_id
                 WHERE (aa.account_id = @primary OR aa.account_id = @backup)
                   AND a.role = 'authority' AND a.is_verified AND NOT a.is_blocked
                   AND (a.banned_until IS NULL OR a.banned_until <= NOW())
                   AND (NOT aa.is_team OR EXISTS (
                       SELECT 1 FROM authority_team_memberships tm
                        WHERE tm.team_account_id = aa.account_id
                   ))
                """,
                connection,
                transaction);
            targetAuthorities.Parameters.AddWithValue("primary", request.AuthorityId);
            targetAuthorities.Parameters.Add("backup", NpgsqlTypes.NpgsqlDbType.Uuid).Value =
                request.BackupAuthorityId is Guid backupId ? backupId : DBNull.Value;
            var expectedAuthorities = request.BackupAuthorityId is null ? 1L : 2L;
            if ((long)(await targetAuthorities.ExecuteScalarAsync(cancellationToken) ?? 0L) != expectedAuthorities)
                return Results.BadRequest(new { error = "The primary or backup account is not an authority." });

            Guid? previousAuthorityId = null;
            Guid? previousBackupId = null;
            await using (var existing = new NpgsqlCommand(
                """
                SELECT authority_id, backup_authority_id
                  FROM complaint_routes
                 WHERE lower(category) = lower(@category)
                 FOR UPDATE
                """,
                connection,
                transaction))
            {
                existing.Parameters.AddWithValue("category", category.Trim());
                await using var reader = await existing.ExecuteReaderAsync(cancellationToken);
                if (await reader.ReadAsync(cancellationToken))
                {
                    previousAuthorityId = reader.GetGuid(0);
                    previousBackupId = reader.IsDBNull(1) ? null : reader.GetGuid(1);
                }
            }

            if (previousAuthorityId is null)
            {
                await using var insert = new NpgsqlCommand(
                    """
                    INSERT INTO complaint_routes (
                        category, authority_id, backup_authority_id, is_active,
                        acknowledgement_days, response_days, updated_by
                    )
                    VALUES (lower(@category), @authority, @backup, @active, @ack_days, @days, @admin)
                    """,
                    connection,
                    transaction);
                insert.Parameters.AddWithValue("category", category.Trim());
                insert.Parameters.AddWithValue("authority", request.AuthorityId);
                insert.Parameters.Add("backup", NpgsqlTypes.NpgsqlDbType.Uuid).Value =
                    request.BackupAuthorityId is Guid insertBackup ? insertBackup : DBNull.Value;
                insert.Parameters.AddWithValue("active", request.IsActive);
                insert.Parameters.AddWithValue("ack_days", request.AcknowledgementDays);
                insert.Parameters.AddWithValue("days", request.ResponseDays);
                insert.Parameters.AddWithValue("admin", admin.Id);
                await insert.ExecuteNonQueryAsync(cancellationToken);
            }
            else
            {
                await using var update = new NpgsqlCommand(
                    """
                    UPDATE complaint_routes
                       SET authority_id = @authority,
                           backup_authority_id = @backup,
                           is_active = @active,
                           acknowledgement_days = @ack_days,
                           response_days = @days,
                           updated_by = @admin,
                           updated_at = NOW()
                     WHERE lower(category) = lower(@category)
                    """,
                    connection,
                    transaction);
                update.Parameters.AddWithValue("category", category.Trim());
                update.Parameters.AddWithValue("authority", request.AuthorityId);
                update.Parameters.Add("backup", NpgsqlTypes.NpgsqlDbType.Uuid).Value =
                    request.BackupAuthorityId is Guid updateBackup ? updateBackup : DBNull.Value;
                update.Parameters.AddWithValue("active", request.IsActive);
                update.Parameters.AddWithValue("ack_days", request.AcknowledgementDays);
                update.Parameters.AddWithValue("days", request.ResponseDays);
                update.Parameters.AddWithValue("admin", admin.Id);
                await update.ExecuteNonQueryAsync(cancellationToken);
            }

            await using (var history = new NpgsqlCommand(
                """
                INSERT INTO complaint_route_history (
                    id, category, previous_authority_id, new_authority_id,
                    previous_backup_id, new_backup_id, changed_by, reason
                )
                VALUES (@id, lower(@category), @previous, @new, @previous_backup,
                        @new_backup, @admin, @reason)
                """,
                connection,
                transaction))
            {
                history.Parameters.AddWithValue("id", Guid.NewGuid());
                history.Parameters.AddWithValue("category", category.Trim());
                history.Parameters.Add("previous", NpgsqlTypes.NpgsqlDbType.Uuid).Value =
                    (object?)previousAuthorityId ?? DBNull.Value;
                history.Parameters.AddWithValue("new", request.AuthorityId);
                history.Parameters.Add("previous_backup", NpgsqlTypes.NpgsqlDbType.Uuid).Value =
                    (object?)previousBackupId ?? DBNull.Value;
                history.Parameters.Add("new_backup", NpgsqlTypes.NpgsqlDbType.Uuid).Value =
                    request.BackupAuthorityId is Guid historyBackup ? historyBackup : DBNull.Value;
                history.Parameters.AddWithValue("admin", admin.Id);
                history.Parameters.AddWithValue(
                    "reason",
                    string.IsNullOrWhiteSpace(request.Reason) ? "Route configuration updated." : request.Reason.Trim());
                await history.ExecuteNonQueryAsync(cancellationToken);
            }
            await transaction.CommitAsync(cancellationToken);
            return Results.NoContent();
        });

        app.MapPost("/api/v1/admin/complaints/{postId:guid}/assign", async (
            Guid postId,
            ComplaintAssignmentRequest request,
            HttpContext context,
            NpgsqlDataSource source,
            CancellationToken cancellationToken) =>
        {
            var admin = context.User();
            if (admin?.Role != "admin") return ApiResults.Forbidden();
            if (string.IsNullOrWhiteSpace(request.Reason) || request.Reason.Trim().Length > 1000)
                return Results.BadRequest(new { error = "A reassignment reason of 1,000 characters or fewer is required." });
            await using var connection = await source.OpenConnectionAsync(cancellationToken);
            await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
            Guid? fromAuthorityId;
            await using (var post = new NpgsqlCommand(
                """
                SELECT aa.authority_id
                  FROM posts p
                  LEFT JOIN authority_assignments aa ON aa.post_id = p.id
                 WHERE p.id = @post AND p.post_type = 'complaint'
                 FOR UPDATE OF p
                """,
                connection,
                transaction))
            {
                post.Parameters.AddWithValue("post", postId);
                await using var reader = await post.ExecuteReaderAsync(cancellationToken);
                if (!await reader.ReadAsync(cancellationToken))
                    return Results.NotFound(new { error = "Complaint not found." });
                fromAuthorityId = reader.IsDBNull(0) ? null : reader.GetGuid(0);
            }
            await using var validAuthority = new NpgsqlCommand(
                """
                SELECT campussync_authority_can_receive_complaint(@authority, @post)
                """,
                connection,
                transaction);
            validAuthority.Parameters.AddWithValue("authority", request.AuthorityId);
            validAuthority.Parameters.AddWithValue("post", postId);
            if (!(bool)(await validAuthority.ExecuteScalarAsync(cancellationToken) ?? false))
                return Results.BadRequest(new
                {
                    error = "The target authority is inactive or lacks permission to handle this complaint."
                });

            if (fromAuthorityId == request.AuthorityId)
            {
                await transaction.CommitAsync(cancellationToken);
                return Results.NoContent();
            }
            await using (var updateAssignment = new NpgsqlCommand(
                """
                INSERT INTO authority_assignments (post_id, authority_id, assigned_at)
                VALUES (@post, @authority, NOW())
                ON CONFLICT (post_id) DO UPDATE
                    SET authority_id = EXCLUDED.authority_id,
                        assigned_at = EXCLUDED.assigned_at,
                        handler_account_id = NULL
                """,
                connection,
                transaction))
            {
                updateAssignment.Parameters.AddWithValue("post", postId);
                updateAssignment.Parameters.AddWithValue("authority", request.AuthorityId);
                await updateAssignment.ExecuteNonQueryAsync(cancellationToken);
            }
            await using (var closeHistory = new NpgsqlCommand(
                """
                UPDATE complaint_assignment_history SET ended_at = NOW()
                 WHERE post_id = @post AND ended_at IS NULL
                """,
                connection,
                transaction))
            {
                closeHistory.Parameters.AddWithValue("post", postId);
                await closeHistory.ExecuteNonQueryAsync(cancellationToken);
            }
            await using (var history = new NpgsqlCommand(
                """
                INSERT INTO complaint_assignment_history (
                    id, post_id, from_authority_id, to_authority_id, changed_by, source, reason
                )
                VALUES (@id, @post, @from, @to, @admin, 'admin', @reason)
                """,
                connection,
                transaction))
            {
                history.Parameters.AddWithValue("id", Guid.NewGuid());
                history.Parameters.AddWithValue("post", postId);
                history.Parameters.Add("from", NpgsqlTypes.NpgsqlDbType.Uuid).Value =
                    (object?)fromAuthorityId ?? DBNull.Value;
                history.Parameters.AddWithValue("to", request.AuthorityId);
                history.Parameters.AddWithValue("admin", admin.Id);
                history.Parameters.AddWithValue("reason", request.Reason.Trim());
                await history.ExecuteNonQueryAsync(cancellationToken);
            }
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
            notification.Parameters.AddWithValue("authority", request.AuthorityId);
            notification.Parameters.AddWithValue("post", postId);
            await notification.ExecuteNonQueryAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return Results.NoContent();
        });

        app.MapGet("/api/v1/admin/reports", async (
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
                       p.id, p.title, p.body, reporter.id, reporter.display_name,
                       p.author_id, target.display_name
                  FROM post_reports r
                  JOIN posts p ON p.id = r.post_id
                  JOIN accounts reporter ON reporter.id = r.reporter_id
                  LEFT JOIN accounts target ON target.id = p.author_id
                 WHERE (@status IS NULL OR r.status = @status)
                 ORDER BY r.created_at DESC
                 LIMIT 500
                """,
                connection);
            command.Parameters.AddWithValue("status", (object?)Normalize(status) ?? DBNull.Value);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            var reports = new List<object>();
            while (await reader.ReadAsync(cancellationToken))
            {
                reports.Add(new
                {
                    id = reader.GetGuid(0),
                    reason = reader.GetString(1),
                    status = reader.GetString(2),
                    adminNotes = reader.IsDBNull(3) ? null : reader.GetString(3),
                    createdAt = reader.GetDateTime(4),
                    post = new
                    {
                        id = reader.GetGuid(5),
                        title = reader.GetString(6),
                        body = reader.GetString(7),
                        authorId = reader.IsDBNull(10) ? (Guid?)null : reader.GetGuid(10),
                        author = reader.IsDBNull(11) ? "[deleted]" : reader.GetString(11)
                    },
                    reporter = new
                    {
                        id = reader.GetGuid(8),
                        displayName = reader.GetString(9)
                    }
                });
            }
            return Results.Ok(reports);
        });

        app.MapPost("/api/v1/admin/reports/{reportId:guid}/review", async (
            Guid reportId,
            ReportReviewRequest request,
            HttpContext context,
            NpgsqlDataSource source,
            CancellationToken cancellationToken) =>
        {
            var admin = context.User();
            if (admin?.Role != "admin") return ApiResults.Forbidden();
            if (string.IsNullOrWhiteSpace(request.Action))
                return Results.BadRequest(new { error = "An action is required." });
            var action = request.Action.Trim().ToLowerInvariant();
            if (action is not ("dismiss" or "remove_post" or "block_account" or "temporary_ban") ||
                (action == "temporary_ban" && (request.BanDays is null or < 1 or > 3650)))
            {
                return Results.BadRequest(new { error = "Choose a valid moderation action and ban duration." });
            }
            await using var connection = await source.OpenConnectionAsync(cancellationToken);
            await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
            await using var report = new NpgsqlCommand(
                """
                SELECT post_id, author_id
                  FROM post_reports r JOIN posts p ON p.id = r.post_id
                 WHERE r.id = @report AND r.status = 'pending'
                 FOR UPDATE OF r, p
                """,
                connection,
                transaction);
            report.Parameters.AddWithValue("report", reportId);
            await using var reader = await report.ExecuteReaderAsync(cancellationToken);
            if (!await reader.ReadAsync(cancellationToken)) return Results.NotFound();
            var postId = reader.GetGuid(0);
            var targetId = reader.IsDBNull(1) ? (Guid?)null : reader.GetGuid(1);
            await reader.CloseAsync();

            if (action == "remove_post")
            {
                await using var remove = new NpgsqlCommand(
                    "UPDATE posts SET is_removed = TRUE, updated_at = NOW() WHERE id = @post",
                    connection,
                    transaction);
                remove.Parameters.AddWithValue("post", postId);
                await remove.ExecuteNonQueryAsync(cancellationToken);
            }
            else if (action is "block_account" or "temporary_ban")
            {
                if (targetId is null) return Results.Conflict(new { error = "The post has no account author." });
                await using var block = new NpgsqlCommand(
                    action == "block_account"
                        ? "UPDATE accounts SET is_blocked = TRUE WHERE id = @account"
                        : "UPDATE accounts SET banned_until = NOW() + @duration WHERE id = @account",
                    connection,
                    transaction);
                block.Parameters.AddWithValue("account", targetId.Value);
                if (action == "temporary_ban")
                    block.Parameters.AddWithValue("duration", TimeSpan.FromDays(request.BanDays!.Value));
                await block.ExecuteNonQueryAsync(cancellationToken);
            }

            var reportStatus = action == "dismiss" ? "dismissed" : "actioned";
            await using (var updateReport = new NpgsqlCommand(
                """
                UPDATE post_reports
                   SET status = @status, admin_notes = @notes, reviewed_at = NOW()
                 WHERE id = @report
                """,
                connection,
                transaction))
            {
                updateReport.Parameters.AddWithValue("status", reportStatus);
                updateReport.Parameters.AddWithValue("notes", (object?)request.Notes ?? DBNull.Value);
                updateReport.Parameters.AddWithValue("report", reportId);
                await updateReport.ExecuteNonQueryAsync(cancellationToken);
            }
            await using (var actionLog = new NpgsqlCommand(
                """
                INSERT INTO moderation_actions (
                    id, admin_id, target_account_id, post_id, action, expires_at, notes
                )
                VALUES (
                    @id, @admin, @target, @post, @action,
                    CASE WHEN @action = 'temporary_ban' THEN NOW() + @duration ELSE NULL END,
                    @notes
                )
                """,
                connection,
                transaction))
            {
                actionLog.Parameters.AddWithValue("id", Guid.NewGuid());
                actionLog.Parameters.AddWithValue("admin", admin.Id);
                actionLog.Parameters.AddWithValue("target", (object?)targetId ?? DBNull.Value);
                actionLog.Parameters.AddWithValue("post", postId);
                var logAction = action switch
                {
                    "dismiss" => "dismiss_report",
                    "remove_post" => "remove_post",
                    "block_account" => "block_account",
                    "temporary_ban" => "temporary_ban",
                    _ => action
                };
                actionLog.Parameters.AddWithValue("action", logAction);
                actionLog.Parameters.AddWithValue(
                    "duration",
                    action == "temporary_ban" ? TimeSpan.FromDays(request.BanDays!.Value) : TimeSpan.Zero);
                actionLog.Parameters.AddWithValue("notes", (object?)request.Notes ?? DBNull.Value);
                await actionLog.ExecuteNonQueryAsync(cancellationToken);
            }
            if (action is "block_account" or "temporary_ban" && targetId is Guid blockedTarget)
            {
                await using var revokeSessions = new NpgsqlCommand(
                    "DELETE FROM auth_sessions WHERE account_id = @target",
                    connection,
                    transaction);
                revokeSessions.Parameters.AddWithValue("target", blockedTarget);
                await revokeSessions.ExecuteNonQueryAsync(cancellationToken);
            }
            await transaction.CommitAsync(cancellationToken);
            return Results.NoContent();
        });

        app.MapGet("/api/v1/admin/events", async (
            HttpContext context,
            NpgsqlDataSource source,
            CancellationToken cancellationToken) =>
        {
            if (context.User()?.Role != "admin") return ApiResults.Forbidden();
            await using var connection = await source.OpenConnectionAsync(cancellationToken);
            await using var command = new NpgsqlCommand(
                """
                SELECT p.id, p.author_display_name, p.title, p.body, p.created_at,
                       ed.venue, ed.starts_at, ed.ends_at, ed.category
                  FROM event_submissions es JOIN posts p ON p.id = es.post_id
                  LEFT JOIN event_details ed ON ed.post_id = p.id
                 WHERE es.approval_status = 'pending'
                 ORDER BY p.created_at
                """,
                connection);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            var events = new List<object>();
            while (await reader.ReadAsync(cancellationToken))
            {
                events.Add(new
                {
                    id = reader.GetGuid(0),
                    author = reader.GetString(1),
                    title = reader.GetString(2),
                    body = reader.GetString(3),
                    createdAt = reader.GetDateTime(4),
                    venue = reader.IsDBNull(5) ? null : reader.GetString(5),
                    startsAt = reader.IsDBNull(6) ? (DateTime?)null : reader.GetDateTime(6),
                    endsAt = reader.IsDBNull(7) ? (DateTime?)null : reader.GetDateTime(7),
                    category = reader.IsDBNull(8) ? null : reader.GetString(8)
                });
            }
            return Results.Ok(events);
        });

        app.MapPost("/api/v1/admin/events/{postId:guid}/decision", async (
            Guid postId,
            EventDecisionRequest request,
            HttpContext context,
            NpgsqlDataSource source,
            CancellationToken cancellationToken) =>
        {
            var admin = context.User();
            if (admin?.Role != "admin") return ApiResults.Forbidden();
            if (string.IsNullOrWhiteSpace(request.Decision))
                return Results.BadRequest(new { error = "A decision is required." });
            var decision = request.Decision.Trim().ToLowerInvariant();
            if (decision is not ("approved" or "rejected"))
                return Results.BadRequest(new { error = "Decision must be approved or rejected." });
            await using var connection = await source.OpenConnectionAsync(cancellationToken);
            await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
            await using var update = new NpgsqlCommand(
                """
                UPDATE event_submissions
                   SET approval_status = @decision, reviewed_by = @admin, reviewed_at = NOW()
                 WHERE post_id = @post AND approval_status = 'pending'
                """,
                connection,
                transaction);
            update.Parameters.AddWithValue("decision", decision);
            update.Parameters.AddWithValue("admin", admin.Id);
            update.Parameters.AddWithValue("post", postId);
            if (await update.ExecuteNonQueryAsync(cancellationToken) == 0)
                return Results.NotFound();
            await using var post = new NpgsqlCommand(
                """
                UPDATE posts SET status = @status, visibility = @visibility, updated_at = NOW()
                 WHERE id = @post
                """,
                connection,
                transaction);
            var newVisibility = decision == "approved" ? "public" : "private";
            var newStatus = decision == "approved" ? "posted" : "discussion";
            post.Parameters.AddWithValue("status", newStatus);
            post.Parameters.AddWithValue("visibility", newVisibility);
            post.Parameters.AddWithValue("post", postId);
            await post.ExecuteNonQueryAsync(cancellationToken);
            await using var notify = new NpgsqlCommand(
                """
                INSERT INTO user_notifications (
                    id, account_id, post_id, notification_type, body
                )
                SELECT gen_random_uuid(), author_id, id, 'event_update', @body
                  FROM posts
                 WHERE id = @post AND author_id IS NOT NULL
                """,
                connection,
                transaction);
            notify.Parameters.AddWithValue(
                "body",
                decision == "approved"
                    ? "Your event has been approved."
                    : "Your event submission was not approved.");
            notify.Parameters.AddWithValue("post", postId);
            await notify.ExecuteNonQueryAsync(cancellationToken);
            if (decision == "approved")
            {
                await using var societyFollowers = new NpgsqlCommand(
                    """
                    INSERT INTO user_notifications (
                        id, account_id, post_id, notification_type, body
                    )
                    SELECT gen_random_uuid(), follow.follower_id, p.id, 'event_update',
                           p.author_display_name || ' has a new approved event.'
                      FROM posts p
                      JOIN accounts society ON society.id = p.author_id AND society.role = 'society'
                      JOIN follows follow ON follow.followed_id = p.author_id
                     WHERE p.id = @post AND follow.follower_id <> p.author_id
                    """, connection, transaction);
                societyFollowers.Parameters.AddWithValue("post", postId);
                await societyFollowers.ExecuteNonQueryAsync(cancellationToken);
            }
            await transaction.CommitAsync(cancellationToken);
            return Results.NoContent();
        });

        app.MapPost("/api/v1/complaint-groups/merge", async (
            MergeRequest request,
            HttpContext context,
            NpgsqlDataSource source,
            CancellationToken cancellationToken) =>
        {
            var user = context.User();
            if (user is null) return Results.Unauthorized();
            if (user.Role is not ("admin" or "authority")) return ApiResults.Forbidden();
            if (string.IsNullOrWhiteSpace(request.Reason) || request.Reason.Trim().Length > 1000)
                return Results.BadRequest(new { error = "A merge reason of 1,000 characters or fewer is required." });
            if (request.PostIds is not { Count: >= 2 })
                return Results.BadRequest(new { error = "Select at least two complaints to merge." });
            var postIds = request.PostIds.Distinct().ToArray();
            if (postIds.Length < 2)
                return Results.BadRequest(new { error = "Select at least two complaints to merge." });

            await using var connection = await source.OpenConnectionAsync(cancellationToken);
            await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
            await using var query = new NpgsqlCommand(
                """
                SELECT p.id, p.merged_group_id, p.created_at, p.status FROM posts p
                 WHERE p.id = ANY(@ids) AND p.post_type = 'complaint'
                   AND campussync_can_merge_complaint(@authority, @role, p.id)
                 FOR UPDATE OF p
                """,
                connection,
                transaction);
            query.Parameters.AddWithValue("ids", postIds);
            query.Parameters.AddWithValue("role", user.Role);
            query.Parameters.AddWithValue("authority", user.Id);
            var found = new List<(Guid Id, Guid? Group, DateTime CreatedAt, string Status)>();
            await using (var reader = await query.ExecuteReaderAsync(cancellationToken))
            {
                while (await reader.ReadAsync(cancellationToken))
                    found.Add((
                        reader.GetGuid(0),
                        reader.IsDBNull(1) ? null : reader.GetGuid(1),
                        reader.GetDateTime(2),
                        reader.GetString(3)));
            }
            if (found.Count != postIds.Length)
                return Results.NotFound(new { error = "One or more complaints were not found or are not accessible." });
            if (found.Select(item => item.Status).Distinct(StringComparer.Ordinal).Count() > 1)
                return Results.Conflict(new { error = "Complaints with different statuses cannot be merged together." });

            var existingGroups = found.Where(item => item.Group.HasValue)
                .Select(item => item.Group!.Value).Distinct().ToArray();
            if (existingGroups.Length > 0)
            {
                await using var hiddenGroupMember = new NpgsqlCommand(
                    """
                    SELECT EXISTS (
                        SELECT 1 FROM posts p
                         WHERE p.merged_group_id = ANY(@groups)
                           AND NOT campussync_can_merge_complaint(@actor, @role, p.id)
                    )
                    """,
                    connection,
                    transaction);
                hiddenGroupMember.Parameters.AddWithValue("groups", existingGroups);
                hiddenGroupMember.Parameters.AddWithValue("actor", user.Id);
                hiddenGroupMember.Parameters.AddWithValue("role", user.Role);
                if ((bool)(await hiddenGroupMember.ExecuteScalarAsync(cancellationToken) ?? false))
                    return Results.NotFound(new { error = "One or more group members are not accessible for merging." });
            }
            Guid groupId;
            var groupStatus = found.OrderBy(item => item.CreatedAt).ThenBy(item => item.Id).First().Status;
            if (existingGroups.Length > 0)
            {
                groupId = existingGroups.OrderBy(id => id).First();
                await using var groupQuery = new NpgsqlCommand(
                    "SELECT status FROM complaint_groups WHERE id = @group FOR UPDATE",
                    connection,
                    transaction);
                groupQuery.Parameters.AddWithValue("group", groupId);
                groupStatus = (string)(await groupQuery.ExecuteScalarAsync(cancellationToken)
                    ?? groupStatus);
            }
            else
            {
                groupId = Guid.NewGuid();
                await using var createGroup = new NpgsqlCommand(
                    """
                    INSERT INTO complaint_groups (id, canonical_post_id, merge_source, status)
                    VALUES (@id, @canonical, 'admin', @status)
                    """,
                    connection,
                    transaction);
                createGroup.Parameters.AddWithValue("id", groupId);
                createGroup.Parameters.AddWithValue(
                    "canonical",
                    found.OrderBy(item => item.CreatedAt).ThenBy(item => item.Id).First().Id);
                createGroup.Parameters.AddWithValue("status", groupStatus);
                await createGroup.ExecuteNonQueryAsync(cancellationToken);
            }

            foreach (var oldGroup in existingGroups.Where(id => id != groupId))
            {
                await using (var auditMovedMembers = new NpgsqlCommand(
                    """
                    INSERT INTO complaint_merge_events (
                        id, group_id, post_id, action, actor_id, reason
                    )
                    SELECT gen_random_uuid(), @target, gm.post_id, 'merged', @actor, @reason
                      FROM complaint_group_members gm
                     WHERE gm.group_id = @old
                    """,
                    connection,
                    transaction))
                {
                    auditMovedMembers.Parameters.AddWithValue("target", groupId);
                    auditMovedMembers.Parameters.AddWithValue("actor", user.Id);
                    auditMovedMembers.Parameters.AddWithValue("reason", request.Reason!.Trim());
                    auditMovedMembers.Parameters.AddWithValue("old", oldGroup);
                    await auditMovedMembers.ExecuteNonQueryAsync(cancellationToken);
                }
                await using var moveMembers = new NpgsqlCommand(
                    "UPDATE complaint_group_members SET group_id = @target WHERE group_id = @old",
                    connection,
                    transaction);
                moveMembers.Parameters.AddWithValue("target", groupId);
                moveMembers.Parameters.AddWithValue("old", oldGroup);
                await moveMembers.ExecuteNonQueryAsync(cancellationToken);
                await using var movePosts = new NpgsqlCommand(
                    """
                    UPDATE posts SET merged_group_id = @target, status = @status
                     WHERE merged_group_id = @old
                    """,
                    connection,
                    transaction);
                movePosts.Parameters.AddWithValue("target", groupId);
                movePosts.Parameters.AddWithValue("old", oldGroup);
                movePosts.Parameters.AddWithValue("status", groupStatus);
                await movePosts.ExecuteNonQueryAsync(cancellationToken);
                await using var preserveEvents = new NpgsqlCommand(
                    "UPDATE complaint_merge_events SET group_id = @target WHERE group_id = @old",
                    connection,
                    transaction);
                preserveEvents.Parameters.AddWithValue("target", groupId);
                preserveEvents.Parameters.AddWithValue("old", oldGroup);
                await preserveEvents.ExecuteNonQueryAsync(cancellationToken);
                await using var deleteGroup = new NpgsqlCommand(
                    "DELETE FROM complaint_groups WHERE id = @old",
                    connection,
                    transaction);
                deleteGroup.Parameters.AddWithValue("old", oldGroup);
                await deleteGroup.ExecuteNonQueryAsync(cancellationToken);
            }

            foreach (var item in found)
            {
                await using var update = new NpgsqlCommand(
                    """
                    UPDATE posts SET merged_group_id = @group, status = @status WHERE id = @post
                    """,
                    connection,
                    transaction);
                update.Parameters.AddWithValue("group", groupId);
                update.Parameters.AddWithValue("status", groupStatus);
                update.Parameters.AddWithValue("post", item.Id);
                await update.ExecuteNonQueryAsync(cancellationToken);
                await PostEndpoints.AddGroupMemberAsync(
                    connection, transaction, groupId, item.Id, cancellationToken);
                await using var mergeEvent = new NpgsqlCommand(
                    """
                    INSERT INTO complaint_merge_events (
                        id, group_id, post_id, action, actor_id, reason
                    )
                    VALUES (@id, @group, @post, 'merged', @actor, @reason)
                    """,
                    connection,
                    transaction);
                mergeEvent.Parameters.AddWithValue("id", Guid.NewGuid());
                mergeEvent.Parameters.AddWithValue("group", groupId);
                mergeEvent.Parameters.AddWithValue("post", item.Id);
                mergeEvent.Parameters.AddWithValue("actor", user.Id);
                mergeEvent.Parameters.AddWithValue("reason", request.Reason!.Trim());
                await mergeEvent.ExecuteNonQueryAsync(cancellationToken);
            }
            await using var markAdminMerge = new NpgsqlCommand(
                "UPDATE complaint_groups SET merge_source = 'admin' WHERE id = @group",
                connection,
                transaction);
            markAdminMerge.Parameters.AddWithValue("group", groupId);
            await markAdminMerge.ExecuteNonQueryAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return Results.Ok(new { groupId, mergedPostIds = postIds });
        });

        app.MapPost("/api/v1/complaint-groups/{groupId:guid}/unmerge", async (
            Guid groupId,
            UnmergeRequest request,
            HttpContext context,
            NpgsqlDataSource source,
            CancellationToken cancellationToken) =>
        {
            var user = context.User();
            if (user is null) return Results.Unauthorized();
            if (user.Role is not ("admin" or "authority")) return ApiResults.Forbidden();
            if (string.IsNullOrWhiteSpace(request.Reason) || request.Reason.Trim().Length > 1000)
                return Results.BadRequest(new { error = "An unmerge reason of 1,000 characters or fewer is required." });

            await using var connection = await source.OpenConnectionAsync(cancellationToken);
            await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
            await using var target = new NpgsqlCommand(
                """
                SELECT p.id, cg.canonical_post_id
                  FROM posts p
                  JOIN complaint_group_members gm ON gm.post_id = p.id
                  JOIN complaint_groups cg ON cg.id = gm.group_id
                 WHERE p.id = @post AND gm.group_id = @group
                   AND campussync_can_merge_complaint(@actor, @role, p.id)
                 FOR UPDATE OF p, cg
                """,
                connection,
                transaction);
            target.Parameters.AddWithValue("post", request.PostId);
            target.Parameters.AddWithValue("group", groupId);
            target.Parameters.AddWithValue("actor", user.Id);
            target.Parameters.AddWithValue("role", user.Role);
            await using var targetReader = await target.ExecuteReaderAsync(cancellationToken);
            if (!await targetReader.ReadAsync(cancellationToken))
                return Results.NotFound(new { error = "Complaint group or member not found." });
            var wasCanonical = targetReader.GetGuid(1) == request.PostId;
            await targetReader.CloseAsync();

            await using (var audit = new NpgsqlCommand(
                """
                INSERT INTO complaint_merge_events (
                    id, group_id, post_id, action, actor_id, reason
                )
                VALUES (@id, @group, @post, 'unmerged', @actor, @reason)
                """,
                connection,
                transaction))
            {
                audit.Parameters.AddWithValue("id", Guid.NewGuid());
                audit.Parameters.AddWithValue("group", groupId);
                audit.Parameters.AddWithValue("post", request.PostId);
                audit.Parameters.AddWithValue("actor", user.Id);
                audit.Parameters.AddWithValue("reason", request.Reason.Trim());
                await audit.ExecuteNonQueryAsync(cancellationToken);
            }
            await using (var detachPost = new NpgsqlCommand(
                """
                UPDATE posts SET merged_group_id = NULL, updated_at = NOW()
                 WHERE id = @post
                """,
                connection,
                transaction))
            {
                detachPost.Parameters.AddWithValue("post", request.PostId);
                await detachPost.ExecuteNonQueryAsync(cancellationToken);
            }
            await using (var removeMember = new NpgsqlCommand(
                "DELETE FROM complaint_group_members WHERE group_id = @group AND post_id = @post",
                connection,
                transaction))
            {
                removeMember.Parameters.AddWithValue("group", groupId);
                removeMember.Parameters.AddWithValue("post", request.PostId);
                await removeMember.ExecuteNonQueryAsync(cancellationToken);
            }

            Guid? nextCanonical = null;
            var remainingCount = 0;
            await using (var remaining = new NpgsqlCommand(
                """
                SELECT gm.post_id
                  FROM complaint_group_members gm
                  JOIN posts p ON p.id = gm.post_id
                 WHERE gm.group_id = @group
                 ORDER BY p.created_at, gm.post_id
                """,
                connection,
                transaction))
            {
                remaining.Parameters.AddWithValue("group", groupId);
                await using var remainingReader = await remaining.ExecuteReaderAsync(cancellationToken);
                while (await remainingReader.ReadAsync(cancellationToken))
                {
                    remainingCount++;
                    if (nextCanonical is null) nextCanonical = remainingReader.GetGuid(0);
                }
            }

            if (remainingCount <= 1)
            {
                if (nextCanonical is Guid loneMember)
                {
                    await using var detachRemaining = new NpgsqlCommand(
                        "UPDATE posts SET merged_group_id = NULL, updated_at = NOW() WHERE id = @post",
                        connection,
                        transaction);
                    detachRemaining.Parameters.AddWithValue("post", loneMember);
                    await detachRemaining.ExecuteNonQueryAsync(cancellationToken);
                }
                await using var deleteGroup = new NpgsqlCommand(
                    "DELETE FROM complaint_groups WHERE id = @group",
                    connection,
                    transaction);
                deleteGroup.Parameters.AddWithValue("group", groupId);
                await deleteGroup.ExecuteNonQueryAsync(cancellationToken);
            }
            else if (wasCanonical && nextCanonical is Guid replacement)
            {
                await using var updateCanonical = new NpgsqlCommand(
                    "UPDATE complaint_groups SET canonical_post_id = @post WHERE id = @group",
                    connection,
                    transaction);
                updateCanonical.Parameters.AddWithValue("post", replacement);
                updateCanonical.Parameters.AddWithValue("group", groupId);
                await updateCanonical.ExecuteNonQueryAsync(cancellationToken);
                await using var auditCanonical = new NpgsqlCommand(
                    """
                    INSERT INTO complaint_merge_events (
                        id, group_id, post_id, action, actor_id, reason
                    )
                    VALUES (@id, @group, @post, 'canonical_changed', @actor, @reason)
                    """,
                    connection,
                    transaction);
                auditCanonical.Parameters.AddWithValue("id", Guid.NewGuid());
                auditCanonical.Parameters.AddWithValue("group", groupId);
                auditCanonical.Parameters.AddWithValue("post", replacement);
                auditCanonical.Parameters.AddWithValue("actor", user.Id);
                auditCanonical.Parameters.AddWithValue("reason", request.Reason.Trim());
                await auditCanonical.ExecuteNonQueryAsync(cancellationToken);
            }

            await transaction.CommitAsync(cancellationToken);
            return Results.NoContent();
        });

        app.MapGet("/api/v1/admin/dashboard", async (
            HttpContext context,
            NpgsqlDataSource source,
            CancellationToken cancellationToken) =>
        {
            if (context.User()?.Role != "admin") return ApiResults.Forbidden();
            await using var connection = await source.OpenConnectionAsync(cancellationToken);
            await using var command = new NpgsqlCommand(
                """
                SELECT
                    (SELECT count(*) FROM post_reports WHERE status = 'pending')
                      + (SELECT count(*) FROM comment_reports WHERE status = 'pending')
                        AS pending_reports,
                    (SELECT count(*) FROM event_submissions WHERE approval_status = 'pending') AS pending_events,
                    (SELECT count(*) FROM posts WHERE post_type = 'complaint' AND status = 'posted') AS posted,
                    (SELECT count(*) FROM posts WHERE post_type = 'complaint' AND status = 'working') AS working,
                    (SELECT count(*) FROM posts WHERE post_type = 'complaint' AND status = 'resolved') AS resolved,
                    (SELECT count(*) FROM accounts WHERE role = 'student' AND is_verified) AS students,
                    (SELECT count(*) FROM complaint_groups) AS merged_groups,
                    (
                        SELECT count(*)
                          FROM posts p
                          LEFT JOIN authority_assignments aa ON aa.post_id = p.id
                          LEFT JOIN accounts assignee ON assignee.id = aa.authority_id
                         WHERE p.post_type = 'complaint'
                           AND p.status IN ('posted', 'working')
                           AND (
                               aa.authority_id IS NULL
                               OR assignee.role = 'admin'
                               OR NOT assignee.is_verified
                               OR assignee.is_blocked
                               OR assignee.is_demo
                               OR assignee.banned_until > NOW()
                           )
                           AND NOT EXISTS (
                               SELECT 1 FROM complaint_groups cg
                                WHERE cg.id = p.merged_group_id
                                  AND cg.canonical_post_id <> p.id
                           )
                    ) AS action_required_complaints,
                    (
                        SELECT count(*)
                          FROM posts p
                          JOIN authority_assignments aa ON aa.post_id = p.id
                          JOIN accounts assigned_admin ON assigned_admin.id = aa.authority_id
                         WHERE p.post_type = 'complaint'
                           AND p.status IN ('posted', 'working')
                           AND assigned_admin.role = 'admin'
                           AND EXISTS (
                               SELECT 1 FROM complaint_escalations e
                                WHERE e.post_id = p.id
                                  AND e.to_authority_id = aa.authority_id
                           )
                           AND NOT EXISTS (
                               SELECT 1 FROM complaint_groups cg
                                WHERE cg.id = p.merged_group_id
                                  AND cg.canonical_post_id <> p.id
                           )
                    ) AS fallback_escalations,
                    (
                        SELECT count(*)
                          FROM email_delivery_failures
                         WHERE failed_at > NOW() - INTERVAL '24 hours'
                    ) AS failed_email_deliveries
                """,
                connection);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            await reader.ReadAsync(cancellationToken);
            return Results.Ok(new
            {
                pendingReports = reader.GetInt64(0),
                pendingEvents = reader.GetInt64(1),
                postedComplaints = reader.GetInt64(2),
                workingComplaints = reader.GetInt64(3),
                resolvedComplaints = reader.GetInt64(4),
                verifiedStudents = reader.GetInt64(5),
                mergedGroups = reader.GetInt64(6),
                actionRequiredComplaints = reader.GetInt64(7),
                fallbackEscalations = reader.GetInt64(8),
                failedEmailDeliveries = reader.GetInt64(9)
            });
        });
    }

    private static async Task RecordPermissionRemovalsAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        Guid accountId,
        string permissionKey,
        Guid adminId,
        CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand(
            """
            INSERT INTO authority_permission_audit (
                id, source_grant_id, account_id, permission_key, scope_type,
                scope_department, action, changed_by
            )
            SELECT gen_random_uuid(), g.id, g.account_id, g.permission_key,
                   g.scope_type, g.scope_department, 'revoked', @admin
              FROM authority_permission_grants g
             WHERE g.account_id = @account AND g.permission_key = @key
            ON CONFLICT DO NOTHING
            """,
            connection,
            transaction);
        command.Parameters.AddWithValue("account", accountId);
        command.Parameters.AddWithValue("key", permissionKey);
        command.Parameters.AddWithValue("admin", adminId);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private static async Task RecordPermissionGrantAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        Guid grantId,
        Guid accountId,
        string permissionKey,
        string scopeType,
        string? scopeDepartment,
        Guid adminId,
        CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand(
            """
            INSERT INTO authority_permission_audit (
                id, source_grant_id, account_id, permission_key, scope_type,
                scope_department, action, changed_by
            )
            VALUES (@id, @grant, @account, @key, @scope, @department, 'granted', @admin)
            """,
            connection,
            transaction);
        command.Parameters.AddWithValue("id", Guid.NewGuid());
        command.Parameters.AddWithValue("grant", grantId);
        command.Parameters.AddWithValue("account", accountId);
        command.Parameters.AddWithValue("key", permissionKey);
        command.Parameters.AddWithValue("scope", scopeType);
        command.Parameters.AddWithValue(
            "department",
            (object?)scopeDepartment ?? DBNull.Value);
        command.Parameters.AddWithValue("admin", adminId);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private static bool IsValidPermissionGrant(AuthorityPermissionGrantRequest grant)
    {
        var permissionKey = grant.PermissionKey?.Trim();
        var scopeType = grant.ScopeType?.Trim();
        var allowedScopes = permissionKey switch
        {
            "complaint.view_assigned" or "complaint.update_assigned" or "complaint.merge_assigned" =>
                new[] { "assigned" },
            "complaint.view_department" => new[] { "department" },
            "complaint.view_branch" => new[] { "branch" },
            "complaint.reassign_department" => new[] { "department", "branch" },
            "complaint.view_sensitive" => new[] { "assigned", "department", "branch" },
            "announcement.publish" or "leaderboard.view" => new[] { "global" },
            "analytics.view_branch" => new[] { "branch", "global" },
            _ => []
        };
        if (scopeType is null || !allowedScopes.Contains(scopeType, StringComparer.Ordinal))
            return false;
        return scopeType == "department"
            ? !string.IsNullOrWhiteSpace(grant.ScopeDepartment)
            : string.IsNullOrWhiteSpace(grant.ScopeDepartment);
    }

    private static string? Normalize(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim().ToLowerInvariant();
}
