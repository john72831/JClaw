using System.Security.Cryptography;
using System.Text;
using LineAIAssistant.Options;
using Microsoft.Extensions.Options;

namespace LineAIAssistant.Services;

public sealed class SignatureValidator
{
    private readonly byte[] _channelSecretBytes;

    public SignatureValidator(IOptions<LineMessagingOptions> options)
    {
        _channelSecretBytes = Encoding.UTF8.GetBytes(options.Value.ChannelSecret);
    }

    public bool IsValid(string payload, string? signatureHeader)
    {
        if (string.IsNullOrWhiteSpace(signatureHeader) || _channelSecretBytes.Length == 0)
        {
            return false;
        }

        using var hmac = new HMACSHA256(_channelSecretBytes);
        var hash = hmac.ComputeHash(Encoding.UTF8.GetBytes(payload));
        var expectedSignature = Convert.ToBase64String(hash);

        return CryptographicOperations.FixedTimeEquals(
            Encoding.UTF8.GetBytes(expectedSignature),
            Encoding.UTF8.GetBytes(signatureHeader));
    }
}