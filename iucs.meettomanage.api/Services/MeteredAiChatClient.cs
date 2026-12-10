using iucs.meettomanage.api.Saas;
using iucs.meettomanage.api.Tenancy;
using iucs.meettomanage.application.Common;
using iucs.meettomanage.application.Common.Exceptions;
using iucs.meettomanage.application.Common.Interfaces;
using iucs.meettomanage.application.Common.Options;
using iucs.meettomanage.application.Services;
using Microsoft.Extensions.Options;

namespace iucs.meettomanage.api.Services;

/// <summary>
/// The AI client academies use in multi-tenant mode. Every call goes to the platform's own Ollama provider (legacy HetznerAi
/// endpoint, key and model); an endpoint or key an academy saved is ignored, so its usage cannot leave the meter.
/// Each call is refused once the academy's monthly token allowance is used up, and its tokens are recorded against
/// that academy in the master database.
/// </summary>
public sealed class MeteredAiChatClient(
    OllamaChatClient inner,
    IOptions<HetznerAiOptions> options,
    TenantContext tenant,
    AiTokenMeter meter,
    ISettingsService settings) : IAiChatClient
{
    private const string TenantAiSettingKey = "ai.enabled";
    private readonly HetznerAiOptions _options = options.Value;

    public bool UsesPlatformProvider => true;

    private Guid TenantId => tenant.TenantId ?? throw new InvalidOperationException("AI calls need a bound academy.");

    public async Task<AiChatCompletion> CompleteAsync(string endpoint, string? bearerKey, string model,
        IReadOnlyList<AiChatTurn> messages, int maxTokens, double temperature, CancellationToken cancellationToken = default)
    {
        var tenantId = TenantId;
        await EnsureTenantAiEnabledAsync(cancellationToken);
        if (!_options.IsConfigured) throw new InvalidOperationException("AI is not set up on this platform.");
        await meter.EnsureWithinAllowanceAsync(tenantId, cancellationToken);
        var completion = await inner.CompleteAsync(_options.Endpoint, _options.ApiKey, _options.Model, messages, maxTokens, temperature, cancellationToken);
        await meter.RecordAsync(tenantId, AiUsageScope.Current, completion.PromptTokens, completion.CompletionTokens);
        return completion;
    }

    /// <summary>Academies don't choose a model on the platform's key; the platform model is the only one offered.</summary>
    public async Task<IReadOnlyList<string>> ListModelsAsync(string endpoint, string? bearerKey, CancellationToken cancellationToken = default)
    {
        await EnsureTenantAiEnabledAsync(cancellationToken);
        return string.IsNullOrWhiteSpace(_options.Model) ? [] : [_options.Model];
    }

    private async Task EnsureTenantAiEnabledAsync(CancellationToken cancellationToken)
    {
        var configured = (await settings.GetPublicAsync(cancellationToken))
            .FirstOrDefault(item => string.Equals(item.Key, TenantAiSettingKey, StringComparison.OrdinalIgnoreCase));

        if (string.Equals(configured?.Value, "false", StringComparison.OrdinalIgnoreCase))
            throw new ForbiddenException("AI features are disabled for this academy.");
    }
}
