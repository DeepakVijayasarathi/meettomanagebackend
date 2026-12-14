using System.Globalization;
using iucs.meettomanage.domain.Entities.Saas;
using iucs.meettomanage.domain.Entities.Tenancy;
using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;

namespace iucs.meettomanage.api.Saas;

/// <summary>
/// Corporate invoice the platform issues to a tenant for its subscription: supplier and recipient blocks,
/// an itemised table, and a full break-up (gross, discount, taxable value, CGST/SGST or IGST, total, amount in words).
/// </summary>
public static class PlatformInvoicePdf
{
    private const string Brand = "#1F4D3A";
    private const string Muted = "#5B6770";
    private const string Band = "#F1F5F3";
    private const string Line = "#D5DDD9";

    static PlatformInvoicePdf() => QuestPDF.Settings.License = LicenseType.Community;

    public static byte[] Render(PlatformInvoice invoice, Tenant tenant, TenantBillingProfile? profile, SaasOptions options)
    {
        var culture = CultureInfo.GetCultureInfo("en-IN");
        string Num(decimal value) => value.ToString("N2", culture);
        string Money(decimal value) => $"{invoice.Currency} {Num(value)}";
        var sellerName = string.IsNullOrWhiteSpace(options.SellerLegalName) ? options.PlatformName : options.SellerLegalName;
        const string title = "INVOICE";
        var taxable = invoice.Subtotal - invoice.DiscountAmount;
        var statusText = invoice.Status == PlatformInvoiceStatus.Paid
            ? $"PAID {invoice.PaidAtUtc:dd MMM yyyy}" : invoice.Status.ToString().ToUpperInvariant();
        var statusColor = invoice.Status switch
        {
            PlatformInvoiceStatus.Paid => "#1E7B4B",
            PlatformInvoiceStatus.Void => Muted,
            _ => "#B45309",
        };

        return Document.Create(container => container.Page(page =>
        {
            page.Size(PageSizes.A4);
            page.Margin(36);
            page.DefaultTextStyle(x => x.FontSize(9.5f).FontColor("#1B2428"));

            page.Header().Column(h =>
            {
                h.Item().Background(Brand).Padding(14).Row(row =>
                {
                    row.RelativeItem().Column(c =>
                    {
                        c.Item().Text(sellerName).FontSize(17).Bold().FontColor(Colors.White);
                        if (!string.IsNullOrWhiteSpace(options.SellerAddress))
                            c.Item().Text(options.SellerAddress).FontColor("#D6E6DD");
                    });
                    row.ConstantItem(170).AlignRight().Column(c =>
                    {
                        c.Item().AlignRight().Text(title).FontSize(16).Bold().FontColor(Colors.White);
                        c.Item().AlignRight().Text(statusText).Bold().FontColor(Colors.White);
                    });
                });
                h.Item().Height(10);
            });

            page.Content().Column(col =>
            {
                col.Spacing(12);

                col.Item().Row(row =>
                {
                    row.RelativeItem().Border(0.75f).BorderColor(Line).Padding(10).Column(c =>
                    {
                        c.Item().Text("BILLED TO").FontSize(8).Bold().FontColor(Muted);
                        c.Item().PaddingTop(2).Text(profile?.LegalName ?? tenant.Name).Bold().FontSize(11);
                        if (!string.IsNullOrWhiteSpace(profile?.Address)) c.Item().Text(profile.Address);
                        if (!string.IsNullOrWhiteSpace(profile?.State)) c.Item().Text(profile.State);
                        if (!string.IsNullOrWhiteSpace(profile?.BillingEmail)) c.Item().Text(profile.BillingEmail).FontColor(Muted);
                    });
                    row.ConstantItem(12);
                    row.RelativeItem().Border(0.75f).BorderColor(Line).Padding(10).Column(c =>
                    {
                        void Meta(string label, string value) => c.Item().Row(r =>
                        {
                            r.ConstantItem(92).Text(label).FontColor(Muted);
                            r.RelativeItem().Text(value).SemiBold();
                        });
                        Meta("Invoice no.", invoice.InvoiceNumber);
                        Meta("Invoice date", invoice.IssuedAtUtc.ToString("dd MMM yyyy", culture));
                        Meta("Due date", invoice.DueAtUtc.ToString("dd MMM yyyy", culture));
                        Meta("Service period", $"{invoice.PeriodStartUtc:dd MMM yyyy} to {invoice.PeriodEndUtc:dd MMM yyyy}");
                        if (!string.IsNullOrWhiteSpace(invoice.PlaceOfSupply)) Meta("Place of supply", invoice.PlaceOfSupply);
                        Meta("Currency", invoice.Currency);
                    });
                });

                col.Item().Table(table =>
                {
                    table.ColumnsDefinition(c =>
                    {
                        c.ConstantColumn(24); c.RelativeColumn(); c.ConstantColumn(48); c.ConstantColumn(34); c.ConstantColumn(78); c.ConstantColumn(84);
                    });
                    static IContainer HeadCell(IContainer x) => x.Background(Brand).PaddingVertical(6).PaddingHorizontal(5);
                    table.Header(h =>
                    {
                        h.Cell().Element(HeadCell).Text("#").Bold().FontColor(Colors.White);
                        h.Cell().Element(HeadCell).Text("Description").Bold().FontColor(Colors.White);
                        h.Cell().Element(HeadCell).Text("SAC").Bold().FontColor(Colors.White);
                        h.Cell().Element(HeadCell).AlignRight().Text("Qty").Bold().FontColor(Colors.White);
                        h.Cell().Element(HeadCell).AlignRight().Text("Rate").Bold().FontColor(Colors.White);
                        h.Cell().Element(HeadCell).AlignRight().Text("Amount").Bold().FontColor(Colors.White);
                    });
                    var index = 0;
                    foreach (var line in invoice.Lines)
                    {
                        index++;
                        IContainer Body(IContainer x) => x.BorderBottom(0.5f).BorderColor(Line).PaddingVertical(6).PaddingHorizontal(5);
                        table.Cell().Element(Body).Text(index.ToString());
                        table.Cell().Element(Body).Text(line.Description);
                        table.Cell().Element(Body).Text(invoice.SacCode ?? "-");
                        table.Cell().Element(Body).AlignRight().Text(line.Quantity.ToString());
                        table.Cell().Element(Body).AlignRight().Text(Num(line.UnitAmount));
                        table.Cell().Element(Body).AlignRight().Text(Num(line.Amount));
                    }
                });

                col.Item().Row(row =>
                {
                    row.RelativeItem().PaddingRight(16).Column(c =>
                    {
                        c.Item().Text("Amount in words").FontSize(8).Bold().FontColor(Muted);
                        c.Item().Text(AmountInWords(invoice.Total, invoice.Currency)).Italic();
                        if (invoice.TaxRatePercent <= 0m)
                            c.Item().PaddingTop(8).Text("GST has not been charged on this invoice.").FontColor(Muted);
                    });
                    row.ConstantItem(250).Border(0.75f).BorderColor(Line).Column(c =>
                    {
                        void Row(string label, string value, bool bold = false, string? background = null, string? color = null)
                            => c.Item().Background(background ?? Colors.White).PaddingVertical(4).PaddingHorizontal(8).Row(r =>
                            {
                                var left = r.RelativeItem().Text(label); var right = r.ConstantItem(100).AlignRight().Text(value);
                                if (bold) { left.Bold(); right.Bold(); }
                                if (color is not null) { left.FontColor(color); right.FontColor(color); }
                            });
                        Row("Subtotal", Money(invoice.Subtotal));
                        if (invoice.DiscountAmount > 0m)
                        {
                            var label = invoice.DiscountType == "Percent" ? $"Discount ({invoice.DiscountPercent:0.##}%)" : "Discount";
                            Row(label, "- " + Money(invoice.DiscountAmount), color: "#1E7B4B");
                            Row("Taxable value", Money(taxable), bold: true);
                        }
                        if (invoice.IgstAmount > 0m)
                            Row($"IGST ({invoice.TaxRatePercent:0.##}%)", Money(invoice.IgstAmount));
                        else if (invoice.CgstAmount > 0m || invoice.SgstAmount > 0m)
                        {
                            var half = invoice.TaxRatePercent / 2m;
                            Row($"CGST ({half:0.##}%)", Money(invoice.CgstAmount));
                            Row($"SGST ({half:0.##}%)", Money(invoice.SgstAmount));
                        }
                        else if (invoice.TaxRatePercent > 0m)
                            Row($"GST ({invoice.TaxRatePercent:0.##}%)", Money(invoice.TaxAmount));
                        else
                            Row("GST", "Not applicable");
                        Row("Total payable", Money(invoice.Total), bold: true, background: Band);
                    });
                });

                if (!string.IsNullOrWhiteSpace(invoice.PaymentUrl) && invoice.Status == PlatformInvoiceStatus.Open)
                    col.Item().Border(0.75f).BorderColor(Line).Padding(10).Column(c =>
                    {
                        c.Item().Text("Pay online").Bold();
                        c.Item().Text(invoice.PaymentUrl).FontColor(Brand);
                    });

                col.Item().Column(c =>
                {
                    c.Item().Text("Terms").FontSize(8).Bold().FontColor(Muted);
                    c.Item().Text($"Payment is due by {invoice.DueAtUtc:dd MMM yyyy}. Your plan changes or renews once this invoice is paid.")
                        .FontColor(Muted);
                });
            });

            page.Footer().BorderTop(0.5f).BorderColor(Line).PaddingTop(6).Row(r =>
            {
                r.RelativeItem().Text(string.IsNullOrWhiteSpace(options.SupportEmail)
                    ? "This is a computer-generated invoice and does not require a signature."
                    : $"Computer-generated invoice, no signature required. Questions: {options.SupportEmail}")
                    .FontSize(8).FontColor(Muted);
                r.ConstantItem(70).AlignRight().Text(t =>
                {
                    t.DefaultTextStyle(x => x.FontSize(8).FontColor(Muted));
                    t.Span("Page "); t.CurrentPageNumber(); t.Span(" of "); t.TotalPages();
                });
            });
        })).GeneratePdf();
    }

    /// <summary>"INR 4,128.82" as "Indian Rupees Four Thousand One Hundred Twenty Eight and Eighty Two Paise Only".</summary>
    internal static string AmountInWords(decimal amount, string currency)
    {
        var rounded = Math.Round(Math.Max(0m, amount), 2, MidpointRounding.AwayFromZero);
        var whole = (long)Math.Floor(rounded);
        var minor = (int)Math.Round((rounded - whole) * 100m);
        var (major, sub) = currency.ToUpperInvariant() switch
        {
            "INR" => ("Indian Rupees", "Paise"),
            "USD" => ("US Dollars", "Cents"),
            _ => (currency.ToUpperInvariant(), "Cents"),
        };
        var text = $"{major} {IndianWords(whole)}";
        if (minor > 0) text += $" and {IndianWords(minor)} {sub}";
        return text + " Only";
    }

    private static readonly string[] Ones =
    [
        "Zero", "One", "Two", "Three", "Four", "Five", "Six", "Seven", "Eight", "Nine", "Ten", "Eleven", "Twelve",
        "Thirteen", "Fourteen", "Fifteen", "Sixteen", "Seventeen", "Eighteen", "Nineteen",
    ];
    private static readonly string[] Tens = ["", "", "Twenty", "Thirty", "Forty", "Fifty", "Sixty", "Seventy", "Eighty", "Ninety"];

    private static string IndianWords(long n)
    {
        if (n < 20) return Ones[n];
        if (n < 100) return Tens[n / 10] + (n % 10 > 0 ? " " + Ones[n % 10] : "");
        if (n < 1_000) return Ones[n / 100] + " Hundred" + (n % 100 > 0 ? " " + IndianWords(n % 100) : "");
        if (n < 100_000) return IndianWords(n / 1_000) + " Thousand" + (n % 1_000 > 0 ? " " + IndianWords(n % 1_000) : "");
        if (n < 10_000_000) return IndianWords(n / 100_000) + " Lakh" + (n % 100_000 > 0 ? " " + IndianWords(n % 100_000) : "");
        return IndianWords(n / 10_000_000) + " Crore" + (n % 10_000_000 > 0 ? " " + IndianWords(n % 10_000_000) : "");
    }
}
