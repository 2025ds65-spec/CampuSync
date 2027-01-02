using System.Security.Cryptography;
using System.Text;
using System.Threading.RateLimiting;
using CampusSync.Api;
using CampusSync.Api.Services;
using Npgsql;

var startedAtUtc = DateTimeOffset.UtcNow;
var builder = WebApplication.CreateBuilder(args);
builder.Services.AddOpenApi();
builder.Services.AddProblemDetails();
builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    options.OnRejected = async (context, cancellationToken) =>
    {
        if (context.Lease.TryGetMetadata(MetadataName.RetryAfter, out var retryAfter))
        {
            context.HttpContext.Response.Headers["Retry-After"] =
                Math.Ceiling(retryAfter.TotalSeconds).ToString(
                    System.Globalization.CultureInfo.InvariantCulture);
        }

        await context.HttpContext.Response.WriteAsJsonAsync(
            new { error = "Too many requests. Please wait before trying again." },
            cancellationToken);
    };
    options.AddPolicy("auth-login", context =>
        RateLimitPartition.GetFixedWindowLimiter(
            GetClientAddress(context),
            _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = 8,
                Window = TimeSpan.FromMinutes(1),
                QueueLimit = 0,
                AutoReplenishment = true
            }));
    options.AddPolicy("auth-refresh", context =>
        RateLimitPartition.GetFixedWindowLimiter(
            GetClientAddress(context),
            _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = 10,
                Window = TimeSpan.FromMinutes(1),
                QueueLimit = 0,
                AutoReplenishment = true
            }));
    options.AddPolicy("register-code", context =>
        RateLimitPartition.GetFixedWindowLimiter(
            GetClientAddress(context),
            _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = 3,
                Window = TimeSpan.FromMinutes(15),
                QueueLimit = 0,
                AutoReplenishment = true
            }));
    options.AddPolicy("register-verify", context =>
        RateLimitPartition.GetFixedWindowLimiter(
            GetClientAddress(context),
            _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = 10,
                Window = TimeSpan.FromMinutes(15),
                QueueLimit = 0,
                AutoReplenishment = true
            }));
    options.AddPolicy("password-change", context =>
        RateLimitPartition.GetFixedWindowLimiter(
            GetClientAddress(context),
            _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = 5,
                Window = TimeSpan.FromMinutes(15),
                QueueLimit = 0,
                AutoReplenishment = true
            }));
    options.AddPolicy("password-reset", context =>
        RateLimitPartition.GetFixedWindowLimiter(
            GetClientAddress(context),
            _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = 3,
                Window = TimeSpan.FromMinutes(15),
                QueueLimit = 0,
                AutoReplenishment = true
            }));
});

var connectionString = builder.Configuration.GetConnectionString("CampusSync")
    ?? Environment.GetEnvironmentVariable("ConnectionStrings__CampusSync");
if (string.IsNullOrWhiteSpace(connectionString))
{
    throw new InvalidOperationException(
        "CampusSync database connection is not configured. Set " +
        "ConnectionStrings__CampusSync or configure ConnectionStrings:CampusSync " +
        "with .NET User Secrets.");
}

var smtpHost = builder.Configuration["Email:SmtpHost"]
    ?? builder.Configuration["CAMPUSSYNC_SMTP_HOST"];
var smtpUsername = builder.Configuration["Email:SmtpUsername"]
    ?? builder.Configuration["CAMPUSSYNC_SMTP_USERNAME"];
var smtpPassword = builder.Configuration["Email:SmtpPassword"]
    ?? builder.Configuration["CAMPUSSYNC_SMTP_PASSWORD"];
var emailConfigured =
    (!string.IsNullOrWhiteSpace(smtpHost) &&
     !string.IsNullOrWhiteSpace(smtpUsername) &&
     !string.IsNullOrWhiteSpace(smtpPassword)) ||
    File.Exists(Path.Combine(AppContext.BaseDirectory, "send_email.py"));
if (!emailConfigured && !builder.Environment.IsDevelopment())
{
    throw new InvalidOperationException(
        "CampusSync email delivery is not configured. Set Email:SmtpHost, " +
        "Email:SmtpUsername, and Email:SmtpPassword using environment variables " +
        "or .NET User Secrets.");
}
if (!emailConfigured)
    Console.Error.WriteLine("Email is disabled in Development until SMTP settings are configured.");

var database = new NpgsqlConnectionStringBuilder(connectionString).Database;
if (string.IsNullOrWhiteSpace(database))
{
    throw new InvalidOperationException(
        "The CampusSync PostgreSQL connection string must include a database name.");
}

try
{
    await EnsureDatabaseAndSchemaAsync(connectionString, database);
}
catch (NpgsqlException exception)
{
    throw new InvalidOperationException(
        "CampusSync could not connect to PostgreSQL or apply its database schema. Check the configured host, port, database, username, password, and SSL settings.",
        exception);
}

var dataSource = NpgsqlDataSource.Create(connectionString);
builder.Services.AddSingleton(dataSource);
builder.Services.AddSingleton<ComplaintCategoryModelService>();
builder.Services.AddSingleton<PythonEmailSender>();
builder.Services.AddSingleton(new EmailQueue(emailConfigured));
builder.Services.AddHostedService<EmailDeliveryService>();
builder.Services.AddHostedService<ComplaintEscalationService>();
builder.Services.AddHostedService<EventReminderService>();
builder.Services.AddHostedService<OrphanedMediaCleanupService>();
builder.Services.AddHostedService<MediaUploadCleanupService>();

var app = builder.Build();
app.UseExceptionHandler();

if (app.Environment.IsDevelopment())
{
    app.MapOpenApi();
}

await BootstrapAdminAsync(dataSource, app.Configuration);

app.UseRouting();
app.UseRateLimiter();

app.Use(async (context, next) =>
{
    var path = context.Request.Path;
    if (!path.StartsWithSegments("/api") ||
        path.StartsWithSegments("/api/v1/auth") ||
        path.StartsWithSegments("/api/v1/health"))
    {
        await next();
        return;
    }

    var authorization = context.Request.Headers.Authorization.ToString();
    var token = AuthEndpoints.GetAccessToken(context);
    if (string.IsNullOrWhiteSpace(authorization) && token is null)
    {
        await next();
        return;
    }
    if (token is null)
    {
        context.Response.StatusCode = StatusCodes.Status401Unauthorized;
        return;
    }
    if (token.Length < 32)
    {
        context.Response.StatusCode = StatusCodes.Status401Unauthorized;
        return;
    }

    await using var connection = await dataSource.OpenConnectionAsync(context.RequestAborted);
    await using var command = new NpgsqlCommand(
        """
        SELECT a.id, a.email, a.username, a.display_name, a.department_name,
               a.role, a.can_announce, a.can_view_leaderboard,
               aa.authority_level, aa.parent_account_id,
               a.is_verified, a.is_blocked, a.banned_until, a.is_demo
          FROM auth_sessions s
          JOIN accounts a ON a.id = s.account_id
          LEFT JOIN authority_accounts aa ON aa.account_id = a.id
         WHERE s.token_hash = @hash AND s.expires_at > NOW()
        """,
        connection);
    command.Parameters.AddWithValue(
        "hash",
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token))));
    await using var reader = await command.ExecuteReaderAsync(context.RequestAborted);
    if (!await reader.ReadAsync(context.RequestAborted))
    {
        context.Response.StatusCode = StatusCodes.Status401Unauthorized;
        return;
    }
    if (!reader.GetBoolean(10) || reader.GetBoolean(11) ||
        (!reader.IsDBNull(12) && reader.GetDateTime(12) > DateTime.UtcNow) ||
        (!app.Environment.IsDevelopment() && reader.GetBoolean(13)))
    {
        context.Response.StatusCode = StatusCodes.Status403Forbidden;
        return;
    }

    var user = new ApiUser(
        reader.GetGuid(0),
        reader.GetString(1),
        reader.GetString(2),
        reader.GetString(3),
        reader.GetString(4),
        reader.GetString(5),
        reader.IsDBNull(8) ? null : reader.GetInt32(8),
        reader.IsDBNull(9) ? null : reader.GetGuid(9),
        []);
    await reader.CloseAsync();
    var permissions = new List<AuthorityPermissionGrant>();
    if (user.Role == "authority")
    {
        await using var grants = new NpgsqlCommand(
            """
            SELECT permission_key, scope_type, scope_department
              FROM authority_permission_grants
             WHERE account_id = @account
            """,
            connection);
        grants.Parameters.AddWithValue("account", user.Id);
        await using var grantReader = await grants.ExecuteReaderAsync(context.RequestAborted);
        while (await grantReader.ReadAsync(context.RequestAborted))
        {
            permissions.Add(new AuthorityPermissionGrant(
                grantReader.GetString(0),
                grantReader.GetString(1),
                grantReader.IsDBNull(2) ? null : grantReader.GetString(2)));
        }
    }
    user = user with { PermissionGrants = permissions };
    context.Items["CampusSyncUser"] = user;
    await next();
});

app.MapGet("/api/v1/health", async (
    NpgsqlDataSource source,
    CancellationToken cancellationToken) =>
{
    await using var connection = await source.OpenConnectionAsync(cancellationToken);
    await using var command = new NpgsqlCommand("SELECT 1", connection);
    await command.ExecuteScalarAsync(cancellationToken);
    return Results.Ok(new
    {
        status = "ok",
        database = "connected",
        startedAtUtc
    });
});

app.MapAuthEndpoints();
app.MapPostEndpoints();
app.MapMediaUploadEndpoints();
app.MapEventEndpoints();
app.MapSocietyEndpoints();
app.MapComplaintGuidanceEndpoints();
app.MapCommentModerationEndpoints();
app.MapAdminEndpoints();
app.MapMetadataEndpoints();
app.MapAuthorityAdminEndpoints();

app.Run();

static string GetClientAddress(HttpContext context) =>
    context.Connection.RemoteIpAddress?.ToString() ?? "unknown";

static async Task BootstrapAdminAsync(NpgsqlDataSource source, IConfiguration configuration)
{
    var email = configuration["BootstrapAdmin:Email"]
        ?? Environment.GetEnvironmentVariable("CAMPUSSYNC_BOOTSTRAP_ADMIN_EMAIL");
    if (string.IsNullOrWhiteSpace(email)) return;
    var password = configuration["BootstrapAdmin:Password"]
        ?? Environment.GetEnvironmentVariable("CAMPUSSYNC_BOOTSTRAP_ADMIN_PASSWORD");
    if (string.IsNullOrWhiteSpace(password) || password.Length < 8 || password.Length > 256)
    {
        throw new InvalidOperationException(
            "Set a bootstrap administrator password of 8 to 256 characters.");
    }

    var username = configuration["BootstrapAdmin:Username"]
        ?? Environment.GetEnvironmentVariable("CAMPUSSYNC_BOOTSTRAP_ADMIN_USERNAME")
        ?? "campus_admin";
    var displayName = configuration["BootstrapAdmin:DisplayName"]
        ?? Environment.GetEnvironmentVariable("CAMPUSSYNC_BOOTSTRAP_ADMIN_NAME")
        ?? "CampusSync Administrator";
    var resetExistingPassword = bool.TryParse(
        configuration["BootstrapAdmin:ResetExistingPassword"],
        out var configuredResetExistingPassword) && configuredResetExistingPassword;

    await using var connection = await source.OpenConnectionAsync();
    await using var command = new NpgsqlCommand(
        """
        INSERT INTO accounts (
            id, email, username, display_name, department_name, role, is_verified,
            can_announce, can_view_leaderboard, password_hash, is_admin_created
        )
        VALUES (
            @id, @email, @username, @display, 'University Administration',
            'admin', TRUE, TRUE, TRUE, @password_hash, TRUE
        )
        ON CONFLICT (email) DO UPDATE
            SET role = 'admin', is_verified = TRUE, can_announce = TRUE,
                can_view_leaderboard = TRUE, password_hash = EXCLUDED.password_hash,
                is_demo = FALSE, is_admin_created = TRUE
         WHERE accounts.role <> 'admin' OR @reset_existing_password
        """,
        connection);
    command.Parameters.AddWithValue("id", Guid.NewGuid());
    command.Parameters.AddWithValue("email", email.Trim().ToLowerInvariant());
    command.Parameters.AddWithValue("username", username.Trim());
    command.Parameters.AddWithValue("display", displayName.Trim());
    command.Parameters.AddWithValue("password_hash", ApiSupport.HashPassword(password));
    command.Parameters.AddWithValue("reset_existing_password", resetExistingPassword);
    await command.ExecuteNonQueryAsync();
}

static async Task EnsureDatabaseAndSchemaAsync(string connectionString, string database)
{
    var databaseExists = false;
    try
    {
        await using var targetConnection = new NpgsqlConnection(connectionString);
        await targetConnection.OpenAsync();
        databaseExists = true;
    }
    catch (PostgresException exception) when (exception.SqlState == "3D000")
    {
        // A missing target database can still be provisioned when the server
        // allows connecting to its administrative database and creating one.
    }

    if (!databaseExists)
    {
        var adminBuilder = new NpgsqlConnectionStringBuilder(connectionString)
        {
            Database = "postgres"
        };

        await using var adminConnection = new NpgsqlConnection(adminBuilder.ConnectionString);
        await adminConnection.OpenAsync();
        await using var checkCommand = new NpgsqlCommand(
            "SELECT EXISTS (SELECT 1 FROM pg_database WHERE datname = @database)",
            adminConnection);
        checkCommand.Parameters.AddWithValue("database", database);

        var exists = (bool)(await checkCommand.ExecuteScalarAsync()
            ?? throw new InvalidOperationException("Could not check PostgreSQL database."));

        if (!exists)
        {
            var quotedDatabase = new NpgsqlCommandBuilder().QuoteIdentifier(database);
            await using var createCommand = new NpgsqlCommand(
                $"CREATE DATABASE {quotedDatabase}",
                adminConnection);
            await createCommand.ExecuteNonQueryAsync();
        }
    }

    var schemaPath = Path.Combine(AppContext.BaseDirectory, "database", "schema.sql");
    if (!File.Exists(schemaPath))
    {
        throw new FileNotFoundException(
            "The CampusSync database schema was not copied to the application output.",
            schemaPath);
    }

    var schema = await File.ReadAllTextAsync(schemaPath);
    await using var connection = new NpgsqlConnection(connectionString);
    await connection.OpenAsync();
    await using var schemaCommand = new NpgsqlCommand(schema, connection);
    await schemaCommand.ExecuteNonQueryAsync();
}
