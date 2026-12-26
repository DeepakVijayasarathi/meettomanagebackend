using iucs.meettomanage.domain.Entities.Users;
using iucs.meettomanage.application.Common.Exceptions;
using iucs.meettomanage.application.Dto.Operations;
using iucs.meettomanage.domain.Entities.Academics;
using iucs.meettomanage.domain.Entities.Billing;
using iucs.meettomanage.domain.Entities.Communication;
using iucs.meettomanage.domain.Entities.Marketing;
using iucs.meettomanage.domain.Entities.Payouts;
using iucs.meettomanage.domain.Enums;
using iucs.meettomanage.domain.Repository;
using Microsoft.EntityFrameworkCore;

namespace iucs.meettomanage.application.Services;

public interface IGrowthOperationsService
{
    Task<IReadOnlyList<ReferralProgram>> ListReferralProgramsAsync(CancellationToken ct);
    Task<ReferralProgram> SaveReferralProgramAsync(Guid? id, SaveReferralProgramRequest request, CancellationToken ct);
    Task<Referral> CreateReferralAsync(CreateReferralRequest request, CancellationToken ct);
    Task<IReadOnlyList<Referral>> ListReferralsAsync(CancellationToken ct);
    Task<Referral> ReviewReferralAsync(Guid id, ReviewReferralRequest request, CancellationToken ct);
    Task<ReferralPayout> CreateReferralPayoutAsync(CreateReferralPayoutRequest request, CancellationToken ct);
    Task<IReadOnlyList<ReferralLedgerEntry>> ListReferralLedgerAsync(Guid? parentId, CancellationToken ct);
    Task<TeacherCompensationRule> SaveCompensationRuleAsync(Guid? id, SaveCompensationRuleRequest request, CancellationToken ct);
    Task<IReadOnlyList<TeacherCompensationRule>> ListCompensationRulesAsync(CancellationToken ct);
    Task<InstallmentPlan> CreateInstallmentPlanAsync(CreateInstallmentPlanRequest request, CancellationToken ct);
    Task<IReadOnlyList<InstallmentPlan>> ListInstallmentPlansAsync(CancellationToken ct);
    Task<InstallmentPlan> AllocatePaymentAsync(Guid planId, AllocatePaymentRequest request, CancellationToken ct);
    Task<CurrencySettlement> SaveSettlementAsync(Guid? id, SaveSettlementRequest request, CancellationToken ct);
    Task<IReadOnlyList<CurrencySettlement>> ListSettlementsAsync(CancellationToken ct);
    Task<CurriculumItem> SaveCurriculumItemAsync(Guid? id, SaveCurriculumItemRequest request, CancellationToken ct);
    Task<IReadOnlyList<CurriculumItem>> ListCurriculumAsync(Guid courseId, CancellationToken ct);
    Task<StudentCurriculumProgress> SaveProgressAsync(SaveStudentProgressRequest request, Guid assessorUserId, CancellationToken ct);
    Task<IReadOnlyList<StudentCurriculumProgress>> ListProgressAsync(Guid childId, CancellationToken ct);
    Task<AdmissionCampaign> SaveCampaignAsync(Guid? id, SaveAdmissionCampaignRequest request, CancellationToken ct);
    Task<IReadOnlyList<AdmissionCampaign>> ListCampaignsAsync(CancellationToken ct);
    Task<int> QueueCampaignRecipientsAsync(Guid campaignId, CancellationToken ct);
}

public class GrowthOperationsService(IUnitOfWork uow) : IGrowthOperationsService
{
    static string Currency(string value) => value.Trim().ToUpperInvariant() is { Length: 3 } c ? c : throw new DomainValidationException("Use a 3-letter ISO currency code.");

    public async Task<IReadOnlyList<ReferralProgram>> ListReferralProgramsAsync(CancellationToken ct) => await uow.Repository<ReferralProgram>().Query().OrderBy(x => x.Name).ToListAsync(ct);
    public async Task<ReferralProgram> SaveReferralProgramAsync(Guid? id, SaveReferralProgramRequest r, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(r.Name) || r.CashbackAmount < 0 || r.CashbackPercent is < 0 or > 100 || r.CoolingOffDays < 0) throw new DomainValidationException("Enter a valid referral program.");
        var e = id is null ? new ReferralProgram() : await uow.Repository<ReferralProgram>().GetByIdAsync(id.Value, ct) ?? throw new NotFoundException(nameof(ReferralProgram), id.Value);
        e.Name = r.Name.Trim(); e.Currency = Currency(r.Currency); e.CashbackAmount = r.CashbackAmount; e.CashbackPercent = r.CashbackPercent; e.MinimumQualifyingPayment = r.MinimumQualifyingPayment; e.CoolingOffDays = r.CoolingOffDays; e.IsActive = r.IsActive;
        if (id is null) await uow.Repository<ReferralProgram>().AddAsync(e, ct); await uow.SaveChangesAsync(ct); return e;
    }
    public async Task<Referral> CreateReferralAsync(CreateReferralRequest r, CancellationToken ct)
    {
        if (!await uow.Repository<ReferralProgram>().ExistsAsync(x => x.Id == r.ReferralProgramId && x.IsActive, ct)) throw new DomainValidationException("Referral program is not active.");
        if (!await uow.Repository<iucs.meettomanage.domain.Entities.Users.ParentProfile>().ExistsAsync(x => x.Id == r.ReferrerParentProfileId, ct)) throw new NotFoundException(nameof(r.ReferrerParentProfileId), r.ReferrerParentProfileId);
        var e = new Referral { ReferralProgramId = r.ReferralProgramId, ReferrerParentProfileId = r.ReferrerParentProfileId, ReferredParentProfileId = r.ReferredParentProfileId, Source = r.Source?.Trim(), Code = $"REF-{Guid.NewGuid():N}"[..12].ToUpperInvariant() };
        await uow.Repository<Referral>().AddAsync(e, ct); await uow.SaveChangesAsync(ct); return e;
    }
    public async Task<IReadOnlyList<Referral>> ListReferralsAsync(CancellationToken ct) => await uow.Repository<Referral>().Query().Include(x => x.ReferralProgram).OrderByDescending(x => x.CreatedAtUtc).ToListAsync(ct);
    public async Task<Referral> ReviewReferralAsync(Guid id, ReviewReferralRequest r, CancellationToken ct)
    {
        var e = await uow.Repository<Referral>().TrackedQuery().Include(x => x.ReferralProgram).FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw new NotFoundException(nameof(Referral), id);
        if (r.Status is not (ReferralStatus.Approved or ReferralStatus.Rejected or ReferralStatus.Cancelled or ReferralStatus.Qualified)) throw new DomainValidationException("Invalid review status.");
        e.Status = r.Status; e.ReviewNote = r.Note?.Trim(); if (r.Status == ReferralStatus.Qualified) e.QualifiedAtUtc = DateTime.UtcNow;
        if (r.Status == ReferralStatus.Approved)
        {
            e.ApprovedAtUtc = DateTime.UtcNow;
            if (!await uow.Repository<ReferralLedgerEntry>().ExistsAsync(x => x.ReferralId == id && x.Type == ReferralLedgerEntryType.CashbackEarned, ct))
            {
                var amount = e.ReferralProgram.CashbackAmount;
                await uow.Repository<ReferralLedgerEntry>().AddAsync(new() { ReferralId = id, ParentProfileId = e.ReferrerParentProfileId, Type = ReferralLedgerEntryType.CashbackEarned, Amount = amount, Currency = e.ReferralProgram.Currency, Description = $"Cashback for referral {e.Code}" }, ct);
            }
        }
        await uow.SaveChangesAsync(ct); return e;
    }
    public async Task<ReferralPayout> CreateReferralPayoutAsync(CreateReferralPayoutRequest r, CancellationToken ct)
    {
        var available = await uow.Repository<ReferralLedgerEntry>().Query().Where(x => x.ParentProfileId == r.ParentProfileId && x.Currency == Currency(r.Currency)).SumAsync(x => x.Amount, ct);
        if (r.Amount <= 0 || r.Amount > available) throw new DomainValidationException("Payout exceeds the available referral balance.");
        var payout = new ReferralPayout { ParentProfileId = r.ParentProfileId, Amount = r.Amount, Currency = Currency(r.Currency), PaymentReference = r.PaymentReference?.Trim(), Status = string.IsNullOrWhiteSpace(r.PaymentReference) ? ReferralPayoutStatus.Approved : ReferralPayoutStatus.Paid, PaidAtUtc = string.IsNullOrWhiteSpace(r.PaymentReference) ? null : DateTime.UtcNow };
        await uow.Repository<ReferralPayout>().AddAsync(payout, ct);
        var referralId = await uow.Repository<ReferralLedgerEntry>().Query().Where(x => x.ParentProfileId == r.ParentProfileId && x.Currency == payout.Currency).Select(x => x.ReferralId).FirstOrDefaultAsync(ct);
        await uow.Repository<ReferralLedgerEntry>().AddAsync(new() { ReferralId = referralId, ParentProfileId = r.ParentProfileId, ReferralPayout = payout, Type = ReferralLedgerEntryType.Payout, Amount = -r.Amount, Currency = payout.Currency, Description = "Referral cashback payout" }, ct);
        await uow.SaveChangesAsync(ct); return payout;
    }
    public async Task<IReadOnlyList<ReferralLedgerEntry>> ListReferralLedgerAsync(Guid? parentId, CancellationToken ct) => await uow.Repository<ReferralLedgerEntry>().Query().Where(x => parentId == null || x.ParentProfileId == parentId).OrderByDescending(x => x.OccurredAtUtc).ToListAsync(ct);

    public async Task<TeacherCompensationRule> SaveCompensationRuleAsync(Guid? id, SaveCompensationRuleRequest r, CancellationToken ct)
    {
        if (r.Rate < 0 || r.EffectiveTo < r.EffectiveFrom) throw new DomainValidationException("Enter a valid rate and effective period.");
        var e = id is null ? new TeacherCompensationRule() : await uow.Repository<TeacherCompensationRule>().GetByIdAsync(id.Value, ct) ?? throw new NotFoundException(nameof(TeacherCompensationRule), id.Value);
        e.TeacherProfileId=r.TeacherProfileId; e.CourseId=r.CourseId; e.Formula=r.Formula; e.Rate=r.Rate; e.Currency=Currency(r.Currency); e.EffectiveFrom=r.EffectiveFrom; e.EffectiveTo=r.EffectiveTo; e.CountOnlyPresentStudents=r.CountOnlyPresentStudents; e.IsActive=r.IsActive;
        if(id is null) await uow.Repository<TeacherCompensationRule>().AddAsync(e,ct); await uow.SaveChangesAsync(ct); return e;
    }
    public async Task<IReadOnlyList<TeacherCompensationRule>> ListCompensationRulesAsync(CancellationToken ct) => await uow.Repository<TeacherCompensationRule>().Query().Include(x=>x.TeacherProfile).Include(x=>x.Course).OrderByDescending(x=>x.EffectiveFrom).ToListAsync(ct);

    public async Task<InstallmentPlan> CreateInstallmentPlanAsync(CreateInstallmentPlanRequest r, CancellationToken ct)
    {
        var invoice = await uow.Repository<Invoice>().GetByIdAsync(r.InvoiceId, ct) ?? throw new NotFoundException(nameof(Invoice), r.InvoiceId);
        if (await uow.Repository<InstallmentPlan>().ExistsAsync(x=>x.InvoiceId==r.InvoiceId,ct)) throw new DomainValidationException("This invoice already has an installment plan.");
        if (r.Installments.Count == 0 || r.Installments.Any(x=>x.Amount<=0) || r.Installments.Sum(x=>x.Amount)!=invoice.Amount) throw new DomainValidationException("Installments must be positive and total the invoice amount.");
        var plan=new InstallmentPlan{InvoiceId=r.InvoiceId,Notes=r.Notes?.Trim(),Status=InstallmentPlanStatus.Active,ActivatedAtUtc=DateTime.UtcNow};
        var seq=1; foreach(var x in r.Installments.OrderBy(x=>x.DueDate)) plan.Schedules.Add(new(){Sequence=seq++,DueDate=x.DueDate,Amount=x.Amount});
        await uow.Repository<InstallmentPlan>().AddAsync(plan,ct); await uow.SaveChangesAsync(ct); return await LoadPlan(plan.Id,ct);
    }
    Task<InstallmentPlan> LoadPlan(Guid id,CancellationToken ct)=>uow.Repository<InstallmentPlan>().Query().Include(x=>x.Invoice).Include(x=>x.Schedules).FirstOrDefaultAsync(x=>x.Id==id,ct).ContinueWith(t=>t.Result??throw new NotFoundException(nameof(InstallmentPlan),id),ct);
    public async Task<IReadOnlyList<InstallmentPlan>> ListInstallmentPlansAsync(CancellationToken ct)=>await uow.Repository<InstallmentPlan>().Query().Include(x=>x.Invoice).Include(x=>x.Schedules).OrderByDescending(x=>x.CreatedAtUtc).ToListAsync(ct);
    public async Task<InstallmentPlan> AllocatePaymentAsync(Guid planId, AllocatePaymentRequest r, CancellationToken ct)
    {
        var plan=await uow.Repository<InstallmentPlan>().TrackedQuery().Include(x=>x.Schedules).FirstOrDefaultAsync(x=>x.Id==planId,ct)??throw new NotFoundException(nameof(InstallmentPlan),planId);
        var tx=await uow.Repository<PaymentTransaction>().GetByIdAsync(r.PaymentTransactionId,ct)??throw new NotFoundException(nameof(PaymentTransaction),r.PaymentTransactionId);
        if(tx.InvoiceId!=plan.InvoiceId||tx.Status!=TransactionStatus.Success) throw new DomainValidationException("Only a successful payment for this invoice can be allocated.");
        var already=await uow.Repository<PaymentAllocation>().Query().Where(x=>x.PaymentTransactionId==tx.Id).SumAsync(x=>x.Amount,ct); var remaining=tx.Amount-already;
        foreach(var s in plan.Schedules.OrderBy(x=>x.DueDate).ThenBy(x=>x.Sequence).Where(x=>x.AmountPaid<x.Amount)) { var amount=Math.Min(remaining,s.Amount-s.AmountPaid); if(amount<=0) break; s.AmountPaid+=amount; remaining-=amount; s.Status=s.AmountPaid==s.Amount?InstallmentStatus.Paid:InstallmentStatus.PartiallyPaid; if(s.Status==InstallmentStatus.Paid)s.PaidAtUtc=tx.PaidAtUtc??DateTime.UtcNow; await uow.Repository<PaymentAllocation>().AddAsync(new(){PaymentTransactionId=tx.Id,InstallmentScheduleId=s.Id,Amount=amount},ct); }
        if(plan.Schedules.All(x=>x.Status==InstallmentStatus.Paid)) plan.Status=InstallmentPlanStatus.Completed; await uow.SaveChangesAsync(ct); return await LoadPlan(planId,ct);
    }
    public async Task<CurrencySettlement> SaveSettlementAsync(Guid? id, SaveSettlementRequest r,CancellationToken ct){if(r.ChargedAmount<=0||r.SettlementAmount<0||r.ExchangeRate<=0)throw new DomainValidationException("Enter valid settlement amounts and exchange rate.");var e=id is null?new CurrencySettlement():await uow.Repository<CurrencySettlement>().GetByIdAsync(id.Value,ct)??throw new NotFoundException(nameof(CurrencySettlement),id.Value);e.PaymentTransactionId=r.PaymentTransactionId;e.ChargedCurrency=Currency(r.ChargedCurrency);e.ChargedAmount=r.ChargedAmount;e.SettlementCurrency=Currency(r.SettlementCurrency);e.SettlementAmount=r.SettlementAmount;e.ExchangeRate=r.ExchangeRate;e.GatewayFee=r.GatewayFee;e.TaxAmount=r.TaxAmount;e.NetSettlementAmount=r.SettlementAmount-r.GatewayFee-r.TaxAmount;e.GatewaySettlementId=r.GatewaySettlementId?.Trim();e.SettledAtUtc=r.SettledAtUtc;e.Status=r.SettledAtUtc is null?SettlementStatus.Pending:SettlementStatus.Settled;if(id is null)await uow.Repository<CurrencySettlement>().AddAsync(e,ct);await uow.SaveChangesAsync(ct);return e;}
    public async Task<IReadOnlyList<CurrencySettlement>> ListSettlementsAsync(CancellationToken ct)=>await uow.Repository<CurrencySettlement>().Query().Include(x=>x.PaymentTransaction).OrderByDescending(x=>x.CreatedAtUtc).ToListAsync(ct);

    public async Task<CurriculumItem> SaveCurriculumItemAsync(Guid? id,SaveCurriculumItemRequest r,CancellationToken ct){if(string.IsNullOrWhiteSpace(r.Title)||r.Sequence<1||r.PassMarkPercent is <0 or >100)throw new DomainValidationException("Enter a valid curriculum item.");var e=id is null?new CurriculumItem():await uow.Repository<CurriculumItem>().GetByIdAsync(id.Value,ct)??throw new NotFoundException(nameof(CurriculumItem),id.Value);e.CourseId=r.CourseId;e.ParentItemId=r.ParentItemId;e.Type=r.Type;e.Title=r.Title.Trim();e.Description=r.Description?.Trim();e.Sequence=r.Sequence;e.PassMarkPercent=r.PassMarkPercent;e.IsRequired=r.IsRequired;e.IsActive=r.IsActive;if(id is null)await uow.Repository<CurriculumItem>().AddAsync(e,ct);await uow.SaveChangesAsync(ct);return e;}
    public async Task<IReadOnlyList<CurriculumItem>> ListCurriculumAsync(Guid courseId,CancellationToken ct)=>await uow.Repository<CurriculumItem>().Query().Where(x=>x.CourseId==courseId).OrderBy(x=>x.Sequence).ToListAsync(ct);
    public async Task<StudentCurriculumProgress> SaveProgressAsync(SaveStudentProgressRequest r,Guid assessor,CancellationToken ct){if(!await uow.Repository<Child>().ExistsAsync(x=>x.Id==r.ChildId,ct))throw new NotFoundException(nameof(Child),r.ChildId);if(!await uow.Repository<CurriculumItem>().ExistsAsync(x=>x.Id==r.CurriculumItemId,ct))throw new NotFoundException(nameof(CurriculumItem),r.CurriculumItemId);var e=await uow.Repository<StudentCurriculumProgress>().FirstOrDefaultAsync(x=>x.ChildId==r.ChildId&&x.CurriculumItemId==r.CurriculumItemId,ct)??new(){ChildId=r.ChildId,CurriculumItemId=r.CurriculumItemId};var fresh=e.Id==Guid.Empty;e.Status=r.Status;e.ScorePercent=r.ScorePercent;e.Notes=r.Notes?.Trim();e.AssessedByUserId=assessor;if(e.StartedAtUtc is null&&r.Status!=StudentProgressStatus.NotStarted)e.StartedAtUtc=DateTime.UtcNow;e.CompletedAtUtc=r.Status is StudentProgressStatus.Passed or StudentProgressStatus.Completed?DateTime.UtcNow:null;if(fresh)await uow.Repository<StudentCurriculumProgress>().AddAsync(e,ct);await uow.SaveChangesAsync(ct);return e;}
    public async Task<IReadOnlyList<StudentCurriculumProgress>> ListProgressAsync(Guid childId,CancellationToken ct)=>await uow.Repository<StudentCurriculumProgress>().Query().Include(x=>x.CurriculumItem).Where(x=>x.ChildId==childId).OrderBy(x=>x.CurriculumItem.Sequence).ToListAsync(ct);
    public async Task<AdmissionCampaign> SaveCampaignAsync(Guid? id,SaveAdmissionCampaignRequest r,CancellationToken ct){if(string.IsNullOrWhiteSpace(r.Name)||string.IsNullOrWhiteSpace(r.Subject)||string.IsNullOrWhiteSpace(r.Message))throw new DomainValidationException("Campaign name, subject and message are required.");var e=id is null?new AdmissionCampaign():await uow.Repository<AdmissionCampaign>().GetByIdAsync(id.Value,ct)??throw new NotFoundException(nameof(AdmissionCampaign),id.Value);e.Name=r.Name.Trim();e.TriggerCourseId=r.TriggerCourseId;e.NextCourseId=r.NextCourseId;e.NextBatchId=r.NextBatchId;e.DaysBeforeCompletion=r.DaysBeforeCompletion;e.DaysAfterCompletion=r.DaysAfterCompletion;e.Subject=r.Subject.Trim();e.Message=r.Message.Trim();e.Status=r.Status;if(id is null)await uow.Repository<AdmissionCampaign>().AddAsync(e,ct);await uow.SaveChangesAsync(ct);return e;}
    public async Task<IReadOnlyList<AdmissionCampaign>> ListCampaignsAsync(CancellationToken ct)=>await uow.Repository<AdmissionCampaign>().Query().Include(x=>x.TriggerCourse).Include(x=>x.NextCourse).Include(x=>x.NextBatch).OrderBy(x=>x.Name).ToListAsync(ct);
    public async Task<int> QueueCampaignRecipientsAsync(Guid campaignId,CancellationToken ct){var c=await uow.Repository<AdmissionCampaign>().GetByIdAsync(campaignId,ct)??throw new NotFoundException(nameof(AdmissionCampaign),campaignId);var rows=await uow.Repository<BatchEnrollment>().Query().Include(x=>x.Batch).Include(x=>x.Child).Where(x=>x.Batch.CourseId==c.TriggerCourseId&&x.Status==EnrollmentStatus.Active).ToListAsync(ct);var added=0;foreach(var e in rows){if(await uow.Repository<AdmissionCampaignRecipient>().ExistsAsync(x=>x.AdmissionCampaignId==campaignId&&x.ChildId==e.ChildId,ct))continue;await uow.Repository<AdmissionCampaignRecipient>().AddAsync(new(){AdmissionCampaignId=campaignId,ChildId=e.ChildId,ParentProfileId=e.Child.ParentProfileId,ScheduledAtUtc=DateTime.UtcNow.AddDays(c.DaysAfterCompletion)},ct);added++;}await uow.SaveChangesAsync(ct);return added;}
}
