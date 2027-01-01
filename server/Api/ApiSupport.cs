using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Npgsql;

namespace CampusSync.Api;

internal static class ApiResults
{
    public static IResult Forbidden() =>
        Results.StatusCode(StatusCodes.Status403Forbidden);
}

internal sealed record CreatedAtCursor(DateTime CreatedAt, Guid Id);

internal static class CursorTokens
{
    public static string Encode(DateTime createdAt, Guid id)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(new CreatedAtCursor(createdAt, id));
        return Convert.ToBase64String(bytes)
            .TrimEnd('=')
            .Replace('+', '-')
            .Replace('/', '_');
    }

    public static CreatedAtCursor? Decode(string? cursor)
    {
        if (string.IsNullOrWhiteSpace(cursor))
            return null;
        if (cursor.Length > 2048)
            throw new FormatException("Cursor is too long.");

        var base64 = cursor.Replace('-', '+').Replace('_', '/');
        base64 += (base64.Length % 4) switch
        {
            0 => "",
            2 => "==",
            3 => "=",
            _ => throw new FormatException("Cursor is malformed.")
        };
        CreatedAtCursor? decoded;
        try
        {
            decoded = JsonSerializer.Deserialize<CreatedAtCursor>(
                Convert.FromBase64String(base64));
        }
        catch (JsonException error)
        {
            throw new FormatException("Cursor is malformed.", error);
        }
        if (decoded is null ||
            decoded.CreatedAt == default ||
            decoded.CreatedAt.Kind != DateTimeKind.Utc ||
            decoded.Id == Guid.Empty)
            throw new FormatException("Cursor is malformed.");
        return decoded;
    }
}

internal sealed record ApiUser(
    Guid Id,
    string Email,
    string Username,
    string DisplayName,
    string DepartmentName,
    string Role,
    int? AuthorityLevel,
    Guid? ParentAuthorityId,
    IReadOnlyList<AuthorityPermissionGrant> PermissionGrants)
{
    public bool HasPermission(string permissionKey) =>
        Role == "admin" || PermissionGrants.Any(grant =>
            grant.PermissionKey == permissionKey &&
            (grant.ScopeType == "global" ||
             grant.ScopeType == "department" &&
             string.Equals(grant.ScopeDepartment, DepartmentName, StringComparison.OrdinalIgnoreCase)));
}

internal sealed record AuthorityPermissionGrant(
    string PermissionKey,
    string ScopeType,
    string? ScopeDepartment);

internal sealed record EmailRequest(string Email);

internal sealed record PasswordLoginRequest(string Email, string Password);

internal sealed record RefreshTokenRequest(string RefreshToken);

internal sealed record PasswordChangeRequest(
    string CurrentPassword,
    string NewPassword,
    string? RefreshToken = null);

internal sealed record AuthTokenPair(string Token, string RefreshToken, int ExpiresIn);

internal sealed record PasswordResetRequest(string Email);

internal sealed record PasswordResetVerifyRequest(
    string Email,
    string Code,
    string NewPassword);

internal sealed record RegistrationRequest(
    string Email,
    string Code,
    string RegistrationNumber,
    string Username,
    string DisplayName,
    string DepartmentName,
    string Password);

internal sealed record CreatePostRequest(
    string Type,
    string Title,
    string Body,
    string Category,
    bool IsPublic = false,
    bool Urgent = false,
    bool Sensitive = false,
    IReadOnlyList<Guid>? MediaIds = null,
    IReadOnlyList<Guid>? AuthorityIds = null,
    string? EventVenue = null,
    DateTimeOffset? EventStartsAt = null,
    DateTimeOffset? EventEndsAt = null,
    string? EventCategory = null,
    string? Priority = null,
    Guid? SocietyId = null,
    string? EventTimezoneId = null,
    string? EventLocationMode = null,
    string? EventRegistrationUrl = null,
    int? EventCapacity = null,
    string? EventCostLabel = null,
    string? EventAccessibilityNotes = null);

internal sealed record CommentRequest(string Body);

internal sealed record ComplaintUpdateRequest(
    string? Status,
    string Body,
    IReadOnlyList<Guid>? MediaIds = null,
    bool IsInternal = false);

internal sealed record ComplaintReopenRequest(string Reason);

internal sealed record AuthorityPermissionGrantRequest(
    string PermissionKey,
    string ScopeType,
    string? ScopeDepartment = null);

internal sealed record AuthorityPermissionsRequest(
    IReadOnlyList<AuthorityPermissionGrantRequest> Grants);

internal sealed record ReportReviewRequest(string Action, string? Notes, int? BanDays = null);

internal sealed record AdminAccountCreateRequest(
    string Email,
    string Username,
    string DisplayName,
    string DepartmentName,
    string Role,
    string Password,
    int? AuthorityLevel = null,
    Guid? ParentAuthorityId = null,
    string? RegistrationNumber = null,
    string? SocietySlug = null,
    string? SocietyType = null,
    string? SocietyDescription = null,
    string? SocietyWebsiteUrl = null);

internal sealed record AuthorityHierarchyRequest(
    int AuthorityLevel,
    Guid? ParentAuthorityId);

internal sealed record AuthorityTeamCreateRequest(
    string DisplayName,
    string DepartmentName,
    int AuthorityLevel,
    Guid? ParentAuthorityId,
    IReadOnlyList<Guid> MemberAccountIds);

internal sealed record AuthorityTeamMembersRequest(IReadOnlyList<Guid> MemberAccountIds);

internal sealed record AuthorityClaimRequest(bool Claim = true);

internal sealed record AnnouncementPermissionRequest(bool Allowed);

internal sealed record LeaderboardPermissionRequest(bool Allowed);

internal sealed record ComplaintRouteRequest(
    Guid AuthorityId,
    Guid? BackupAuthorityId = null,
    bool IsActive = true,
    int ResponseDays = 5,
    string? Reason = null,
    int AcknowledgementDays = 2);

internal sealed record ComplaintAssignmentRequest(Guid AuthorityId, string Reason);

internal sealed record MergeRequest(IReadOnlyList<Guid> PostIds, string? Reason = null);

internal sealed record UnmergeRequest(Guid PostId, string Reason);

internal sealed record EventDecisionRequest(string Decision);

internal sealed record EventUpdateRequest(
    string? Title,
    string? Body,
    string? Venue,
    DateTimeOffset StartsAt,
    DateTimeOffset EndsAt,
    string? Category,
    string? TimezoneId = null,
    string? LocationMode = null,
    string? RegistrationUrl = null,
    int? Capacity = null,
    string? CostLabel = null,
    string? AccessibilityNotes = null,
    string? ChangeNote = null);

internal sealed record EventCancelRequest(string Reason);

internal sealed record SocietyProfileRequest(
    string? DisplayName,
    string? Bio,
    string? Slug,
    string? SocietyType,
    string? Description,
    string? WebsiteUrl,
    string? ContactEmail);

internal sealed record SocietyMemberRequest(Guid MemberAccountId, string MemberRole);

internal sealed record SocietySettingsRequest(string Status, bool CanPublishWithoutReview);

internal sealed record EventRsvpRequest(string? Response);

internal sealed record EventSubscriptionRequest(
    bool NotifyChanges = true,
    bool RemindersEnabled = true);

internal sealed record ComplaintRecommendationRequest(string? Title, string? Body);

internal sealed record ComplaintPriorityRequest(string? Priority);

internal sealed record ComplaintCategoryRequest(string? Category);

internal sealed record MediaUploadInitRequest(string? FileName, long Length, string? Sha256);

internal sealed record ViewPostsRequest(List<string> PostIds);

internal sealed record RatingRequest(Guid AuthorityId, short Score);

internal sealed record ProfileUpdateRequest(string Username, string DisplayName, string Bio);

internal sealed record AccountModerationRequest(string Action, int? BanDays, string? Notes);

internal sealed record AvatarRequest(Guid MediaId);

internal static class ApiSupport
{
    public static ApiUser? User(this HttpContext context) =>
        context.Items.TryGetValue("CampusSyncUser", out var value) ? value as ApiUser : null;

    public static string HashToken(string token) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token)));

    public static string HashCode(string email, string code, byte[] salt)
    {
        var input = Encoding.UTF8.GetBytes($"{email.ToLowerInvariant()}:{code}");
        var hash = Rfc2898DeriveBytes.Pbkdf2(input, salt, 120_000, HashAlgorithmName.SHA256, 32);
        return $"{Convert.ToBase64String(salt)}:{Convert.ToBase64String(hash)}";
    }

    public static bool VerifyCode(string email, string code, string encodedHash)
    {
        var parts = encodedHash.Split(':', 2);
        if (parts.Length != 2) return false;
        try
        {
            var salt = Convert.FromBase64String(parts[0]);
            var expected = Convert.FromBase64String(parts[1]);
            var actual = Convert.FromBase64String(
                HashCode(email, code, salt).Split(':', 2)[1]);
            return CryptographicOperations.FixedTimeEquals(expected, actual);
        }
        catch (FormatException)
        {
            return false;
        }
    }

    public static string HashPassword(string password)
    {
        var salt = RandomNumberGenerator.GetBytes(16);
        var hash = Rfc2898DeriveBytes.Pbkdf2(
            password,
            salt,
            310_000,
            HashAlgorithmName.SHA256,
            32);
        return $"{Convert.ToBase64String(salt)}:{Convert.ToBase64String(hash)}";
    }

    public static bool VerifyPassword(string password, string encodedHash)
    {
        var parts = encodedHash.Split(':', 2);
        if (parts.Length != 2) return false;
        try
        {
            var salt = Convert.FromBase64String(parts[0]);
            var expected = Convert.FromBase64String(parts[1]);
            var actual = Rfc2898DeriveBytes.Pbkdf2(
                password,
                salt,
                310_000,
                HashAlgorithmName.SHA256,
                expected.Length);
            return CryptographicOperations.FixedTimeEquals(expected, actual);
        }
        catch (FormatException)
        {
            return false;
        }
    }

    public const int AccessTokenLifetimeSeconds = 15 * 60;

    public static async Task<AuthTokenPair> CreateSessionAsync(
        NpgsqlConnection connection,
        Guid accountId,
        CancellationToken cancellationToken,
        NpgsqlTransaction? transaction = null)
    {
        var token = CreateOpaqueToken();
        var refreshToken = CreateOpaqueToken();
        await using (var command = new NpgsqlCommand(
            """
            INSERT INTO auth_sessions (token_hash, account_id, expires_at)
            VALUES (@hash, @account, NOW() + INTERVAL '15 minutes')
            """,
            connection,
            transaction))
        {
            command.Parameters.AddWithValue("hash", HashToken(token));
            command.Parameters.AddWithValue("account", accountId);
            await command.ExecuteNonQueryAsync(cancellationToken);
        }

        await using (var command = new NpgsqlCommand(
            """
            INSERT INTO refresh_tokens (token_hash, account_id, expires_at)
            VALUES (@hash, @account, NOW() + INTERVAL '30 days')
            """,
            connection,
            transaction))
        {
            command.Parameters.AddWithValue("hash", HashToken(refreshToken));
            command.Parameters.AddWithValue("account", accountId);
            await command.ExecuteNonQueryAsync(cancellationToken);
        }

        return new AuthTokenPair(token, refreshToken, AccessTokenLifetimeSeconds);
    }

    public static string CreateOpaqueToken() =>
        Convert.ToBase64String(RandomNumberGenerator.GetBytes(32))
            .TrimEnd('=').Replace('+', '-').Replace('/', '_');

    public static async Task<bool> ConsumeCodeAsync(
        NpgsqlConnection connection,
        string email,
        string code,
        CancellationToken cancellationToken,
        NpgsqlTransaction? transaction = null)
    {
        await using var select = new NpgsqlCommand(
            """
            SELECT id, code_hash
              FROM email_verification_codes
             WHERE lower(email) = lower(@email)
               AND consumed_at IS NULL
               AND attempts < 5
               AND expires_at > NOW()
             ORDER BY created_at DESC
             LIMIT 1
             FOR UPDATE
            """,
            connection,
            transaction);
        select.Parameters.AddWithValue("email", email);
        await using var reader = await select.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken)) return false;
        var id = reader.GetGuid(0);
        var codeHash = reader.GetString(1);
        await reader.CloseAsync();
        if (!VerifyCode(email, code, codeHash))
        {
            await using var increment = new NpgsqlCommand(
                """
                UPDATE email_verification_codes
                   SET attempts = attempts + 1,
                       consumed_at = CASE WHEN attempts + 1 >= 5 THEN NOW() ELSE consumed_at END
                 WHERE id = @id
                """,
                connection,
                transaction);
            increment.Parameters.AddWithValue("id", id);
            await increment.ExecuteNonQueryAsync(cancellationToken);
            return false;
        }

        await using var consume = new NpgsqlCommand(
            "UPDATE email_verification_codes SET consumed_at = NOW() WHERE id = @id",
            connection,
            transaction);
        consume.Parameters.AddWithValue("id", id);
        await consume.ExecuteNonQueryAsync(cancellationToken);
        return true;
    }
}
