using System.Security.Cryptography;
using System.Text;
using LineAIAssistant.Options;
using LineAIAssistant.Services;
using Microsoft.Extensions.Options;

namespace LineAIAssistant.Tests;

public sealed class SignatureValidatorTests
{
    [Fact]
    public void IsValid_ReturnsTrue_WhenSignatureMatchesPayload()
    {
        const string secret = "test-secret";
        const string payload = "{\"events\":[]}";
        var validator = new SignatureValidator(Microsoft.Extensions.Options.Options.Create(new LineMessagingOptions
        {
            ChannelSecret = secret,
            ChannelAccessToken = "unused"
        }));

        var signature = ComputeSignature(secret, payload);

        Assert.True(validator.IsValid(payload, signature));
    }

    [Fact]
    public void IsValid_ReturnsFalse_WhenSignatureDoesNotMatch()
    {
        var validator = new SignatureValidator(Microsoft.Extensions.Options.Options.Create(new LineMessagingOptions
        {
            ChannelSecret = "test-secret",
            ChannelAccessToken = "unused"
        }));

        Assert.False(validator.IsValid("{}", "invalid-signature"));
    }

    private static string ComputeSignature(string secret, string payload)
    {
        using var hmac = new HMACSHA256(Encoding.UTF8.GetBytes(secret));
        return Convert.ToBase64String(hmac.ComputeHash(Encoding.UTF8.GetBytes(payload)));
    }
}