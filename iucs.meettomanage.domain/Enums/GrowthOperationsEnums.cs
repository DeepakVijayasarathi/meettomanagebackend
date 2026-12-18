namespace iucs.meettomanage.domain.Enums;

public enum ReferralStatus { Pending, Qualified, Approved, Rejected, Paid, Cancelled }
public enum ReferralLedgerEntryType { CashbackEarned, Adjustment, Reversal, Payout }
public enum ReferralPayoutStatus { Pending, Approved, Processing, Paid, Failed }
public enum TeacherCompensationFormula { PerMinute, PerClass, PerStudent, PerSession, PerCourse }
public enum InstallmentPlanStatus { Draft, Active, Completed, Cancelled, Defaulted }
public enum InstallmentStatus { Scheduled, Due, PartiallyPaid, Paid, Overdue, Waived, Cancelled }
public enum CurriculumItemType { Level, Module, Lesson, LearningOutcome, Assessment }
public enum StudentProgressStatus { NotStarted, InProgress, Passed, NeedsSupport, Completed }
public enum SettlementStatus { Pending, Matched, PartiallyMatched, Disputed, Settled }
public enum AdmissionCampaignStatus { Draft, Active, Paused, Completed, Cancelled }
public enum CampaignRecipientStatus { Pending, Sent, Failed, Converted, OptedOut }
