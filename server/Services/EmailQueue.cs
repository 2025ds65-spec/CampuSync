using System.Threading.Channels;

namespace CampusSync.Api.Services;

public sealed record EmailJob(string Recipient, string Code, bool PasswordReset);

public sealed class EmailQueue
{
    private readonly Channel<EmailJob> _channel;

    public EmailQueue(bool enabled = true)
    {
        IsEnabled = enabled;
        _channel = Channel.CreateBounded<EmailJob>(
            new BoundedChannelOptions(256)
            {
                FullMode = BoundedChannelFullMode.Wait,
                SingleReader = true,
                SingleWriter = false
            });
    }

    public bool IsEnabled { get; }

    public bool TryEnqueue(EmailJob job) =>
        IsEnabled && _channel.Writer.TryWrite(job);

    public IAsyncEnumerable<EmailJob> ReadAllAsync(CancellationToken cancellationToken) =>
        _channel.Reader.ReadAllAsync(cancellationToken);
}
