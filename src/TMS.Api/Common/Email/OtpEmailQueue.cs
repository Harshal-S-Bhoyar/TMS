using System.Threading.Channels;

namespace TMS.Api.Common.Email;

public sealed record OtpEmailWorkItem(Guid OtpRowId, Guid UserId, string ToEmail, string OtpCode);

public sealed class OtpEmailQueue
{
    public const int Capacity = 256;

    private readonly Channel<OtpEmailWorkItem> _channel;

    public OtpEmailQueue()
    {
        // FullMode = Wait is required so Writer.TryWrite returns false when full instead of silently dropping
        var options = new BoundedChannelOptions(Capacity)
        {
            SingleReader = true,
            SingleWriter = false,
            FullMode = BoundedChannelFullMode.Wait
        };
        _channel = Channel.CreateBounded<OtpEmailWorkItem>(options);
    }

    public ChannelReader<OtpEmailWorkItem> Reader
    {
        get { return _channel.Reader; }
    }

    public bool TryEnqueue(OtpEmailWorkItem item)
    {
        return _channel.Writer.TryWrite(item);
    }
}
