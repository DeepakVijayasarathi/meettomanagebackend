using System.Security.Cryptography;
using System.Text;
using iucs.meettomanage.api.Controllers;
using iucs.meettomanage.api.Services;
using iucs.meettomanage.api.Services.Payments;
using iucs.meettomanage.application.Common.Exceptions;
using iucs.meettomanage.application.Common.Interfaces;
using iucs.meettomanage.application.Dto.Billing;
using iucs.meettomanage.application.Services;
using iucs.meettomanage.domain.Common;
using iucs.meettomanage.domain.Entities.Academics;
using iucs.meettomanage.domain.Entities.Billing;
using iucs.meettomanage.domain.Entities.Integrations;
using iucs.meettomanage.domain.Entities.Users;
using iucs.meettomanage.domain.Enums;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace iucs.meettomanage.tests;

/// <summary>QA run 2026-12-23 (agent-03, fees/payments): regressions for the issues in QA_RUN_2026-12-12/agent-03-fees.md.</summary>
public sealed class FeesQaTests : IDisposable
{
    private readonly TestDatabase _db = new();
    private readonly FakeBulkFileReader _bulk = new();

    public void Dispose() => _db.Dispose();

    private BillingService CreateBilling(IPaymentGateway? gateway = null)
    {
        var audit = new AuditLogService(_db.UnitOfWork, _db.CurrentUser);
        var templates = new EmailTemplateService(_db.UnitOfWork, audit, new MemoryCache(new MemoryCacheOptions()));
        var notifications = new NotificationService(_db.UnitOfWork, new FakeEmailSender(), templates, new FakePushSender(), NullLogger<NotificationService>.Instance);
        return new BillingService(_db.UnitOfWork, audit, gateway ?? new FakePaymentGateway(), notifications, _db.CurrentUser, _bulk, new FakeInvoicePdfGenerator());
    }

    private async Task<(BillingService Billing, Invoice Invoice)> SeedInvoiceAsync(decimal amount, int dueInDays = 7)
    {
        var parentUser = await _db.SeedUserAsync($"qa-test-fees-{Guid.NewGuid():N}@example.com", "x", UserRole.Parent);
        var parentProfile = new ParentProfile { UserId = parentUser.Id };
        _db.Context.AddRange(parentProfile,
            new PaymentAccount { Name = "QA-TEST", DepartmentId = WellKnownDepartments.Phonics, GatewayProvider = "Cash", GatewayAccountRef = "qa" });
        await _db.Context.SaveChangesAsync();

        var billing = CreateBilling();
        var dto = await billing.CreateInvoiceAsync(new CreateInvoiceRequest
        {
            ParentProfileId = parentProfile.Id, DepartmentId = WellKnownDepartments.Phonics, Amount = amount,
            DueDate = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(dueInDays)),
        });
        return (billing, await _db.Context.Invoices.AsNoTracking().FirstAsync(i => i.Id == dto.Id));
    }

    // ---- FEE-01: stale cash-intent close was rolled back ----

    [Fact]
    public async Task ConfirmCashIntent_OnAlreadyPaidInvoice_ActuallyClosesTheIntent()
    {
        var (billing, invoice) = await SeedInvoiceAsync(500);
        // Older data: invoice settled elsewhere while a cash intent still sits Pending.
        var tracked = await _db.Context.Invoices.FirstAsync(i => i.Id == invoice.Id);
        tracked.AmountPaid = 500;
        tracked.Status = InvoiceStatus.Paid;
        var intent = new PaymentTransaction
        {
            InvoiceId = invoice.Id, PaymentAccountId = invoice.PaymentAccountId, Amount = 500, Currency = invoice.Currency,
            Status = TransactionStatus.Pending, GatewayTransactionId = $"CASH-{Guid.NewGuid():N}", Method = PaymentMethod.Cash,
        };
        _db.Context.PaymentTransactions.Add(intent);
        await _db.Context.SaveChangesAsync();

        var ex = await Assert.ThrowsAsync<DomainValidationException>(() =>
            billing.ConfirmCashIntentAsync(intent.Id, new ConfirmCashIntentRequest()));
        Assert.Contains("closed", ex.Message);

        var (verify, _) = _db.CreateConcurrentSession();
        var row = await verify.PaymentTransactions.FirstAsync(t => t.Id == intent.Id);
        Assert.Equal(TransactionStatus.Failed, row.Status); // was left Pending (rolled back) before the fix
        Assert.Empty(await CreateBilling().ListPendingCashIntentsAsync());
        verify.Dispose();
    }

    // ---- FEE-03: sub-paisa amounts ----

    [Fact]
    public async Task RecordPayment_WithThreeDecimals_IsRoundedAndSettlesTheInvoice()
    {
        var (billing, invoice) = await SeedInvoiceAsync(100.01m);

        var result = await billing.RecordPaymentAsync(invoice.Id, new RecordPaymentRequest { Amount = 100.005m, Method = PaymentMethod.Upi });

        Assert.Equal(InvoiceStatus.Paid, result.Status);
        Assert.Equal(100.01m, result.AmountPaid);
    }

    [Fact]
    public async Task CreateInvoice_RoundsAmountToTwoDecimals()
    {
        var (_, invoice) = await SeedInvoiceAsync(999.999m);
        Assert.Equal(1000.00m, invoice.Amount);
    }

    // ---- FEE-04: partial payment on an overdue invoice ----

    [Fact]
    public async Task PartialPayment_OnOverdueInvoice_KeepsItOverdue_SoSuspensionIsNotLiftedEarly()
    {
        var (billing, invoice) = await SeedInvoiceAsync(1000, dueInDays: -10);
        var tracked = await _db.Context.Invoices.FirstAsync(i => i.Id == invoice.Id);
        tracked.Status = InvoiceStatus.Overdue;
        await _db.Context.SaveChangesAsync();

        var result = await billing.RecordPaymentAsync(invoice.Id, new RecordPaymentRequest { Amount = 400, Method = PaymentMethod.Upi });

        Assert.Equal(InvoiceStatus.Overdue, result.Status);
        Assert.Equal(400m, result.AmountPaid);
    }

    [Fact]
    public async Task PartialPayment_OnPendingInvoice_StillBecomesPartiallyPaid()
    {
        var (billing, invoice) = await SeedInvoiceAsync(1000);
        var result = await billing.RecordPaymentAsync(invoice.Id, new RecordPaymentRequest { Amount = 400, Method = PaymentMethod.Upi });
        Assert.Equal(InvoiceStatus.PartiallyPaid, result.Status);
    }

    // ---- FEE-05: duplicate plan names ----

    private static SavePackagePlanRequest Plan(string name, decimal price = 1000) => new()
    {
        Name = name, BillingType = BillingType.Subscription, BillingCycle = BillingCycle.Monthly, Price = price, IsActive = true,
    };

    [Fact]
    public async Task CreatePlan_DuplicateName_SameCourse_IsRejected_CaseAndSpaceInsensitive()
    {
        var billing = CreateBilling();
        var first = await billing.CreatePlanAsync(Plan("QA-TEST Monthly"));

        await Assert.ThrowsAsync<ConflictException>(() => billing.CreatePlanAsync(Plan("  qa-test MONTHLY ")));

        // Editing a plan without renaming it is not a duplicate of itself.
        var updated = await billing.UpdatePlanAsync(first.Id, Plan("QA-TEST Monthly", 1200));
        Assert.Equal(1200m, updated.Price);

        // Renaming another plan onto an existing name is.
        var second = await billing.CreatePlanAsync(Plan("QA-TEST Quarterly"));
        await Assert.ThrowsAsync<ConflictException>(() => billing.UpdatePlanAsync(second.Id, Plan("QA-TEST Monthly")));
    }

    [Fact]
    public async Task BulkImportPlans_RejectsNegativePrice_ZeroSessions_AndDuplicateRows()
    {
        _bulk.Rows =
        [
            new() { ["Name"] = "QA-TEST Neg", ["BillingType"] = "OneTime", ["BillingCycle"] = "OneTime", ["Price"] = "-500" },
            new() { ["Name"] = "QA-TEST Zero", ["BillingType"] = "SessionBased", ["BillingCycle"] = "OneTime", ["Price"] = "100", ["SessionsIncluded"] = "0" },
            new() { ["Name"] = "QA-TEST Ok", ["BillingType"] = "OneTime", ["BillingCycle"] = "OneTime", ["Price"] = "100.50" },
            new() { ["Name"] = "QA-TEST Ok", ["BillingType"] = "OneTime", ["BillingCycle"] = "OneTime", ["Price"] = "100.50" },
        ];

        var result = await CreateBilling().BulkImportPlansAsync(Stream.Null, "plans.csv");

        Assert.Equal(1, result.SucceededCount);
        Assert.Equal(3, result.FailedCount);
        Assert.Single(await _db.Context.PackagePlans.AsNoTracking().ToListAsync());
    }

    // ---- FEE-02: refunds routed to the gateway that took the money ----

    private sealed class RecordingAdapter(string key, string prefix) : IGatewayAdapter
    {
        public List<string> Refunded { get; } = [];
        public string IntegrationKey => key;
        public string ConfigHint => "k";
        public bool IsConfigured(IReadOnlyDictionary<string, string?> config) => true;
        public bool OwnsReference(string gatewayReference) => gatewayReference.StartsWith(prefix, StringComparison.Ordinal);

        public Task<PaymentLinkResult> CreatePaymentLinkAsync(Invoice invoice, PaymentAccount account, IReadOnlyDictionary<string, string?> config, decimal? amount, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<RefundResult> RefundAsync(string gatewayPaymentId, decimal amount, string currency, IReadOnlyDictionary<string, string?> config, CancellationToken cancellationToken)
        {
            Refunded.Add(gatewayPaymentId);
            return Task.FromResult(new RefundResult { GatewayRefundId = $"rfnd_{gatewayPaymentId}" });
        }

        public Task<GatewayPaymentStatus> GetPaymentStatusAsync(string gatewayReference, IReadOnlyDictionary<string, string?> config, CancellationToken cancellationToken) =>
            Task.FromResult(new GatewayPaymentStatus { State = GatewayPaymentState.Unknown });
    }

    private sealed class ProductionEnv : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = Environments.Production;
        public string ApplicationName { get; set; } = "qa";
        public string ContentRootPath { get; set; } = ".";
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }

    private PaymentGatewayDispatcher CreateDispatcher(params IGatewayAdapter[] adapters)
    {
        var config = new ConfigurationBuilder().Build();
        return new PaymentGatewayDispatcher(
            _db.UnitOfWork, adapters, new SimulatedPaymentGateway(config, NullLogger<SimulatedPaymentGateway>.Instance),
            NullLogger<PaymentGatewayDispatcher>.Instance, new ProductionEnv(), config);
    }

    private async Task SeedIntegrationAsync(string key, string configJson = "{\"k\":\"v\"}")
    {
        _db.Context.Integrations.Add(new Integration
        {
            Key = key, Name = key, Category = IntegrationCategory.PaymentGateway, IsEnabled = true, ConfigJson = configJson,
        });
        await _db.Context.SaveChangesAsync();
    }

    [Fact]
    public async Task Refund_OfOnlinePayment_OnCashDepartmentAccount_GoesToTheGatewayThatTookIt()
    {
        await SeedIntegrationAsync("razorpay");
        var razorpay = new RecordingAdapter("razorpay", "plink_");
        var dispatcher = CreateDispatcher(razorpay, new RecordingAdapter("cashfree", "RN-"));
        var account = new PaymentAccount { Name = "QA-TEST", GatewayProvider = "Cash", GatewayAccountRef = "qa" };
        var txn = new PaymentTransaction { Id = Guid.NewGuid(), GatewayTransactionId = "plink_QA1|pay_QA1", Currency = "INR", Amount = 100 };

        var result = await dispatcher.RefundAsync(txn, account, 100);

        Assert.Equal(["pay_QA1"], razorpay.Refunded); // before the fix: simulated "SIM-REFUND-…", no money back
        Assert.Equal("rfnd_pay_QA1", result.GatewayRefundId);
    }

    [Fact]
    public async Task Refund_OfSettledPaymentWithNoKnownGateway_InProduction_IsRefusedNotSimulated()
    {
        var dispatcher = CreateDispatcher(new RecordingAdapter("razorpay", "plink_"));
        var account = new PaymentAccount { Name = "QA-TEST", GatewayProvider = "Cash", GatewayAccountRef = "qa" };
        var txn = new PaymentTransaction { Id = Guid.NewGuid(), GatewayTransactionId = "XYZ-1|pay_1", Currency = "INR", Amount = 100 };

        await Assert.ThrowsAsync<DomainValidationException>(() => dispatcher.RefundAsync(txn, account, 100));
    }

    [Fact]
    public async Task Refund_OfGatewayReferenceWithoutPaymentId_InProduction_IsRefusedNotSimulated()
    {
        var cashfree = new RecordingAdapter("cashfree", "RN-");
        var dispatcher = CreateDispatcher(cashfree);
        var account = new PaymentAccount { Name = "QA-TEST", GatewayProvider = "Cash", GatewayAccountRef = "qa" };
        // Cashfree settled by the reconcile poll: no "|paymentId" suffix is ever recorded.
        var txn = new PaymentTransaction { Id = Guid.NewGuid(), GatewayTransactionId = "RN-qatest", Currency = "INR", Amount = 100 };

        await Assert.ThrowsAsync<DomainValidationException>(() => dispatcher.RefundAsync(txn, account, 100));
        Assert.Empty(cashfree.Refunded);
    }

    [Fact]
    public async Task Refund_OfManualNonCashPayment_StillRecordsWithoutAGateway()
    {
        // Admin-recorded bank transfer / cheque: no gateway reference at all — handed back offline.
        var dispatcher = CreateDispatcher(new RecordingAdapter("razorpay", "plink_"));
        var account = new PaymentAccount { Name = "QA-TEST", GatewayProvider = "Cash", GatewayAccountRef = "qa" };
        var txn = new PaymentTransaction { Id = Guid.NewGuid(), GatewayTransactionId = null, Currency = "INR", Amount = 100 };

        var result = await dispatcher.RefundAsync(txn, account, 100);
        Assert.StartsWith("SIM-REFUND-", result.GatewayRefundId);
    }

    // ---- Webhook: signature + replay idempotency ----

    private static string HexHmac(string secret, string body) =>
        Convert.ToHexString(HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), Encoding.UTF8.GetBytes(body))).ToLowerInvariant();

    private PaymentsWebhookController CreateWebhook(string body, string? signature)
    {
        var controller = new PaymentsWebhookController(CreateBilling(), _db.UnitOfWork, NullLogger<PaymentsWebhookController>.Instance);
        var http = new DefaultHttpContext();
        http.Request.Body = new MemoryStream(Encoding.UTF8.GetBytes(body));
        if (signature is not null) http.Request.Headers["X-Razorpay-Signature"] = signature;
        controller.ControllerContext = new ControllerContext { HttpContext = http };
        return controller;
    }

    [Fact]
    public async Task RazorpayWebhook_RejectsBadSignature_AndReplayCreditsOnlyOnce()
    {
        const string secret = "qa-test-secret";
        await SeedIntegrationAsync("razorpay", $"{{\"webhookSecret\":\"{secret}\"}}");
        var (_, invoice) = await SeedInvoiceAsync(750);
        _db.Context.PaymentTransactions.Add(new PaymentTransaction
        {
            InvoiceId = invoice.Id, PaymentAccountId = invoice.PaymentAccountId, Amount = 750, Currency = invoice.Currency,
            Status = TransactionStatus.Pending, GatewayTransactionId = "plink_QATEST1",
        });
        await _db.Context.SaveChangesAsync();

        var body = "{\"event\":\"payment_link.paid\",\"payload\":{\"payment_link\":{\"entity\":{\"id\":\"plink_QATEST1\"}},\"payment\":{\"entity\":{\"id\":\"pay_QATEST1\"}}}}";

        Assert.IsType<UnauthorizedResult>(await CreateWebhook(body, "00ff").Razorpay(CancellationToken.None));
        Assert.IsType<UnauthorizedResult>(await CreateWebhook(body, null).Razorpay(CancellationToken.None));
        Assert.IsType<UnauthorizedResult>(await CreateWebhook(body.Replace("750", "1"), HexHmac("wrong", body)).Razorpay(CancellationToken.None));

        var signature = HexHmac(secret, body);
        Assert.IsType<OkResult>(await CreateWebhook(body, signature).Razorpay(CancellationToken.None));
        Assert.IsType<OkResult>(await CreateWebhook(body, signature).Razorpay(CancellationToken.None)); // replay

        var (verify, _) = _db.CreateConcurrentSession();
        var settled = await verify.Invoices.FirstAsync(i => i.Id == invoice.Id);
        Assert.Equal(InvoiceStatus.Paid, settled.Status);
        Assert.Equal(750m, settled.AmountPaid);
        Assert.Single(await verify.PaymentTransactions.Where(t => t.InvoiceId == invoice.Id && t.Status == TransactionStatus.Success).ToListAsync());
        verify.Dispose();
    }
}
