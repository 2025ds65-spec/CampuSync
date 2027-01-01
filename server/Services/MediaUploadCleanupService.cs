using CampusSync.Api;
using Npgsql;

namespace CampusSync.Api.Services;

public sealed class MediaUploadCleanupService(
    NpgsqlDataSource dataSource,
    IConfiguration configuration,
    ILogger<MediaUploadCleanupService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromHours(1));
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
                SELECT id
                  FROM media_upload_sessions
                 WHERE expires_at <= NOW()
                """,
                connection);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            var expired = new List<Guid>();
            while (await reader.ReadAsync(cancellationToken))
                expired.Add(reader.GetGuid(0));
            await reader.CloseAsync();

            foreach (var uploadId in expired)
            {
                var path = MediaUploadEndpoints.UploadPath(configuration, uploadId);
                try
                {
                    if (File.Exists(path)) File.Delete(path);
                }
                catch (IOException error)
                {
                    logger.LogError(error, "Could not delete expired upload {UploadId}.", uploadId);
                    continue;
                }
                catch (UnauthorizedAccessException error)
                {
                    logger.LogError(error, "Could not delete expired upload {UploadId}.", uploadId);
                    continue;
                }

                await using var delete = new NpgsqlCommand(
                    """
                    DELETE FROM media_upload_sessions
                     WHERE id = @upload AND expires_at <= NOW()
                    """,
                    connection);
                delete.Parameters.AddWithValue("upload", uploadId);
                await delete.ExecuteNonQueryAsync(cancellationToken);
            }
            if (expired.Count > 0)
                logger.LogInformation("Removed {Count} expired media uploads.", expired.Count);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (Exception error)
        {
            logger.LogError(error, "Expired media upload cleanup failed.");
        }
    }
}
