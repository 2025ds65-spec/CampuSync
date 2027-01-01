using System.ComponentModel;
using System.Security.Cryptography;
using System.Text;
using Npgsql;

namespace CampusSync.Api.Services;

public sealed class EmailDeliveryService(
    EmailQueue queue,
    PythonEmailSender sender,
    NpgsqlDataSource dataSource,
    ILogger<EmailDeliveryService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await foreach (var job in queue.ReadAllAsync(stoppingToken))
        {
            var recipientHash = Convert.ToHexString(
                SHA256.HashData(Encoding.UTF8.GetBytes(job.Recipient.ToLowerInvariant())));
            for (var attempt = 1; attempt <= 3; attempt++)
            {
                try
                {
                    await sender.SendVerificationCodeAsync(
                        job.Recipient,
                        job.Code,
                        stoppingToken,
                        job.PasswordReset);
                    break;
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception exception) when (
                    exception is IOException or InvalidOperationException or Win32Exception)
                {
                    if (attempt == 3)
                    {
                        logger.LogError(
                            "Email delivery failed after {AttemptCount} attempts for recipient hash {RecipientHash}; failure type {FailureType}: {FailureDetail}",
                            attempt,
                            recipientHash,
                            exception.GetType().Name,
                            exception.Message);
                        await RecordFailureAsync(
                            job,
                            recipientHash,
                            exception.GetType().Name,
                            attempt,
                            stoppingToken);
                        break;
                    }

                    logger.LogWarning(
                        "Email delivery attempt {Attempt} failed for recipient hash {RecipientHash}; retrying after {FailureType}: {FailureDetail}",
                        attempt,
                        recipientHash,
                        exception.GetType().Name,
                        exception.Message);
                    await Task.Delay(TimeSpan.FromSeconds(attempt * 2), stoppingToken);
                }
            }
        }
    }

    private async Task RecordFailureAsync(
        EmailJob job,
        string recipientHash,
        string failureType,
        int attempts,
        CancellationToken cancellationToken)
    {
        try
        {
            await using var connection =
                await dataSource.OpenConnectionAsync(cancellationToken);
            await using var command = new NpgsqlCommand(
                """
                INSERT INTO email_delivery_failures (
                    id, recipient_hash, purpose, attempts, failure_type
                )
                VALUES (@id, @recipient_hash, @purpose, @attempts, @failure_type)
                """,
                connection);
            command.Parameters.AddWithValue("id", Guid.NewGuid());
            command.Parameters.AddWithValue("recipient_hash", recipientHash);
            command.Parameters.AddWithValue(
                "purpose",
                job.PasswordReset ? "password_reset" : "signup");
            command.Parameters.AddWithValue("attempts", attempts);
            command.Parameters.AddWithValue("failure_type", failureType);
            await command.ExecuteNonQueryAsync(cancellationToken);
        }
        catch (NpgsqlException exception)
        {
            logger.LogError(
                exception,
                "Could not persist email delivery failure for recipient hash {RecipientHash}.",
                recipientHash);
        }
    }
}
