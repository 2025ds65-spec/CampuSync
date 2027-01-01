using System.Globalization;
using System.Security.Cryptography;
using CampusSync.Api.Services;
using Microsoft.AspNetCore.Mvc;
using Npgsql;
using NpgsqlTypes;

namespace CampusSync.Api;

internal static class MediaUploadEndpoints
{
    private const int ChunkSize = 1024 * 1024;
    private const long MaximumUploadSize = 100 * 1024 * 1024;

    public static void MapMediaUploadEndpoints(this WebApplication app)
    {
        app.MapPost("/api/v1/media/uploads", async (
            MediaUploadInitRequest request,
            HttpContext context,
            NpgsqlDataSource source,
            CancellationToken cancellationToken) =>
        {
            var user = context.User();
            if (user is null) return Results.Unauthorized();
            if (string.IsNullOrWhiteSpace(request.FileName) ||
                request.FileName.Length > 255)
            {
                return Results.BadRequest(new { error = "Choose a valid media file name." });
            }
            if (request.Length is <= 0 or > MaximumUploadSize)
                return Results.BadRequest(new { error = "Media files must be between 1 byte and 100 MB." });
            if (request.Sha256 is null ||
                request.Sha256.Length != 64 ||
                request.Sha256.Any(character => !Uri.IsHexDigit(character)))
            {
                return Results.BadRequest(new { error = "The media integrity fingerprint is invalid." });
            }

            var fileName = Path.GetFileName(request.FileName.Trim());
            var contentType = ContentTypeFromFileName(fileName);
            if (contentType is null)
                return Results.BadRequest(new { error = "Supported media: JPG, PNG, WEBP, MP4, MOV." });

            var uploadId = Guid.NewGuid();
            var expiresAt = DateTimeOffset.UtcNow.AddHours(24);
            await using var connection = await source.OpenConnectionAsync(cancellationToken);
            await using var command = new NpgsqlCommand(
                """
                INSERT INTO media_upload_sessions (
                    id, owner_id, file_name, content_type, total_bytes, expected_sha256,
                    chunk_size, expires_at
                )
                VALUES (
                    @id, @owner, @file_name, @content_type, @length, @sha256,
                    @chunk_size, @expires_at
                )
                """,
                connection);
            command.Parameters.AddWithValue("id", uploadId);
            command.Parameters.AddWithValue("owner", user.Id);
            command.Parameters.AddWithValue("file_name", fileName);
            command.Parameters.AddWithValue("content_type", contentType);
            command.Parameters.AddWithValue("length", request.Length);
            command.Parameters.AddWithValue("sha256", request.Sha256.ToLowerInvariant());
            command.Parameters.AddWithValue("chunk_size", ChunkSize);
            command.Parameters.AddWithValue("expires_at", expiresAt);
            await command.ExecuteNonQueryAsync(cancellationToken);

            return Results.Created($"/api/v1/media/uploads/{uploadId}", new
            {
                uploadId,
                chunkSize = ChunkSize,
                offset = 0L,
                totalBytes = request.Length,
                expiresAt
            });
        });

        app.MapGet("/api/v1/media/uploads/{uploadId:guid}", async (
            Guid uploadId,
            HttpContext context,
            NpgsqlDataSource source,
            CancellationToken cancellationToken) =>
        {
            var user = context.User();
            if (user is null) return Results.Unauthorized();
            await using var connection = await source.OpenConnectionAsync(cancellationToken);
            await using var command = new NpgsqlCommand(
                """
                SELECT s.current_offset, s.total_bytes, s.chunk_size, s.status,
                       s.media_id, s.expires_at, m.content_type, m.byte_length
                  FROM media_upload_sessions s
                  LEFT JOIN media_assets m ON m.id = s.media_id
                 WHERE s.id = @upload AND s.owner_id = @owner
                """,
                connection);
            command.Parameters.AddWithValue("upload", uploadId);
            command.Parameters.AddWithValue("owner", user.Id);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            if (!await reader.ReadAsync(cancellationToken)) return Results.NotFound();
            if (reader.GetDateTime(5) <= DateTime.UtcNow)
                return Results.StatusCode(StatusCodes.Status410Gone);
            return Results.Ok(new
            {
                uploadId,
                offset = reader.GetInt64(0),
                totalBytes = reader.GetInt64(1),
                chunkSize = reader.GetInt32(2),
                status = reader.GetString(3),
                mediaId = reader.IsDBNull(4) ? (Guid?)null : reader.GetGuid(4),
                contentType = reader.IsDBNull(6) ? null : reader.GetString(6),
                length = reader.IsDBNull(7) ? (long?)null : reader.GetInt64(7)
            });
        });

        app.MapPut("/api/v1/media/uploads/{uploadId:guid}/chunk", async (
            Guid uploadId,
            HttpContext context,
            NpgsqlDataSource source,
            CancellationToken cancellationToken) =>
        {
            var user = context.User();
            if (user is null) return Results.Unauthorized();
            if (!long.TryParse(
                    context.Request.Headers["Upload-Offset"],
                    NumberStyles.None,
                    CultureInfo.InvariantCulture,
                    out var requestedOffset) ||
                requestedOffset < 0)
            {
                return Results.BadRequest(new { error = "A valid Upload-Offset header is required." });
            }

            await using var connection = await source.OpenConnectionAsync(cancellationToken);
            await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
            await using var session = new NpgsqlCommand(
                """
                SELECT total_bytes, current_offset, chunk_size, status, expires_at
                  FROM media_upload_sessions
                 WHERE id = @upload AND owner_id = @owner
                 FOR UPDATE
                """,
                connection,
                transaction);
            session.Parameters.AddWithValue("upload", uploadId);
            session.Parameters.AddWithValue("owner", user.Id);
            await using var reader = await session.ExecuteReaderAsync(cancellationToken);
            if (!await reader.ReadAsync(cancellationToken)) return Results.NotFound();
            var totalBytes = reader.GetInt64(0);
            var currentOffset = reader.GetInt64(1);
            var chunkSize = reader.GetInt32(2);
            var status = reader.GetString(3);
            var expiresAt = reader.GetDateTime(4);
            await reader.CloseAsync();

            if (expiresAt <= DateTime.UtcNow)
                return Results.StatusCode(StatusCodes.Status410Gone);
            if (status != "uploading")
                return Results.Conflict(new { error = "This upload has already completed.", offset = currentOffset });
            if (requestedOffset != currentOffset)
                return Results.Conflict(new { error = "Upload offset has changed.", offset = currentOffset });

            var uploadPath = UploadPath(context.RequestServices.GetRequiredService<IConfiguration>(), uploadId);
            if (currentOffset > 0 &&
                (!File.Exists(uploadPath) || new FileInfo(uploadPath).Length < currentOffset))
            {
                if (File.Exists(uploadPath))
                {
                    await using var lostData = new FileStream(
                        uploadPath,
                        FileMode.Open,
                        FileAccess.Write,
                        FileShare.None);
                    lostData.SetLength(0);
                }
                await using var reset = new NpgsqlCommand(
                    """
                    UPDATE media_upload_sessions SET current_offset = 0
                     WHERE id = @upload AND owner_id = @owner AND current_offset = @offset
                    """,
                    connection,
                    transaction);
                reset.Parameters.AddWithValue("upload", uploadId);
                reset.Parameters.AddWithValue("owner", user.Id);
                reset.Parameters.AddWithValue("offset", currentOffset);
                await reset.ExecuteNonQueryAsync(cancellationToken);
                await transaction.CommitAsync(cancellationToken);
                return Results.Conflict(new
                {
                    error = "Temporary upload data was lost; restarting from the beginning.",
                    offset = 0
                });
            }

            var expectedLength = (int)Math.Min(chunkSize, totalBytes - currentOffset);
            if (expectedLength <= 0 ||
                context.Request.ContentLength is long contentLength &&
                contentLength != expectedLength)
            {
                return Results.BadRequest(new { error = "Chunk size does not match the upload session." });
            }

            Directory.CreateDirectory(Path.GetDirectoryName(uploadPath)!);
            await using (var output = new FileStream(
                uploadPath,
                FileMode.OpenOrCreate,
                FileAccess.Write,
                FileShare.None,
                81920,
                FileOptions.Asynchronous))
            {
                output.SetLength(currentOffset);
                output.Position = currentOffset;
                var buffer = new byte[81920];
                var received = 0;
                while (true)
                {
                    var read = await context.Request.Body.ReadAsync(
                        buffer.AsMemory(),
                        cancellationToken);
                    if (read == 0) break;
                    if (received + read > expectedLength)
                    {
                        output.SetLength(currentOffset);
                        return Results.BadRequest(new { error = "Chunk exceeds the expected size." });
                    }
                    await output.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
                    received += read;
                }

                if (received != expectedLength)
                {
                    output.SetLength(currentOffset);
                    return Results.BadRequest(new { error = "Chunk is incomplete; retry from the reported offset." });
                }
                await output.FlushAsync(cancellationToken);
                output.Flush(flushToDisk: true);
            }

            var newOffset = currentOffset + expectedLength;
            await using var update = new NpgsqlCommand(
                """
                UPDATE media_upload_sessions
                   SET current_offset = @offset
                 WHERE id = @upload AND owner_id = @owner
                   AND status = 'uploading' AND current_offset = @previous_offset
                """,
                connection,
                transaction);
            update.Parameters.AddWithValue("offset", newOffset);
            update.Parameters.AddWithValue("upload", uploadId);
            update.Parameters.AddWithValue("owner", user.Id);
            update.Parameters.AddWithValue("previous_offset", currentOffset);
            if (await update.ExecuteNonQueryAsync(cancellationToken) != 1)
                return Results.Conflict(new { error = "Upload offset has changed." });
            await transaction.CommitAsync(cancellationToken);
            return Results.Ok(new { offset = newOffset });
        }).WithMetadata(new RequestSizeLimitAttribute(ChunkSize + 64 * 1024));

        app.MapPost("/api/v1/media/uploads/{uploadId:guid}/complete", async (
            Guid uploadId,
            HttpContext context,
            NpgsqlDataSource source,
            IConfiguration configuration,
            CancellationToken cancellationToken) =>
        {
            var user = context.User();
            if (user is null) return Results.Unauthorized();
            await using var connection = await source.OpenConnectionAsync(cancellationToken);
            await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
            await using var session = new NpgsqlCommand(
                """
                SELECT s.content_type, s.expected_sha256, s.total_bytes,
                       s.current_offset, s.status, s.media_id, s.expires_at,
                       m.content_type, m.byte_length
                  FROM media_upload_sessions s
                  LEFT JOIN media_assets m ON m.id = s.media_id
                 WHERE s.id = @upload AND s.owner_id = @owner
                 FOR UPDATE OF s
                """,
                connection,
                transaction);
            session.Parameters.AddWithValue("upload", uploadId);
            session.Parameters.AddWithValue("owner", user.Id);
            await using var reader = await session.ExecuteReaderAsync(cancellationToken);
            if (!await reader.ReadAsync(cancellationToken)) return Results.NotFound();
            var contentType = reader.GetString(0);
            var expectedSha256 = reader.GetString(1);
            var totalBytes = reader.GetInt64(2);
            var offset = reader.GetInt64(3);
            var status = reader.GetString(4);
            var mediaId = reader.IsDBNull(5) ? (Guid?)null : reader.GetGuid(5);
            var expiresAt = reader.GetDateTime(6);
            var completedContentType = reader.IsDBNull(7) ? null : reader.GetString(7);
            var completedLength = reader.IsDBNull(8) ? (long?)null : reader.GetInt64(8);
            await reader.CloseAsync();

            if (expiresAt <= DateTime.UtcNow)
                return Results.StatusCode(StatusCodes.Status410Gone);
            if (status == "completed" && mediaId is Guid completedId &&
                completedContentType is not null && completedLength is long length)
            {
                return Results.Ok(CompletedResponse(completedId, completedContentType, length));
            }
            if (offset != totalBytes)
                return Results.Conflict(new { error = "Upload is incomplete.", offset, totalBytes });

            var sourcePath = UploadPath(configuration, uploadId);
            if (!File.Exists(sourcePath) || new FileInfo(sourcePath).Length != totalBytes)
            {
                if (File.Exists(sourcePath))
                {
                    await using var lostData = new FileStream(
                        sourcePath,
                        FileMode.Open,
                        FileAccess.Write,
                        FileShare.None);
                    lostData.SetLength(0);
                }
                await using var reset = new NpgsqlCommand(
                    """
                    UPDATE media_upload_sessions SET current_offset = 0
                     WHERE id = @upload AND owner_id = @owner AND status = 'uploading'
                    """,
                    connection,
                    transaction);
                reset.Parameters.AddWithValue("upload", uploadId);
                reset.Parameters.AddWithValue("owner", user.Id);
                await reset.ExecuteNonQueryAsync(cancellationToken);
                await transaction.CommitAsync(cancellationToken);
                return Results.Conflict(new
                {
                    error = "Temporary upload data was lost; restarting from the beginning.",
                    offset = 0
                });
            }

            await using (var input = File.OpenRead(sourcePath))
            {
                var actualHash = await SHA256.HashDataAsync(input, cancellationToken);
                var expectedHash = Convert.FromHexString(expectedSha256);
                if (!CryptographicOperations.FixedTimeEquals(actualHash, expectedHash))
                    return Results.BadRequest(new { error = "Uploaded media failed its integrity check." });
            }

            var signature = new byte[12];
            await using (var input = new FileStream(
                sourcePath,
                FileMode.Open,
                FileAccess.Read,
                FileShare.Read,
                81920,
                FileOptions.Asynchronous))
            {
                var read = await input.ReadAsync(signature.AsMemory(), cancellationToken);
                if (!PostEndpoints.HasValidSignature(contentType, signature, read))
                    return Results.BadRequest(new { error = "The uploaded file content does not match its format." });
            }

            var mediaIdToCreate = Guid.NewGuid();
            var storageKey = mediaIdToCreate.ToString("N");
            var mediaDirectory = MediaDirectory(configuration);
            Directory.CreateDirectory(mediaDirectory);
            var mediaPath = Path.Combine(mediaDirectory, storageKey);
            var thumbnailPath = contentType.StartsWith("image/", StringComparison.Ordinal)
                ? mediaPath + ".thumb.webp"
                : null;
            var ownsMedia = false;
            var ownsThumbnail = false;
            var stored = false;
            try
            {
                try
                {
                    await using var output = new FileStream(
                        mediaPath,
                        FileMode.CreateNew,
                        FileAccess.Write,
                        FileShare.None,
                        81920,
                        FileOptions.Asynchronous);
                    ownsMedia = true;
                    if (thumbnailPath is not null)
                    {
                        await using var thumbnail = new FileStream(
                            thumbnailPath,
                            FileMode.CreateNew,
                            FileAccess.Write,
                            FileShare.None,
                            81920,
                            FileOptions.Asynchronous);
                        ownsThumbnail = true;
                        await ImageMetadataSanitizer.ProcessAsync(
                            () => File.OpenRead(sourcePath),
                            output,
                            thumbnail,
                            contentType,
                            cancellationToken);
                    }
                    else
                    {
                        await using var input = File.OpenRead(sourcePath);
                        await input.CopyToAsync(output, cancellationToken);
                    }
                }
                catch (InvalidDataException)
                {
                    return Results.BadRequest(new
                    {
                        error = "The uploaded image is malformed or exceeds processing limits."
                    });
                }

                var storedLength = new FileInfo(mediaPath).Length;
                if (storedLength is <= 0 or > MaximumUploadSize)
                    return Results.BadRequest(new { error = "The processed media exceeds the 100 MB size limit." });

                await using var insertMedia = new NpgsqlCommand(
                    """
                    INSERT INTO media_assets (id, owner_id, storage_key, content_type, byte_length)
                    VALUES (@id, @owner, @key, @type, @length)
                    """,
                    connection,
                    transaction);
                insertMedia.Parameters.AddWithValue("id", mediaIdToCreate);
                insertMedia.Parameters.AddWithValue("owner", user.Id);
                insertMedia.Parameters.AddWithValue("key", storageKey);
                insertMedia.Parameters.AddWithValue("type", contentType);
                insertMedia.Parameters.AddWithValue("length", storedLength);
                await insertMedia.ExecuteNonQueryAsync(cancellationToken);

                await using var complete = new NpgsqlCommand(
                    """
                    UPDATE media_upload_sessions
                       SET status = 'completed', media_id = @media_id
                     WHERE id = @upload AND owner_id = @owner AND status = 'uploading'
                    """,
                    connection,
                    transaction);
                complete.Parameters.AddWithValue("media_id", mediaIdToCreate);
                complete.Parameters.AddWithValue("upload", uploadId);
                complete.Parameters.AddWithValue("owner", user.Id);
                await complete.ExecuteNonQueryAsync(cancellationToken);
                await transaction.CommitAsync(cancellationToken);
                stored = true;
                File.Delete(sourcePath);
                return Results.Created(
                    $"/api/v1/media/{mediaIdToCreate}",
                    CompletedResponse(mediaIdToCreate, contentType, storedLength));
            }
            finally
            {
                if (!stored)
                {
                    if (ownsMedia && File.Exists(mediaPath))
                        File.Delete(mediaPath);
                    if (ownsThumbnail && thumbnailPath is not null && File.Exists(thumbnailPath))
                        File.Delete(thumbnailPath);
                }
            }
        });

        app.MapDelete("/api/v1/media/uploads/{uploadId:guid}", async (
            Guid uploadId,
            HttpContext context,
            NpgsqlDataSource source,
            IConfiguration configuration,
            CancellationToken cancellationToken) =>
        {
            var user = context.User();
            if (user is null) return Results.Unauthorized();
            await using var connection = await source.OpenConnectionAsync(cancellationToken);
            await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
            await using var current = new NpgsqlCommand(
                """
                SELECT id
                  FROM media_upload_sessions
                 WHERE id = @upload AND owner_id = @owner AND status = 'uploading'
                 FOR UPDATE
                """,
                connection,
                transaction);
            current.Parameters.AddWithValue("upload", uploadId);
            current.Parameters.AddWithValue("owner", user.Id);
            if (await current.ExecuteScalarAsync(cancellationToken) is not Guid)
                return Results.NotFound();
            var sourcePath = UploadPath(configuration, uploadId);
            if (File.Exists(sourcePath)) File.Delete(sourcePath);
            await using var delete = new NpgsqlCommand(
                """
                DELETE FROM media_upload_sessions
                 WHERE id = @upload AND owner_id = @owner AND status = 'uploading'
                """,
                connection,
                transaction);
            delete.Parameters.AddWithValue("upload", uploadId);
            delete.Parameters.AddWithValue("owner", user.Id);
            await delete.ExecuteNonQueryAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return Results.NoContent();
        });
    }

    internal static string MediaDirectory(IConfiguration configuration) =>
        configuration["Media:Path"]
        ?? Environment.GetEnvironmentVariable("CAMPUSSYNC_MEDIA_PATH")
        ?? Path.Combine(AppContext.BaseDirectory, "uploads");

    internal static string UploadPath(IConfiguration configuration, Guid uploadId) =>
        Path.Combine(MediaDirectory(configuration), ".uploads", uploadId.ToString("N") + ".part");

    private static string? ContentTypeFromFileName(string fileName) =>
        Path.GetExtension(fileName).ToLowerInvariant() switch
        {
            ".jpg" or ".jpeg" => "image/jpeg",
            ".png" => "image/png",
            ".webp" => "image/webp",
            ".mp4" => "video/mp4",
            ".mov" => "video/quicktime",
            _ => null
        };

    private static object CompletedResponse(Guid mediaId, string contentType, long length) => new
    {
        id = mediaId,
        contentType,
        length,
        url = $"/api/v1/media/{mediaId}",
        thumbnailUrl = contentType.StartsWith("image/", StringComparison.Ordinal)
            ? $"/api/v1/media/{mediaId}?thumbnail=true"
            : null
    };
}
