using System.Net.Mail;
using System.Security.Cryptography;
using Microsoft.AspNetCore.RateLimiting;
using CampusSync.Api.Services;
using Npgsql;

namespace CampusSync.Api;

internal static class AuthEndpoints
{
    public const string AccessCookieName = "campussync.access";
    public const string RefreshCookieName = "campussync.refresh";

    public static void MapAuthEndpoints(this WebApplication app)
    {
        app.MapPost("/api/v1/auth/register/request-code", async (
            EmailRequest request,
            NpgsqlDataSource source,
            EmailQueue emailQueue,
            IWebHostEnvironment environment,
            CancellationToken cancellationToken) =>
        {
            var email = request.Email.Trim().ToLowerInvariant();
            if (!IsValidEmail(email) ||
                !email.EndsWith("@student.uet.edu.pk", StringComparison.Ordinal))
            {
                return Results.ValidationProblem(new Dictionary<string, string[]>
                {
                    ["email"] = ["Use a valid @student.uet.edu.pk email address."]
                });
            }

            await using var connection = await source.OpenConnectionAsync(cancellationToken);
            await using (var exists = new NpgsqlCommand(
                "SELECT EXISTS (SELECT 1 FROM accounts WHERE lower(email) = lower(@email))",
                connection))
            {
                exists.Parameters.AddWithValue("email", email);
                if ((bool)(await exists.ExecuteScalarAsync(cancellationToken) ?? false))
                {
                    return Results.Conflict(new { error = "An account already uses this email." });
                }
            }

            var issueResult = await IssueCodeAsync(
                connection, email, emailQueue, environment, cancellationToken);
            return issueResult ?? Results.Accepted(value: new
            {
                message = "A verification code has been emailed to you."
            });
        }).RequireRateLimiting("register-code");

        app.MapPost("/api/v1/auth/register/verify", async (
            RegistrationRequest request,
            HttpContext context,
            NpgsqlDataSource source,
            CancellationToken cancellationToken) =>
        {
            var email = request.Email.Trim().ToLowerInvariant();
            if (!IsValidEmail(email) ||
                !email.EndsWith("@student.uet.edu.pk", StringComparison.Ordinal) ||
                string.IsNullOrWhiteSpace(request.Code) ||
                string.IsNullOrWhiteSpace(request.RegistrationNumber) ||
                string.IsNullOrWhiteSpace(request.Username) ||
                string.IsNullOrWhiteSpace(request.DisplayName) ||
                string.IsNullOrWhiteSpace(request.DepartmentName) ||
                string.IsNullOrWhiteSpace(request.Password) ||
                request.Password.Length < 8 ||
                request.Password.Length > 256)
            {
                return Results.BadRequest(new { error = "Complete all required registration fields." });
            }

            await using var connection = await source.OpenConnectionAsync(cancellationToken);
            await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
            await using (var duplicate = new NpgsqlCommand(
                """
                SELECT EXISTS (
                    SELECT 1 FROM accounts
                     WHERE lower(email) = lower(@email)
                        OR lower(username) = lower(@username)
                        OR registration_number = @registration
                )
                """,
                connection,
                transaction))
            {
                duplicate.Parameters.AddWithValue("email", email);
                duplicate.Parameters.AddWithValue("username", request.Username.Trim());
                duplicate.Parameters.AddWithValue("registration", request.RegistrationNumber.Trim());
                if ((bool)(await duplicate.ExecuteScalarAsync(cancellationToken) ?? false))
                {
                    await transaction.RollbackAsync(cancellationToken);
                    return Results.Conflict(new { error = "Email, username, or registration number is already registered." });
                }
            }
            if (!await ApiSupport.ConsumeCodeAsync(
                    connection, email, request.Code.Trim(), cancellationToken, transaction))
            {
                await transaction.CommitAsync(cancellationToken);
                return Results.BadRequest(new { error = "The code is invalid or expired." });
            }

            var accountId = Guid.NewGuid();
            await using (var insert = new NpgsqlCommand(
                """
                INSERT INTO accounts (
                    id, email, registration_number, username, display_name,
                    department_name, role, is_verified, password_hash
                )
                VALUES (
                    @id, @email, @registration, @username, @display, @department,
                    'student', TRUE, @password_hash
                )
                """,
                connection,
                transaction))
            {
                insert.Parameters.AddWithValue("id", accountId);
                insert.Parameters.AddWithValue("email", email);
                insert.Parameters.AddWithValue("registration", request.RegistrationNumber.Trim());
                insert.Parameters.AddWithValue("username", request.Username.Trim());
                insert.Parameters.AddWithValue("display", request.DisplayName.Trim());
                insert.Parameters.AddWithValue("department", request.DepartmentName.Trim());
                insert.Parameters.AddWithValue("password_hash", ApiSupport.HashPassword(request.Password));
                await insert.ExecuteNonQueryAsync(cancellationToken);
            }

            var tokens = await ApiSupport.CreateSessionAsync(
                connection, accountId, cancellationToken, transaction);
            await transaction.CommitAsync(cancellationToken);
            SetAuthCookies(context, tokens);
            return Results.Created("/api/v1/me", new
            {
                token = tokens.Token,
                refreshToken = tokens.RefreshToken,
                expiresIn = tokens.ExpiresIn,
                account = new
                {
                    id = accountId,
                    email,
                    username = request.Username.Trim(),
                    displayName = request.DisplayName.Trim(),
                    departmentName = request.DepartmentName.Trim(),
                    role = "student"
                }
            });
        }).RequireRateLimiting("register-verify");

        app.MapPost("/api/v1/auth/login", async (
            PasswordLoginRequest request,
            HttpContext context,
            NpgsqlDataSource source,
            IWebHostEnvironment environment,
            CancellationToken cancellationToken) =>
        {
            if (string.IsNullOrWhiteSpace(request.Email) ||
                string.IsNullOrWhiteSpace(request.Password) ||
                request.Email.Length > 320 ||
                request.Password.Length > 256)
            {
                return Results.BadRequest(new { error = "Enter a valid email and password." });
            }

            var email = request.Email.Trim().ToLowerInvariant();
            await using var connection = await source.OpenConnectionAsync(cancellationToken);
            await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
            await using var lookup = new NpgsqlCommand(
                """
                SELECT id, username, display_name, department_name, role, password_hash,
                       is_verified, is_blocked, banned_until, is_demo
                  FROM accounts
                 WHERE lower(email) = @email
                 FOR UPDATE
                """,
                connection,
                transaction);
            lookup.Parameters.AddWithValue("email", email);
            await using var reader = await lookup.ExecuteReaderAsync(cancellationToken);
            if (!await reader.ReadAsync(cancellationToken))
                return Results.Unauthorized();

            var accountId = reader.GetGuid(0);
            var username = reader.GetString(1);
            var displayName = reader.GetString(2);
            var departmentName = reader.GetString(3);
            var role = reader.GetString(4);
            var passwordHash = reader.IsDBNull(5) ? null : reader.GetString(5);
            var isVerified = reader.GetBoolean(6);
            var isBlocked = reader.GetBoolean(7);
            var bannedUntil = reader.IsDBNull(8)
                ? (DateTime?)null
                : reader.GetDateTime(8);
            var isDemo = reader.GetBoolean(9);
            await reader.CloseAsync();

            if (passwordHash is null ||
                !ApiSupport.VerifyPassword(request.Password, passwordHash) ||
                !isVerified ||
                isBlocked ||
                (isDemo && !environment.IsDevelopment()) ||
                (bannedUntil.HasValue && bannedUntil > DateTime.UtcNow))
            {
                return Results.Unauthorized();
            }

            var tokens = await ApiSupport.CreateSessionAsync(
                connection,
                accountId,
                cancellationToken,
                transaction);
            await transaction.CommitAsync(cancellationToken);
            SetAuthCookies(context, tokens);
            return Results.Ok(new
            {
                token = tokens.Token,
                refreshToken = tokens.RefreshToken,
                expiresIn = tokens.ExpiresIn,
                account = new
                {
                    id = accountId,
                    email,
                    username,
                    displayName,
                    departmentName,
                    role
                }
            });
        }).RequireRateLimiting("auth-login");

        app.MapPost("/api/v1/auth/refresh", async (
            RefreshTokenRequest? request,
            HttpContext context,
            NpgsqlDataSource source,
            IWebHostEnvironment environment,
            CancellationToken cancellationToken) =>
        {
            var refreshToken = request?.RefreshToken
                ?? context.Request.Cookies[RefreshCookieName];
            if (string.IsNullOrWhiteSpace(refreshToken) ||
                refreshToken.Length > 256)
            {
                return Results.Unauthorized();
            }

            await using var connection = await source.OpenConnectionAsync(cancellationToken);
            await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
            await using var lookup = new NpgsqlCommand(
                """
                SELECT rt.account_id, a.is_verified, a.is_blocked, a.banned_until, a.is_demo
                  FROM refresh_tokens rt
                  JOIN accounts a ON a.id = rt.account_id
                 WHERE rt.token_hash = @hash
                   AND rt.revoked_at IS NULL
                   AND rt.expires_at > NOW()
                 FOR UPDATE OF rt
                """,
                connection,
                transaction);
            lookup.Parameters.AddWithValue("hash", ApiSupport.HashToken(refreshToken));
            await using var reader = await lookup.ExecuteReaderAsync(cancellationToken);
            if (!await reader.ReadAsync(cancellationToken))
                return Results.Unauthorized();

            var accountId = reader.GetGuid(0);
            var isVerified = reader.GetBoolean(1);
            var isBlocked = reader.GetBoolean(2);
            var bannedUntil = reader.IsDBNull(3) ? (DateTime?)null : reader.GetDateTime(3);
            var isDemo = reader.GetBoolean(4);
            await reader.CloseAsync();
            if (!isVerified || isBlocked ||
                (bannedUntil.HasValue && bannedUntil > DateTime.UtcNow) ||
                (isDemo && !environment.IsDevelopment()))
            {
                return Results.Unauthorized();
            }

            await using (var revoke = new NpgsqlCommand(
                "UPDATE refresh_tokens SET revoked_at = NOW() WHERE token_hash = @hash",
                connection,
                transaction))
            {
                revoke.Parameters.AddWithValue("hash", ApiSupport.HashToken(refreshToken));
                await revoke.ExecuteNonQueryAsync(cancellationToken);
            }

            var tokens = await ApiSupport.CreateSessionAsync(
                connection, accountId, cancellationToken, transaction);
            await transaction.CommitAsync(cancellationToken);
            SetAuthCookies(context, tokens);
            return Results.Ok(new
            {
                token = tokens.Token,
                refreshToken = tokens.RefreshToken,
                expiresIn = tokens.ExpiresIn
            });
        }).RequireRateLimiting("auth-refresh");

        app.MapPost("/api/v1/auth/password-reset/request", async (
            PasswordResetRequest request,
            NpgsqlDataSource source,
            EmailQueue emailQueue,
            IWebHostEnvironment environment,
            CancellationToken cancellationToken) =>
        {
            var email = request.Email.Trim().ToLowerInvariant();
            if (!IsValidEmail(email))
                return Results.ValidationProblem(new Dictionary<string, string[]>
                {
                    ["email"] = ["Enter a valid email address."]
                });

            await using var connection = await source.OpenConnectionAsync(cancellationToken);
            await using var lookup = new NpgsqlCommand(
                """
                SELECT id FROM accounts
                 WHERE lower(email) = @email
                   AND is_verified
                   AND NOT is_blocked
                   AND password_hash IS NOT NULL
                """,
                connection);
            lookup.Parameters.AddWithValue("email", email);
            var accountId = await lookup.ExecuteScalarAsync(cancellationToken) as Guid?;

            if (accountId is not Guid id)
            {
                return Results.Accepted(value: new
                {
                    message = "If the account exists, a reset code has been sent."
                });
            }

            await using var cooldown = new NpgsqlCommand(
                """
                SELECT EXISTS (
                    SELECT 1 FROM password_reset_codes
                     WHERE account_id = @account
                       AND created_at > NOW() - INTERVAL '30 seconds'
                       AND consumed_at IS NULL
                )
                """,
                connection);
            cooldown.Parameters.AddWithValue("account", id);
            if ((bool)(await cooldown.ExecuteScalarAsync(cancellationToken) ?? false))
                return Results.Conflict(new { error = "Wait 30 seconds before requesting another reset code." });

            var code = RandomNumberGenerator.GetInt32(0, 1_000_000).ToString("D6");
            var salt = RandomNumberGenerator.GetBytes(16);
            var resetCodeId = Guid.NewGuid();
            await using var insert = new NpgsqlCommand(
                """
                INSERT INTO password_reset_codes (id, account_id, code_hash, expires_at)
                VALUES (@id, @account, @hash, NOW() + INTERVAL '10 minutes')
                """,
                connection);
            insert.Parameters.AddWithValue("id", resetCodeId);
            insert.Parameters.AddWithValue("account", id);
            insert.Parameters.AddWithValue("hash", ApiSupport.HashCode(email, code, salt));
            await insert.ExecuteNonQueryAsync(cancellationToken);

            if (!emailQueue.IsEnabled && environment.IsDevelopment())
            {
                Console.WriteLine($"[DEV] Password reset code for {email}: {code}");
                return Results.Accepted(value: new
                {
                    message = "If the account exists, a reset code has been sent."
                });
            }

            if (!emailQueue.TryEnqueue(new EmailJob(email, code, PasswordReset: true)))
            {
                await using var delete = new NpgsqlCommand(
                    "DELETE FROM password_reset_codes WHERE id = @id",
                    connection);
                delete.Parameters.AddWithValue("id", resetCodeId);
                await delete.ExecuteNonQueryAsync(cancellationToken);
                return Results.Problem(
                    title: "Password reset email could not be queued.",
                    detail: emailQueue.IsEnabled
                        ? "The email service is busy. Please try again shortly."
                        : "Email is disabled in local development until SMTP settings are configured.",
                    statusCode: StatusCodes.Status503ServiceUnavailable);
            }
            return Results.Accepted(value: new
            {
                message = "If the account exists, a reset code has been sent."
            });
        }).RequireRateLimiting("password-reset");

        app.MapPost("/api/v1/auth/password-reset/verify", async (
            PasswordResetVerifyRequest request,
            NpgsqlDataSource source,
            CancellationToken cancellationToken) =>
        {
            var email = request.Email.Trim().ToLowerInvariant();
            if (!IsValidEmail(email) ||
                string.IsNullOrWhiteSpace(request.Code) ||
                request.NewPassword.Length < 8 ||
                request.NewPassword.Length > 256)
            {
                return Results.BadRequest(new { error = "Enter a valid email, reset code, and password of 8 to 256 characters." });
            }

            await using var connection = await source.OpenConnectionAsync(cancellationToken);
            await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
            await using var lookup = new NpgsqlCommand(
                """
                SELECT r.id, r.account_id, r.code_hash
                  FROM password_reset_codes r
                  JOIN accounts a ON a.id = r.account_id
                 WHERE lower(a.email) = lower(@email)
                   AND r.consumed_at IS NULL
                   AND r.attempts < 5
                   AND r.expires_at > NOW()
                 ORDER BY r.created_at DESC
                 LIMIT 1
                 FOR UPDATE OF r
                """,
                connection,
                transaction);
            lookup.Parameters.AddWithValue("email", email);
            await using var reader = await lookup.ExecuteReaderAsync(cancellationToken);
            if (!await reader.ReadAsync(cancellationToken))
            {
                await transaction.RollbackAsync(cancellationToken);
                return Results.BadRequest(new { error = "The reset code is invalid or expired." });
            }

            var resetId = reader.GetGuid(0);
            var accountId = reader.GetGuid(1);
            var codeHash = reader.GetString(2);
            await reader.CloseAsync();

            if (!ApiSupport.VerifyCode(email, request.Code.Trim(), codeHash))
            {
                await using var increment = new NpgsqlCommand(
                    """
                    UPDATE password_reset_codes
                       SET attempts = attempts + 1,
                           consumed_at = CASE WHEN attempts + 1 >= 5 THEN NOW() ELSE consumed_at END
                     WHERE id = @id
                    """,
                    connection,
                    transaction);
                increment.Parameters.AddWithValue("id", resetId);
                await increment.ExecuteNonQueryAsync(cancellationToken);
                await transaction.CommitAsync(cancellationToken);
                return Results.BadRequest(new { error = "The reset code is invalid or expired." });
            }

            await using var update = new NpgsqlCommand(
                """
                UPDATE accounts
                   SET password_hash = @password_hash
                 WHERE id = @account
                """,
                connection,
                transaction);
            update.Parameters.AddWithValue("password_hash", ApiSupport.HashPassword(request.NewPassword));
            update.Parameters.AddWithValue("account", accountId);
            await update.ExecuteNonQueryAsync(cancellationToken);

            await using var consume = new NpgsqlCommand(
                """
                UPDATE password_reset_codes
                   SET consumed_at = NOW()
                 WHERE account_id = @account AND consumed_at IS NULL
                """,
                connection,
                transaction);
            consume.Parameters.AddWithValue("account", accountId);
            await consume.ExecuteNonQueryAsync(cancellationToken);

            await using var revoke = new NpgsqlCommand(
                "DELETE FROM auth_sessions WHERE account_id = @account",
                connection,
                transaction);
            revoke.Parameters.AddWithValue("account", accountId);
            await revoke.ExecuteNonQueryAsync(cancellationToken);

            await using var revokeRefreshTokens = new NpgsqlCommand(
                """
                UPDATE refresh_tokens SET revoked_at = NOW()
                 WHERE account_id = @account AND revoked_at IS NULL
                """,
                connection,
                transaction);
            revokeRefreshTokens.Parameters.AddWithValue("account", accountId);
            await revokeRefreshTokens.ExecuteNonQueryAsync(cancellationToken);

            await transaction.CommitAsync(cancellationToken);
            return Results.Ok(new { message = "Password updated. Sign in with your new password." });
        }).RequireRateLimiting("password-reset");

        app.MapPost("/api/v1/auth/logout", async (
            HttpContext context,
            NpgsqlDataSource source,
            CancellationToken cancellationToken) =>
        {
            var token = GetAccessToken(context);
            RefreshTokenRequest? request = null;
            if (context.Request.ContentLength is > 0)
            {
                request = await context.Request.ReadFromJsonAsync<RefreshTokenRequest>(
                    cancellationToken);
            }
            var refreshToken = request?.RefreshToken
                ?? context.Request.Cookies[RefreshCookieName];
            if (token is null && string.IsNullOrWhiteSpace(refreshToken))
            {
                ClearAuthCookies(context);
                return Results.NoContent();
            }
            await using var connection = await source.OpenConnectionAsync(cancellationToken);
            await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
            if (token is not null)
            {
                await using var command = new NpgsqlCommand(
                    "DELETE FROM auth_sessions WHERE token_hash = @hash",
                    connection,
                    transaction);
                command.Parameters.AddWithValue("hash", ApiSupport.HashToken(token));
                await command.ExecuteNonQueryAsync(cancellationToken);
            }
            if (!string.IsNullOrWhiteSpace(refreshToken))
            {
                await using var revokeRefreshToken = new NpgsqlCommand(
                    """
                    UPDATE refresh_tokens SET revoked_at = NOW()
                     WHERE token_hash = @hash AND revoked_at IS NULL
                    """,
                    connection,
                    transaction);
                revokeRefreshToken.Parameters.AddWithValue(
                    "hash", ApiSupport.HashToken(refreshToken));
                await revokeRefreshToken.ExecuteNonQueryAsync(cancellationToken);
            }
            await transaction.CommitAsync(cancellationToken);
            ClearAuthCookies(context);
            return Results.NoContent();
        });

        app.MapGet("/api/v1/me", (HttpContext context) =>
        {
            var user = context.User();
            return user is null
                ? Results.Unauthorized()
                : Results.Ok(new
                {
                    id = user.Id,
                    email = user.Email,
                    username = user.Username,
                    displayName = user.DisplayName,
                    departmentName = user.DepartmentName,
                    role = user.Role,
                    canAnnounce = user.HasPermission("announcement.publish"),
                    canViewLeaderboard = user.HasPermission("leaderboard.view"),
                    authorityLevel = user.AuthorityLevel,
                    permissions = user.PermissionGrants
                });
        });

        app.MapPut("/api/v1/me", async (
            ProfileUpdateRequest request,
            HttpContext context,
            NpgsqlDataSource source,
            CancellationToken cancellationToken) =>
        {
            var user = context.User();
            if (user is null) return Results.Unauthorized();
            if (string.IsNullOrWhiteSpace(request.Username) ||
                string.IsNullOrWhiteSpace(request.DisplayName))
            {
                return Results.BadRequest(new { error = "Username and display name are required." });
            }
            if (request.Username.Trim().Length > 100 ||
                request.DisplayName.Trim().Length > 100 ||
                request.Bio.Trim().Length > 1000)
            {
                return Results.BadRequest(new
                {
                    error = "Use a username of 100 characters or fewer, a display name of 100 characters or fewer, and a bio of 1,000 characters or fewer."
                });
            }

            await using var connection = await source.OpenConnectionAsync(cancellationToken);
            await using var duplicate = new NpgsqlCommand(
                """
                SELECT EXISTS (
                    SELECT 1 FROM accounts
                     WHERE lower(username) = lower(@username) AND id <> @id
                )
                """,
                connection);
            duplicate.Parameters.AddWithValue("username", request.Username.Trim());
            duplicate.Parameters.AddWithValue("id", user.Id);
            if ((bool)(await duplicate.ExecuteScalarAsync(cancellationToken) ?? false))
                return Results.Conflict(new { error = "This username is already in use." });

            await using var command = new NpgsqlCommand(
                """
                UPDATE accounts SET username = @username, display_name = @display, bio = @bio
                WHERE id = @id
                """,
                connection);
            command.Parameters.AddWithValue("username", request.Username.Trim());
            command.Parameters.AddWithValue("display", request.DisplayName.Trim());
            command.Parameters.AddWithValue("bio", request.Bio.Trim());
            command.Parameters.AddWithValue("id", user.Id);
            await command.ExecuteNonQueryAsync(cancellationToken);
            return Results.NoContent();
        });

        app.MapPut("/api/v1/me/password", async (
            PasswordChangeRequest request,
            HttpContext context,
            NpgsqlDataSource source,
            CancellationToken cancellationToken) =>
        {
            var user = context.User();
            var token = GetAccessToken(context);
            if (user is null || token is null) return Results.Unauthorized();
            if (string.IsNullOrWhiteSpace(request.CurrentPassword) ||
                request.CurrentPassword.Length > 256 ||
                string.IsNullOrWhiteSpace(request.NewPassword) ||
                request.NewPassword.Length < 8 ||
                request.NewPassword.Length > 256)
            {
                return Results.BadRequest(new
                {
                    error = "Enter your current password and a new password of 8 to 256 characters."
                });
            }
            if (request.CurrentPassword == request.NewPassword)
            {
                return Results.BadRequest(new
                {
                    error = "Choose a new password different from your current password."
                });
            }

            await using var connection = await source.OpenConnectionAsync(cancellationToken);
            await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
            await using var lookup = new NpgsqlCommand(
                "SELECT password_hash FROM accounts WHERE id = @account FOR UPDATE",
                connection,
                transaction);
            lookup.Parameters.AddWithValue("account", user.Id);
            var storedHash = await lookup.ExecuteScalarAsync(cancellationToken) as string;
            if (storedHash is null)
            {
                return Results.Conflict(new
                {
                    error = "This account has no password set. Contact an administrator."
                });
            }
            if (!ApiSupport.VerifyPassword(request.CurrentPassword, storedHash))
            {
                return Results.BadRequest(new { error = "The current password is incorrect." });
            }

            await using (var update = new NpgsqlCommand(
                "UPDATE accounts SET password_hash = @password_hash WHERE id = @account",
                connection,
                transaction))
            {
                update.Parameters.AddWithValue(
                    "password_hash",
                    ApiSupport.HashPassword(request.NewPassword));
                update.Parameters.AddWithValue("account", user.Id);
                await update.ExecuteNonQueryAsync(cancellationToken);
            }

            await using (var revoke = new NpgsqlCommand(
                """
                DELETE FROM auth_sessions
                 WHERE account_id = @account AND token_hash <> @current_token
                """,
                connection,
                transaction))
            {
                revoke.Parameters.AddWithValue("account", user.Id);
                revoke.Parameters.AddWithValue("current_token", ApiSupport.HashToken(token));
                await revoke.ExecuteNonQueryAsync(cancellationToken);
            }

            await using (var revokeRefresh = new NpgsqlCommand(
                """
                UPDATE refresh_tokens SET revoked_at = NOW()
                 WHERE account_id = @account
                   AND revoked_at IS NULL
                   AND (@current_refresh = '' OR token_hash <> @current_refresh)
                """,
                connection,
                transaction))
            {
                revokeRefresh.Parameters.AddWithValue("account", user.Id);
                revokeRefresh.Parameters.AddWithValue(
                    "current_refresh",
                    string.IsNullOrWhiteSpace(request.RefreshToken)
                        ? ""
                        : ApiSupport.HashToken(request.RefreshToken));
                await revokeRefresh.ExecuteNonQueryAsync(cancellationToken);
            }

            await transaction.CommitAsync(cancellationToken);
            return Results.NoContent();
        }).RequireRateLimiting("password-change");

        app.MapPut("/api/v1/me/avatar", async (
            AvatarRequest request,
            HttpContext context,
            NpgsqlDataSource source,
            CancellationToken cancellationToken) =>
        {
            var user = context.User();
            if (user is null) return Results.Unauthorized();
            await using var connection = await source.OpenConnectionAsync(cancellationToken);
            await using var command = new NpgsqlCommand(
                """
                UPDATE accounts SET avatar_url = '/api/v1/media/' || m.id::text
                  FROM media_assets m
                 WHERE accounts.id = @account AND m.id = @media
                   AND m.owner_id = accounts.id AND m.content_type LIKE 'image/%'
                """,
                connection);
            command.Parameters.AddWithValue("account", user.Id);
            command.Parameters.AddWithValue("media", request.MediaId);
            return await command.ExecuteNonQueryAsync(cancellationToken) == 0
                ? Results.BadRequest(new { error = "Choose an image uploaded by your account." })
                : Results.NoContent();
        });

        app.MapDelete("/api/v1/me/avatar", async (
            HttpContext context,
            NpgsqlDataSource source,
            CancellationToken cancellationToken) =>
        {
            var user = context.User();
            if (user is null) return Results.Unauthorized();
            await using var connection = await source.OpenConnectionAsync(cancellationToken);
            await using var command = new NpgsqlCommand(
                "UPDATE accounts SET avatar_url = NULL WHERE id = @account",
                connection);
            command.Parameters.AddWithValue("account", user.Id);
            await command.ExecuteNonQueryAsync(cancellationToken);
            return Results.NoContent();
        });
    }

    private static async Task<IResult?> IssueCodeAsync(
        NpgsqlConnection connection,
        string email,
        EmailQueue emailQueue,
        IWebHostEnvironment environment,
        CancellationToken cancellationToken)
    {
        await using (var cooldown = new NpgsqlCommand(
            """
            SELECT EXISTS (
                SELECT 1 FROM email_verification_codes
                 WHERE lower(email) = lower(@email)
                   AND created_at > NOW() - INTERVAL '30 seconds'
            )
            """,
            connection))
        {
            cooldown.Parameters.AddWithValue("email", email);
            if ((bool)(await cooldown.ExecuteScalarAsync(cancellationToken) ?? false))
            {
                return Results.Conflict(new
                {
                    error = "Wait 30 seconds before requesting another verification code."
                });
            }
        }

        var code = RandomNumberGenerator.GetInt32(0, 1_000_000).ToString("D6");
        var salt = RandomNumberGenerator.GetBytes(16);
        var id = Guid.NewGuid();
        await using (var insert = new NpgsqlCommand(
            """
            INSERT INTO email_verification_codes (id, email, code_hash, expires_at)
            VALUES (@id, @email, @hash, NOW() + INTERVAL '10 minutes')
            """,
            connection))
        {
            insert.Parameters.AddWithValue("id", id);
            insert.Parameters.AddWithValue("email", email);
            insert.Parameters.AddWithValue("hash", ApiSupport.HashCode(email, code, salt));
            await insert.ExecuteNonQueryAsync(cancellationToken);
        }

        if (!emailQueue.IsEnabled && environment.IsDevelopment())
        {
            Console.WriteLine($"[DEV] Verification code for {email}: {code}");
            return null;
        }

        if (!emailQueue.TryEnqueue(new EmailJob(email, code, PasswordReset: false)))
        {
            await DeleteCodeAsync(connection, id, cancellationToken);
            return Results.Problem(
                title: "Verification email could not be queued.",
                detail: emailQueue.IsEnabled
                    ? "The email service is busy. Please try again shortly."
                    : "Email is disabled in local development until SMTP settings are configured.",
                statusCode: StatusCodes.Status503ServiceUnavailable);
        }
        return null;
    }

    private static async Task DeleteCodeAsync(
        NpgsqlConnection connection,
        Guid id,
        CancellationToken cancellationToken)
    {
        await using var delete = new NpgsqlCommand(
            "DELETE FROM email_verification_codes WHERE id = @id",
            connection);
        delete.Parameters.AddWithValue("id", id);
        await delete.ExecuteNonQueryAsync(cancellationToken);
    }

    private static bool IsValidEmail(string email)
    {
        try
        {
            return new MailAddress(email).Address.Equals(
                email, StringComparison.OrdinalIgnoreCase);
        }
        catch (FormatException)
        {
            return false;
        }
    }

    public static string? GetAccessToken(HttpContext context)
    {
        var header = context.Request.Headers.Authorization.ToString();
        if (!string.IsNullOrWhiteSpace(header))
        {
            return header.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase)
                ? header["Bearer ".Length..].Trim()
                : null;
        }
        return context.Request.Cookies[AccessCookieName];
    }

    private static void SetAuthCookies(HttpContext context, AuthTokenPair tokens)
    {
        context.Response.Cookies.Append(
            AccessCookieName,
            tokens.Token,
            CreateCookieOptions(context, TimeSpan.FromSeconds(tokens.ExpiresIn)));
        context.Response.Cookies.Append(
            RefreshCookieName,
            tokens.RefreshToken,
            CreateCookieOptions(context, TimeSpan.FromDays(30)));
    }

    private static void ClearAuthCookies(HttpContext context)
    {
        context.Response.Cookies.Delete(
            AccessCookieName,
            CreateCookieOptions(context));
        context.Response.Cookies.Delete(
            RefreshCookieName,
            CreateCookieOptions(context));
    }

    private static CookieOptions CreateCookieOptions(
        HttpContext context,
        TimeSpan? maxAge = null) =>
        new()
        {
            HttpOnly = true,
            Secure = context.Request.IsHttps,
            SameSite = SameSiteMode.Strict,
            Path = "/",
            MaxAge = maxAge
        };
}

