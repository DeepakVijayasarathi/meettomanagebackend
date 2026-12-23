using System.Text.Json;
using iucs.meettomanage.application.Common.Interfaces;
using iucs.meettomanage.domain.Entities.Billing;
using iucs.meettomanage.domain.Entities.Integrations;
using iucs.meettomanage.domain.Repository;
using Microsoft.EntityFrameworkCore;

namespace iucs.meettomanage.api.Services.Payments
{
    /// <summary>
    /// The DI IPaymentGateway. Routes each call to the adapter matching the department
    /// account's GatewayProvider, with credentials read live from the matching
    /// Settings → Integrations record. Falls back to the simulated gateway whenever the
    /// integration is disabled or its credentials are blank, so the platform works
    /// end-to-end before the client provides keys — and goes live by just filling them in.
    /// </summary>
    public class PaymentGatewayDispatcher : IPaymentGateway
    {
        private readonly IUnitOfWork _unitOfWork;
        private readonly IEnumerable<IGatewayAdapter> _adapters;
        private readonly SimulatedPaymentGateway _simulated;
        private readonly ILogger<PaymentGatewayDispatcher> _logger;
        private readonly bool _allowSimulated;

        /// <summary>
        /// The simulated gateway hands out a fake link that no provider will ever settle. It is
        /// only acceptable for local development and demos: in Production a payer must never be
        /// sent to a link that silently does nothing, so an unconfigured gateway is reported as
        /// unavailable instead. Opt in explicitly with Payments:AllowSimulatedGateway=true (e.g. a
        /// staging demo tenant).
        /// </summary>
        internal const string SimulatedBlockedReason =
            "Online payment is not set up yet. Please pay at the centre or contact your academy.";

        public PaymentGatewayDispatcher(
            IUnitOfWork unitOfWork,
            IEnumerable<IGatewayAdapter> adapters,
            SimulatedPaymentGateway simulated,
            ILogger<PaymentGatewayDispatcher> logger,
            IHostEnvironment environment,
            IConfiguration configuration)
        {
            _unitOfWork = unitOfWork;
            _adapters = adapters;
            _simulated = simulated;
            _logger = logger;
            _allowSimulated = !environment.IsProduction()
                || configuration.GetValue<bool>("Payments:AllowSimulatedGateway");
        }

        public async Task<PaymentLinkResult> CreatePaymentLinkAsync(
            Invoice invoice,
            PaymentAccount account,
            string? preferredMethodKey = null,
            decimal? amount = null,
            CancellationToken cancellationToken = default)
        {
            // The payer's chosen gateway wins; otherwise fall back to the account's provider.
            var explicitlyChosen = !string.IsNullOrWhiteSpace(preferredMethodKey);
            var adapter = ResolveAdapter(preferredMethodKey) ?? ResolveAdapter(account.GatewayProvider);

            if (adapter is null)
            {
                // Unknown/unset provider and no explicit gateway → demo/simulated link so the
                // platform still works before real accounts are wired.
                if (!_allowSimulated)
                {
                    _logger.LogError(
                        "No gateway adapter matches method '{Method}' / provider '{Provider}' for account {Account}; simulated gateway is disabled in Production.",
                        preferredMethodKey, account.GatewayProvider, account.Name);
                    return new PaymentLinkResult { UnavailableReason = SimulatedBlockedReason };
                }
                _logger.LogInformation(
                    "No gateway adapter matches method '{Method}' / provider '{Provider}' for account {Account}; using the simulated gateway.",
                    preferredMethodKey, account.GatewayProvider, account.Name);
                return await _simulated.CreatePaymentLinkAsync(invoice, account, preferredMethodKey, amount, cancellationToken);
            }

            var integration = await _unitOfWork.Repository<Integration>().Query()
                .FirstOrDefaultAsync(i => i.Key == adapter.IntegrationKey, cancellationToken);
            var config = DecodeConfig(integration?.ConfigJson);
            var enabled = integration is { IsEnabled: true };
            var configured = adapter.IsConfigured(config);

            if (enabled && configured)
            {
                return await adapter.CreatePaymentLinkAsync(invoice, account, config, amount, cancellationToken);
            }

            // The payer picked this gateway explicitly → hand back a clear reason instead of
            // silently redirecting to a fake link. Returning (not throwing) keeps this expected,
            // payer-actionable case off the exception path so the UI shows it inline.
            if (explicitlyChosen)
            {
                var reason = !enabled
                    ? $"{adapter.IntegrationKey} payments are turned off. Enable it in Settings → Integrations."
                    : $"{adapter.IntegrationKey} is not fully configured. Add its {adapter.ConfigHint} in Settings → Integrations.";

                _logger.LogInformation(
                    "Payer chose '{Key}' but it is disabled/unconfigured for invoice {Invoice}: {Reason}",
                    adapter.IntegrationKey, invoice.InvoiceNumber, reason);
                return new PaymentLinkResult { UnavailableReason = reason };
            }

            if (!_allowSimulated)
            {
                _logger.LogError(
                    "Integration '{Key}' disabled/unconfigured for invoice {Invoice}; simulated gateway is disabled in Production.",
                    adapter.IntegrationKey, invoice.InvoiceNumber);
                return new PaymentLinkResult { UnavailableReason = SimulatedBlockedReason };
            }

            _logger.LogInformation(
                "Integration '{Key}' disabled/unconfigured; using the simulated gateway for invoice {Invoice}.",
                adapter.IntegrationKey, invoice.InvoiceNumber);
            return await _simulated.CreatePaymentLinkAsync(invoice, account, preferredMethodKey, amount, cancellationToken);
        }

        /// <summary>
        /// In-page checkout (popup, no redirect). Always an explicit payer choice, so a
        /// disabled/unconfigured/unsupporting gateway comes back as an actionable
        /// UnavailableReason — the UI then falls back to the redirect flow or shows why.
        /// </summary>
        public async Task<InlineCheckoutResult> CreateInlineCheckoutAsync(
            Invoice invoice,
            PaymentAccount account,
            string methodKey,
            InlinePayerInfo payer,
            decimal? amount = null,
            CancellationToken cancellationToken = default)
        {
            var adapter = ResolveAdapter(methodKey);
            if (adapter is null)
            {
                return new InlineCheckoutResult
                {
                    UnavailableReason = $"'{methodKey}' does not support in-page checkout.",
                };
            }

            var (live, config) = await ResolveLiveConfigAsync(adapter, cancellationToken);
            if (!live)
            {
                return new InlineCheckoutResult
                {
                    UnavailableReason =
                        $"{adapter.IntegrationKey} is turned off or missing its {adapter.ConfigHint} in Settings → Integrations.",
                };
            }

            var result = await adapter.CreateInlineCheckoutAsync(invoice, account, payer, config, amount, cancellationToken);
            return result ?? new InlineCheckoutResult
            {
                UnavailableReason = $"{adapter.IntegrationKey} does not support in-page checkout.",
            };
        }

        /// <summary>
        /// Signature check for an inline-checkout success. Each adapter claims only its own
        /// order references; an unclaimed reference is treated as NOT verified.
        /// </summary>
        public async Task<bool> VerifyInlineCheckoutAsync(
            string orderReference,
            string gatewayPaymentId,
            string signature,
            CancellationToken cancellationToken = default)
        {
            foreach (var adapter in _adapters)
            {
                var (_, config) = await ResolveLiveConfigAsync(adapter, cancellationToken);
                var verdict = adapter.VerifyInlineCheckoutSignature(orderReference, gatewayPaymentId, signature, config);
                if (verdict.HasValue)
                {
                    return verdict.Value;
                }
            }

            _logger.LogWarning("No gateway adapter claimed inline-checkout reference {Reference}; treating as unverified.", orderReference);
            return false;
        }

        /// <summary>
        /// Disburses through whichever gateway the department account uses. Cash transactions
        /// never reach here — BillingService only calls this for gateway-settled ones, whose
        /// GatewayTransactionId carries the concrete payment id after webhook settlement
        /// ("linkRef|paymentId"); anything else (never settled by a webhook, e.g. a payment
        /// still Pending) has no real payment to refund, so it also falls back to simulated.
        /// </summary>
        public async Task<RefundResult> RefundAsync(
            PaymentTransaction transaction,
            PaymentAccount account,
            decimal amount,
            CancellationToken cancellationToken = default)
        {
            var gatewayPaymentId = ExtractSettledPaymentId(transaction.GatewayTransactionId);

            // QA 2026-12-23: this used to resolve the adapter from account.GatewayProvider only.
            // Most department accounts are "Cash" while the parent pays online through the method
            // they pick (Razorpay/Cashfree), so a refund of a real online payment found no adapter
            // and fell through to the SIMULATED refund — even in Production — and the refund was
            // marked Processed with a fake id while no money went back. The gateway that minted the
            // settled reference is the one that holds the money; the account provider is only the
            // fallback for references no adapter recognises.
            var linkReference = LinkReferencePart(transaction.GatewayTransactionId);
            var owner = linkReference is null ? null : _adapters.FirstOrDefault(a => a.OwnsReference(linkReference));
            var adapter = owner ?? ResolveAdapter(account.GatewayProvider);

            // Same hole, other side: a reference a real gateway minted but that was settled without
            // a concrete payment id (Cashfree's reconcile poll never returns one) is still real
            // money at that gateway — a simulated "refund" would only tell the parent it's coming.
            if (owner is not null && gatewayPaymentId is null && !_allowSimulated)
            {
                throw new iucs.meettomanage.application.Common.Exceptions.DomainValidationException(
                    $"This {owner.IntegrationKey} payment has no gateway payment id on record, so it cannot be refunded automatically. Refund it from the {owner.IntegrationKey} dashboard and record it manually.");
            }

            if (gatewayPaymentId is not null && adapter is null && !_allowSimulated)
            {
                // A settled online payment nobody can route — never pretend it was refunded.
                throw new iucs.meettomanage.application.Common.Exceptions.DomainValidationException(
                    "This online payment's gateway could not be identified, so it cannot be refunded automatically. Refund it from the gateway dashboard and record it manually.");
            }

            if (adapter is null || gatewayPaymentId is null)
            {
                _logger.LogInformation(
                    "No live gateway match (or no settled payment id) for transaction {Transaction}; using the simulated refund.",
                    transaction.Id);
                return await _simulated.RefundAsync(transaction, account, amount, cancellationToken);
            }

            var (live, config) = await ResolveLiveConfigAsync(adapter, cancellationToken);
            if (!live)
            {
                // A real, settled gateway payment can only be refunded by that gateway. Recording a
                // "simulated" refund here would tell the parent their money is on its way when it is not.
                if (!_allowSimulated)
                    throw new iucs.meettomanage.application.Common.Exceptions.DomainValidationException(
                        $"{adapter.IntegrationKey} is turned off or missing credentials, so this online payment cannot be refunded. Re-enable it in Settings → Integrations and retry.");
                _logger.LogInformation(
                    "Integration '{Key}' is disabled or missing credentials; using the simulated refund for transaction {Transaction}.",
                    adapter.IntegrationKey, transaction.Id);
                return await _simulated.RefundAsync(transaction, account, amount, cancellationToken);
            }

            return await adapter.RefundAsync(gatewayPaymentId, amount, transaction.Currency, config, cancellationToken);
        }

        public async Task<GatewayPaymentStatus> GetPaymentStatusAsync(
            string gatewayReference,
            CancellationToken cancellationToken = default)
        {
            // Every adapter's integration row in one query rather than one lookup per adapter.
            // The reconcile sweep calls this once per pending transaction, so the per-adapter
            // query multiplied out across the whole pending book on every cycle.
            var adapterKeys = _adapters.Select(a => a.IntegrationKey).ToList();
            var configJsonByKey = await _unitOfWork.Repository<Integration>().Query()
                .Where(i => adapterKeys.Contains(i.Key))
                .ToDictionaryAsync(i => i.Key, i => i.ConfigJson, cancellationToken);

            // The pending transaction doesn't record which provider minted the reference, so
            // ask each configured adapter; each returns Unknown unless the reference is its own.
            foreach (var adapter in _adapters)
            {
                configJsonByKey.TryGetValue(adapter.IntegrationKey, out var configJson);
                var config = DecodeConfig(configJson);

                var status = await adapter.GetPaymentStatusAsync(gatewayReference, config, cancellationToken);
                if (status.State != GatewayPaymentState.Unknown)
                {
                    return status;
                }
            }

            return new GatewayPaymentStatus { State = GatewayPaymentState.Unknown };
        }

        public async Task<bool> IsMethodConfiguredAsync(string integrationKey, CancellationToken cancellationToken = default)
        {
            // "cash" has no adapter and nothing to configure — always a real option.
            var adapter = ResolveAdapter(integrationKey);
            if (adapter is null)
            {
                return string.Equals(integrationKey, "cash", StringComparison.OrdinalIgnoreCase);
            }

            var (live, _) = await ResolveLiveConfigAsync(adapter, cancellationToken);
            return live;
        }

        /// <summary>GatewayTransactionId becomes "linkRef|paymentId" once a webhook settles it (see BillingService.SettleGatewayTransactionAsync); null before that.</summary>
        private static string? ExtractSettledPaymentId(string? gatewayTransactionId)
        {
            if (string.IsNullOrEmpty(gatewayTransactionId))
            {
                return null;
            }

            var separatorIndex = gatewayTransactionId.IndexOf('|');
            return separatorIndex >= 0 && separatorIndex < gatewayTransactionId.Length - 1
                ? gatewayTransactionId[(separatorIndex + 1)..]
                : null;
        }

        /// <summary>The link/order reference before the "|paymentId" suffix, or the whole value when unsettled.</summary>
        private static string? LinkReferencePart(string? gatewayTransactionId)
        {
            if (string.IsNullOrEmpty(gatewayTransactionId))
            {
                return null;
            }

            var separatorIndex = gatewayTransactionId.IndexOf('|');
            return separatorIndex > 0 ? gatewayTransactionId[..separatorIndex] : gatewayTransactionId;
        }

        private async Task<(bool Live, Dictionary<string, string?> Config)> ResolveLiveConfigAsync(
            IGatewayAdapter adapter, CancellationToken cancellationToken)
        {
            var integration = await _unitOfWork.Repository<Integration>().Query()
                .FirstOrDefaultAsync(i => i.Key == adapter.IntegrationKey, cancellationToken);
            var config = DecodeConfig(integration?.ConfigJson);
            var live = integration is { IsEnabled: true } && adapter.IsConfigured(config);

            return (live, config);
        }

        /// <summary>
        /// The payer's explicit method choice wins; the department account's GatewayProvider
        /// is the fallback for callers that don't carry one (e.g. admin share links, refunds).
        /// </summary>
        private IGatewayAdapter? ResolveAdapter(string? providerKey)
        {
            var provider = (providerKey ?? string.Empty).Trim().ToLowerInvariant();
            if (string.IsNullOrWhiteSpace(provider))
            {
                return null;
            }

            return _adapters.FirstOrDefault(a => provider.Contains(a.IntegrationKey));
        }

        private static Dictionary<string, string?> DecodeConfig(string? configJson) =>
            string.IsNullOrWhiteSpace(configJson)
                ? new Dictionary<string, string?>()
                : JsonSerializer.Deserialize<Dictionary<string, string?>>(configJson) ?? new Dictionary<string, string?>();
    }
}
