using Npgsql;

namespace CampusSync.Api;

internal static class MetadataEndpoints
{
    public static void MapMetadataEndpoints(this WebApplication app)
    {
        MapLookupEndpoints(app, "departments", "departments");
        // GET /api/v1/complaint-categories is owned by PostEndpoints so it stays aligned
        // with complaint_routes and BaseComplaintCategories (the ML taxonomy).
        MapLookupEndpoints(app, "complaint-categories", "complaint_categories", includeGet: false);
        MapLookupEndpoints(app, "society-categories", "society_categories");

        app.MapPut("/api/v1/admin/staff/{accountId:guid}/sensitive-access", async (
            Guid accountId,
            SensitiveAccessRequest request,
            HttpContext context,
            NpgsqlDataSource source,
            CancellationToken cancellationToken) =>
        {
            var admin = context.User();
            if (admin?.Role != "admin") return ApiResults.Forbidden();

            await using var connection = await source.OpenConnectionAsync(cancellationToken);
            await using var command = new NpgsqlCommand(
                """
                UPDATE accounts
                   SET can_view_sensitive_cases = @enabled
                 WHERE id = @id
                """,
                connection);
            command.Parameters.AddWithValue("enabled", request.Enabled);
            command.Parameters.AddWithValue("id", accountId);
            var updated = await command.ExecuteNonQueryAsync(cancellationToken);
            return updated == 0
                ? Results.NotFound(new { error = "Account not found." })
                : Results.Ok(new { accountId, canViewSensitiveCases = request.Enabled });
        });

        app.MapGet("/api/v1/polls", async (
            HttpContext context,
            NpgsqlDataSource source,
            CancellationToken cancellationToken) =>
        {
            var viewer = context.User();
            if (viewer is null) return Results.Unauthorized();

            await using var connection = await source.OpenConnectionAsync(cancellationToken);
            await using var pollCmd = new NpgsqlCommand(
                """
                SELECT p.id, p.question, p.created_at, p.expires_at,
                       (SELECT v.option_id FROM poll_votes v WHERE v.poll_id = p.id AND v.account_id = @viewer) AS voted_option_id
                  FROM polls p
                 WHERE p.expires_at IS NULL OR p.expires_at > NOW()
                 ORDER BY p.created_at DESC
                 LIMIT 20
                """,
                connection);
            pollCmd.Parameters.AddWithValue("viewer", viewer.Id);

            var polls = new List<Dictionary<string, object?>>();
            await using (var reader = await pollCmd.ExecuteReaderAsync(cancellationToken))
            {
                while (await reader.ReadAsync(cancellationToken))
                {
                    polls.Add(new Dictionary<string, object?>
                    {
                        ["id"] = reader.GetGuid(0),
                        ["question"] = reader.GetString(1),
                        ["createdAt"] = reader.GetDateTime(2),
                        ["expiresAt"] = reader.IsDBNull(3) ? null : reader.GetDateTime(3),
                        ["votedOptionId"] = reader.IsDBNull(4) ? null : reader.GetGuid(4),
                        ["options"] = new List<object>()
                    });
                }
            }

            foreach (var poll in polls)
            {
                var pollId = (Guid)poll["id"]!;
                await using var optCmd = new NpgsqlCommand(
                    """
                    SELECT o.id, o.label, COUNT(v.account_id)::int AS votes
                      FROM poll_options o
                      LEFT JOIN poll_votes v ON v.option_id = o.id
                     WHERE o.poll_id = @poll
                     GROUP BY o.id, o.label, o.sort_order
                     ORDER BY o.sort_order ASC
                    """,
                    connection);
                optCmd.Parameters.AddWithValue("poll", pollId);
                var options = (List<object>)poll["options"]!;
                await using var optReader = await optCmd.ExecuteReaderAsync(cancellationToken);
                while (await optReader.ReadAsync(cancellationToken))
                {
                    options.Add(new
                    {
                        id = optReader.GetGuid(0),
                        label = optReader.GetString(1),
                        votes = optReader.GetInt32(2)
                    });
                }
            }

            return Results.Ok(new { polls });
        });

        app.MapPost("/api/v1/admin/polls", async (
            CreatePollRequest request,
            HttpContext context,
            NpgsqlDataSource source,
            CancellationToken cancellationToken) =>
        {
            var admin = context.User();
            if (admin?.Role != "admin") return ApiResults.Forbidden();

            var question = request.Question.Trim();
            var options = request.Options
                .Select(o => o.Trim())
                .Where(o => !string.IsNullOrWhiteSpace(o))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            if (string.IsNullOrWhiteSpace(question) || options.Count < 2)
                return Results.BadRequest(new { error = "Provide a question and at least 2 distinct options." });

            var pollId = Guid.NewGuid();
            await using var connection = await source.OpenConnectionAsync(cancellationToken);
            await using var transaction = await connection.BeginTransactionAsync(cancellationToken);

            await using (var insertPoll = new NpgsqlCommand(
                """
                INSERT INTO polls (id, question, created_by, expires_at)
                VALUES (@id, @question, @creator, @expires)
                """,
                connection,
                transaction))
            {
                insertPoll.Parameters.AddWithValue("id", pollId);
                insertPoll.Parameters.AddWithValue("question", question);
                insertPoll.Parameters.AddWithValue("creator", admin.Id);
                insertPoll.Parameters.AddWithValue("expires", (object?)request.ExpiresAt ?? DBNull.Value);
                await insertPoll.ExecuteNonQueryAsync(cancellationToken);
            }

            for (var i = 0; i < options.Count; i++)
            {
                await using var insertOpt = new NpgsqlCommand(
                    """
                    INSERT INTO poll_options (id, poll_id, label, sort_order)
                    VALUES (@id, @poll, @label, @order)
                    """,
                    connection,
                    transaction);
                insertOpt.Parameters.AddWithValue("id", Guid.NewGuid());
                insertOpt.Parameters.AddWithValue("poll", pollId);
                insertOpt.Parameters.AddWithValue("label", options[i]);
                insertOpt.Parameters.AddWithValue("order", i);
                await insertOpt.ExecuteNonQueryAsync(cancellationToken);
            }

            await transaction.CommitAsync(cancellationToken);
            return Results.Created($"/api/v1/polls/{pollId}", new { id = pollId, question, options });
        });

        app.MapPost("/api/v1/polls/{pollId:guid}/vote", async (
            Guid pollId,
            VotePollRequest request,
            HttpContext context,
            NpgsqlDataSource source,
            CancellationToken cancellationToken) =>
        {
            var viewer = context.User();
            if (viewer is null) return Results.Unauthorized();

            await using var connection = await source.OpenConnectionAsync(cancellationToken);
            await using (var check = new NpgsqlCommand(
                """
                SELECT EXISTS (
                    SELECT 1
                      FROM poll_options o
                      JOIN polls p ON p.id = o.poll_id
                     WHERE o.id = @option
                       AND o.poll_id = @poll
                       AND (p.expires_at IS NULL OR p.expires_at > NOW())
                )
                """,
                connection))
            {
                check.Parameters.AddWithValue("option", request.OptionId);
                check.Parameters.AddWithValue("poll", pollId);
                if ((bool)(await check.ExecuteScalarAsync(cancellationToken) ?? false) == false)
                    return Results.BadRequest(new { error = "Invalid or expired poll option." });
            }

            await using var command = new NpgsqlCommand(
                """
                INSERT INTO poll_votes (poll_id, option_id, account_id)
                VALUES (@poll, @option, @account)
                ON CONFLICT (poll_id, account_id) DO UPDATE
                    SET option_id = EXCLUDED.option_id, created_at = NOW()
                """,
                connection);
            command.Parameters.AddWithValue("poll", pollId);
            command.Parameters.AddWithValue("option", request.OptionId);
            command.Parameters.AddWithValue("account", viewer.Id);
            await command.ExecuteNonQueryAsync(cancellationToken);
            return Results.Ok(new { pollId, optionId = request.OptionId });
        });
    }

    private static void MapLookupEndpoints(
        WebApplication app,
        string routeSegment,
        string tableName,
        bool includeGet = true)
    {
        if (includeGet)
        {
            app.MapGet($"/api/v1/{routeSegment}", async (
                NpgsqlDataSource source,
                CancellationToken cancellationToken) =>
            {
                await using var connection = await source.OpenConnectionAsync(cancellationToken);
                await using var command = new NpgsqlCommand(
                    $"SELECT name FROM {tableName} ORDER BY name ASC",
                    connection);
                var items = new List<string>();
                await using var reader = await command.ExecuteReaderAsync(cancellationToken);
                while (await reader.ReadAsync(cancellationToken))
                    items.Add(reader.GetString(0));
                return Results.Ok(new { items });
            });
        }

        app.MapPost($"/api/v1/admin/{routeSegment}", async (
            LookupItemRequest request,
            HttpContext context,
            NpgsqlDataSource source,
            CancellationToken cancellationToken) =>
        {
            var admin = context.User();
            if (admin?.Role != "admin") return ApiResults.Forbidden();

            var name = request.Name.Trim();
            if (string.IsNullOrWhiteSpace(name) || name.Length > 100)
                return Results.BadRequest(new { error = "Provide a valid name (1-100 characters)." });

            await using var connection = await source.OpenConnectionAsync(cancellationToken);
            await using var command = new NpgsqlCommand(
                $"INSERT INTO {tableName} (name) VALUES (@name) ON CONFLICT (name) DO NOTHING",
                connection);
            command.Parameters.AddWithValue("name", name);
            await command.ExecuteNonQueryAsync(cancellationToken);
            return Results.Ok(new { name });
        });

        app.MapDelete($"/api/v1/admin/{routeSegment}/{{name}}", async (
            string name,
            HttpContext context,
            NpgsqlDataSource source,
            CancellationToken cancellationToken) =>
        {
            var admin = context.User();
            if (admin?.Role != "admin") return ApiResults.Forbidden();

            await using var connection = await source.OpenConnectionAsync(cancellationToken);
            await using var command = new NpgsqlCommand(
                $"DELETE FROM {tableName} WHERE name = @name",
                connection);
            command.Parameters.AddWithValue("name", Uri.UnescapeDataString(name));
            await command.ExecuteNonQueryAsync(cancellationToken);
            return Results.NoContent();
        });
    }
}

internal sealed record LookupItemRequest(string Name);
internal sealed record SensitiveAccessRequest(bool Enabled);
internal sealed record CreatePollRequest(string Question, List<string> Options, DateTime? ExpiresAt);
internal sealed record VotePollRequest(Guid OptionId);
