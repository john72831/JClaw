using System.ComponentModel.DataAnnotations;

namespace LineAIAssistant.Options;

public sealed class LineMessagingOptions : IValidatableObject
{
    public const string SectionName = "LineMessaging";

    [Required]
    public string ChannelSecret { get; init; } = string.Empty;

    public string ChannelId { get; init; } = string.Empty;

    public string ChannelAccessToken { get; init; } = string.Empty;

    public bool AutoRefreshAccessToken { get; init; }

    [Range(60, 86400)]
    public int AccessTokenRefreshSkewSeconds { get; init; } = 300;

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (AutoRefreshAccessToken)
        {
            if (string.IsNullOrWhiteSpace(ChannelId))
            {
                yield return new ValidationResult(
                    $"{nameof(ChannelId)} is required when {nameof(AutoRefreshAccessToken)} is enabled.",
                    [nameof(ChannelId)]);
            }

            if (!string.IsNullOrWhiteSpace(ChannelId) && !ChannelId.All(char.IsDigit))
            {
                yield return new ValidationResult(
                    $"{nameof(ChannelId)} must be the numeric LINE Messaging API channel ID.",
                    [nameof(ChannelId)]);
            }

            yield break;
        }

        if (string.IsNullOrWhiteSpace(ChannelAccessToken))
        {
            yield return new ValidationResult(
                $"{nameof(ChannelAccessToken)} is required when {nameof(AutoRefreshAccessToken)} is disabled.",
                [nameof(ChannelAccessToken)]);
        }
    }
}