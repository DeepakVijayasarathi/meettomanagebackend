using iucs.meettomanage.domain.Enums;

namespace iucs.meettomanage.application.Dto.Operations;

public record SaveReferralProgramRequest(string Name, string Currency, decimal CashbackAmount, decimal? CashbackPercent, decimal MinimumQualifyingPayment, int CoolingOffDays, bool IsActive);
public record CreateReferralRequest(Guid ReferralProgramId, Guid ReferrerParentProfileId, Guid? ReferredParentProfileId, string? Source);
public record ReviewReferralRequest(ReferralStatus Status, string? Note);
public record CreateReferralPayoutRequest(Guid ParentProfileId, decimal Amount, string Currency, string? PaymentReference);
public record SaveCompensationRuleRequest(Guid? TeacherProfileId, Guid? CourseId, TeacherCompensationFormula Formula, decimal Rate, string Currency, DateOnly EffectiveFrom, DateOnly? EffectiveTo, bool CountOnlyPresentStudents, bool IsActive);
public record InstallmentInput(DateOnly DueDate, decimal Amount);
public record CreateInstallmentPlanRequest(Guid InvoiceId, string? Notes, IReadOnlyList<InstallmentInput> Installments);
public record AllocatePaymentRequest(Guid PaymentTransactionId);
public record SaveSettlementRequest(Guid PaymentTransactionId, string ChargedCurrency, decimal ChargedAmount, string SettlementCurrency, decimal SettlementAmount, decimal ExchangeRate, decimal GatewayFee, decimal TaxAmount, string? GatewaySettlementId, DateTime? SettledAtUtc);
public record SaveCurriculumItemRequest(Guid CourseId, Guid? ParentItemId, CurriculumItemType Type, string Title, string? Description, int Sequence, decimal? PassMarkPercent, bool IsRequired, bool IsActive);
public record SaveStudentProgressRequest(Guid ChildId, Guid CurriculumItemId, StudentProgressStatus Status, decimal? ScorePercent, string? Notes);
public record SaveAdmissionCampaignRequest(string Name, Guid TriggerCourseId, Guid? NextCourseId, Guid? NextBatchId, int DaysBeforeCompletion, int DaysAfterCompletion, string Subject, string Message, AdmissionCampaignStatus Status);
