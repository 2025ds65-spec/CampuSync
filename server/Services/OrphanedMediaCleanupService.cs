using Npgsql;

namespace CampusSync.Api.Services;

public sealed class OrphanedMediaCleanupService(
    NpgsqlDataSource dataSource,
    IConfiguration configuration,
    ILogger<OrphanedMediaCleanupService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromHours(6));
        do
        {
            await CleanupAsync(stoppingToken);
        } while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    private async Task CleanupAsync(CancellationToken cancellationToken)
    {
        try
        {
            await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
            await using var command = new NpgsqlCommand(
                """
                DELETE FROM media_assets
                 WHERE created_at < NOW() - INTERVAL '24 hours'
                   AND NOT EXISTS (
                       SELECT 1 FROM post_media pm WHERE pm.media_id = media_assets.id
                   )
                   AND NOT EXISTS (
                       SELECT 1 FROM accounts a
                        WHERE a.avatar_url = '/api/v1/media/' || media_assets.id::text
                   )
                RETURNING id, storage_key
                """,
                connection);

            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            var removed = new List<(Guid Id, string Key)>();
            while (await reader.ReadAsync(cancellationToken))
                removed.Add((reader.GetGuid(0), reader.GetString(1)));
            await reader.CloseAsync();

            var directory = configuration["Media:Path"]
                ?? Environment.GetEnvironmentVariable("CAMPUSSYNC_MEDIA_PATH")
                ?? Path.Combine(AppContext.BaseDirectory, "uploads");
            foreach (var media in removed)
            {
                var filePath = Path.Combine(directory, media.Key);
                if (File.Exists(filePath))
                    File.Delete(filePath);
                var thumbnailPath = filePath + ".thumb.webp";
                if (File.Exists(thumbnailPath))
                    File.Delete(thumbnailPath);
            }
            if (removed.Count > 0)
                logger.LogInformation("Removed {Count} orphaned media assets.", removed.Count);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (Exception error)
        {
            logger.LogError(error, "Orphaned media cleanup failed.");
        }
    }
}
