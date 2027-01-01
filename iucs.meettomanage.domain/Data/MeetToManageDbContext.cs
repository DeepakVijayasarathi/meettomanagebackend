using iucs.meettomanage.domain.Entities.Learning;
using System.Linq.Expressions;
using iucs.meettomanage.domain.Entities.Academics;
using iucs.meettomanage.domain.Entities.Admission;
using iucs.meettomanage.domain.Entities.Auditing;
using iucs.meettomanage.domain.Entities.Billing;
using iucs.meettomanage.domain.Entities.Common;
using iucs.meettomanage.domain.Entities.Communication;
using iucs.meettomanage.domain.Entities.Integrations;
using iucs.meettomanage.domain.Entities.Marketing;
using iucs.meettomanage.domain.Entities.Navigation;
using iucs.meettomanage.domain.Entities.Notes;
using iucs.meettomanage.domain.Entities.Payouts;
using iucs.meettomanage.domain.Entities.Activities;
using iucs.meettomanage.domain.Entities.Quizzes;
using iucs.meettomanage.domain.Entities.Resources;
using iucs.meettomanage.domain.Entities.Settings;
using iucs.meettomanage.domain.Entities.Sessions;
using iucs.meettomanage.domain.Entities.Users;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
using Npgsql.NameTranslation;

namespace iucs.meettomanage.domain.Data
{
    public class MeetToManageDbContext : DbContext
    {
        public MeetToManageDbContext(DbContextOptions<MeetToManageDbContext> options)
            : base(options)
        {
        }

        // Users & access control
        public DbSet<iucs.meettomanage.domain.Entities.Tenancy.LoginDirectoryChange> LoginDirectoryChanges => Set<iucs.meettomanage.domain.Entities.Tenancy.LoginDirectoryChange>();
        public DbSet<User> Users => Set<User>();
        public DbSet<ParentProfile> ParentProfiles => Set<ParentProfile>();
        public DbSet<TeacherProfile> TeacherProfiles => Set<TeacherProfile>();
        public DbSet<Child> Children => Set<Child>();
        public DbSet<ChildSchedulePreference> ChildSchedulePreferences => Set<ChildSchedulePreference>();
        public DbSet<SubAdminPermission> SubAdminPermissions => Set<SubAdminPermission>();
        public DbSet<RoleDefinition> RoleDefinitions => Set<RoleDefinition>();
        public DbSet<RolePermission> RolePermissions => Set<RolePermission>();
        public DbSet<PermissionModuleDefinition> PermissionModuleDefinitions => Set<PermissionModuleDefinition>();
        public DbSet<PinResetToken> PinResetTokens => Set<PinResetToken>();
        public DbSet<AccessRequest> AccessRequests => Set<AccessRequest>();

        // Academics
        public DbSet<Department> Departments => Set<Department>();
        public DbSet<CourseCategory> CourseCategories => Set<CourseCategory>();
        public DbSet<Course> Courses => Set<Course>();
        public DbSet<Batch> Batches => Set<Batch>();
        public DbSet<BatchEnrollment> BatchEnrollments => Set<BatchEnrollment>();
        public DbSet<EnrollmentForm> EnrollmentForms => Set<EnrollmentForm>();
        public DbSet<Holiday> Holidays => Set<Holiday>();
        public DbSet<LeaveRequest> LeaveRequests => Set<LeaveRequest>();
        public DbSet<LeaveCancellationReport> LeaveCancellationReports => Set<LeaveCancellationReport>();
        public DbSet<LeaveRequestSession> LeaveRequestSessions => Set<LeaveRequestSession>();
        public DbSet<LeaveAllowance> LeaveAllowances => Set<LeaveAllowance>();
        public DbSet<CurriculumItem> CurriculumItems => Set<CurriculumItem>();
        public DbSet<StudentCurriculumProgress> StudentCurriculumProgress => Set<StudentCurriculumProgress>();

        // Sessions
        public DbSet<ClassSession> ClassSessions => Set<ClassSession>();
        public DbSet<SessionAttendance> SessionAttendances => Set<SessionAttendance>();
        public DbSet<SessionRecording> SessionRecordings => Set<SessionRecording>();

        public DbSet<BrowserRecordingUpload> BrowserRecordingUploads => Set<BrowserRecordingUpload>();

        public DbSet<PersonalRoomRecording> PersonalRoomRecordings => Set<PersonalRoomRecording>();

        public DbSet<SessionPresentation> SessionPresentations => Set<SessionPresentation>();
        public DbSet<EngagementEvent> EngagementEvents => Set<EngagementEvent>();
        public DbSet<StudentAward> StudentAwards => Set<StudentAward>();
        public DbSet<ClassSessionEventLog> ClassSessionEventLogs => Set<ClassSessionEventLog>();

        // Quizzes
        public DbSet<QuizQuestion> QuizQuestions => Set<QuizQuestion>();
        public DbSet<QuizQuestionOption> QuizQuestionOptions => Set<QuizQuestionOption>();

        // Whiteboard Activities
        public DbSet<WhiteboardActivityTemplate> WhiteboardActivityTemplates => Set<WhiteboardActivityTemplate>();
        public DbSet<WhiteboardActivityItem> WhiteboardActivityItems => Set<WhiteboardActivityItem>();

        // Learning — homework and tests
        public DbSet<Assignment> Assignments => Set<Assignment>();
        public DbSet<AssignmentSubmission> AssignmentSubmissions => Set<AssignmentSubmission>();
        public DbSet<MitoUsageDay> MitoUsageDays => Set<MitoUsageDay>();
        public DbSet<MitoAnswerFlag> MitoAnswerFlags => Set<MitoAnswerFlag>();
        public DbSet<Certificate> Certificates => Set<Certificate>();
        public DbSet<BatchWaitlistEntry> BatchWaitlistEntries => Set<BatchWaitlistEntry>();
        public DbSet<DiscountCode> DiscountCodes => Set<DiscountCode>();
        public DbSet<DiscountRedemption> DiscountRedemptions => Set<DiscountRedemption>();

        // Admission
        public DbSet<DemoBooking> DemoBookings => Set<DemoBooking>();
        public DbSet<DemoParticipant> DemoParticipants => Set<DemoParticipant>();
        public DbSet<DemoFeedback> DemoFeedbacks => Set<DemoFeedback>();
        public DbSet<ParentFeedback> ParentFeedbacks => Set<ParentFeedback>();
        public DbSet<StoreInquiry> StoreInquiries => Set<StoreInquiry>();

        // Marketing — the platform's own marketing site (leads, blog), distinct from
        // Admission's academy-facing class demos above.
        public DbSet<PlatformDemoRequest> PlatformDemoRequests => Set<PlatformDemoRequest>();
        public DbSet<BlogPost> BlogPosts => Set<BlogPost>();
        public DbSet<MarketingEvent> MarketingEvents => Set<MarketingEvent>();
        public DbSet<MarketingLeadActivity> MarketingLeadActivities => Set<MarketingLeadActivity>();
        public DbSet<CrmTeamMember> CrmTeamMembers => Set<CrmTeamMember>();
        public DbSet<CrmTask> CrmTasks => Set<CrmTask>();
        public DbSet<CrmCustomerNote> CrmCustomerNotes => Set<CrmCustomerNote>();
        public DbSet<MarketingCampaignBudget> MarketingCampaignBudgets => Set<MarketingCampaignBudget>();
        public DbSet<MarketingReportSetting> MarketingReportSettings => Set<MarketingReportSetting>();
        public DbSet<MarketingChatConversation> MarketingChatConversations => Set<MarketingChatConversation>();
        public DbSet<OutreachProspect> OutreachProspects => Set<OutreachProspect>();
        public DbSet<OutreachProspectActivity> OutreachProspectActivities => Set<OutreachProspectActivity>();
        public DbSet<OutreachTask> OutreachTasks => Set<OutreachTask>();
        public DbSet<OutreachCampaign> OutreachCampaigns => Set<OutreachCampaign>();
        public DbSet<OutreachCampaignStep> OutreachCampaignSteps => Set<OutreachCampaignStep>();
        public DbSet<OutreachCampaignRecipient> OutreachCampaignRecipients => Set<OutreachCampaignRecipient>();
        public DbSet<OutreachSend> OutreachSends => Set<OutreachSend>();
        public DbSet<OutreachMailboxSyncRun> OutreachMailboxSyncRuns => Set<OutreachMailboxSyncRun>();
        public DbSet<OutreachUnmatchedEmail> OutreachUnmatchedEmails => Set<OutreachUnmatchedEmail>();
        public DbSet<MarketingChatMessage> MarketingChatMessages => Set<MarketingChatMessage>();
        public DbSet<Review> Reviews => Set<Review>();
        public DbSet<ReviewRequest> ReviewRequests => Set<ReviewRequest>();
        public DbSet<ReferralProgram> ReferralPrograms => Set<ReferralProgram>();
        public DbSet<Referral> Referrals => Set<Referral>();
        public DbSet<ReferralLedgerEntry> ReferralLedgerEntries => Set<ReferralLedgerEntry>();
        public DbSet<ReferralPayout> ReferralPayouts => Set<ReferralPayout>();

        // Billing
        public DbSet<PaymentAccount> PaymentAccounts => Set<PaymentAccount>();
        public DbSet<PackagePlan> PackagePlans => Set<PackagePlan>();
        public DbSet<Subscription> Subscriptions => Set<Subscription>();
        public DbSet<Invoice> Invoices => Set<Invoice>();
        public DbSet<PaymentTransaction> PaymentTransactions => Set<PaymentTransaction>();
        public DbSet<Refund> Refunds => Set<Refund>();
        public DbSet<FeeSuspension> FeeSuspensions => Set<FeeSuspension>();
        public DbSet<InstallmentPlan> InstallmentPlans => Set<InstallmentPlan>();
        public DbSet<InstallmentSchedule> InstallmentSchedules => Set<InstallmentSchedule>();
        public DbSet<PaymentAllocation> PaymentAllocations => Set<PaymentAllocation>();
        public DbSet<CurrencySettlement> CurrencySettlements => Set<CurrencySettlement>();

        // Payouts
        public DbSet<PayoutRate> PayoutRates => Set<PayoutRate>();
        public DbSet<Payout> Payouts => Set<Payout>();
        public DbSet<PayoutItem> PayoutItems => Set<PayoutItem>();
        public DbSet<StaffCompensationSetting> StaffCompensationSettings => Set<StaffCompensationSetting>();
        public DbSet<StaffPayout> StaffPayouts => Set<StaffPayout>();

        public DbSet<PayoutChange> PayoutChanges => Set<PayoutChange>();
        public DbSet<TeacherCompensationRule> TeacherCompensationRules => Set<TeacherCompensationRule>();

        // Resources
        public DbSet<Resource> Resources => Set<Resource>();
        public DbSet<ResourceAccess> ResourceAccesses => Set<ResourceAccess>();
        public DbSet<ResourceBatchVisibility> ResourceBatchVisibilities => Set<ResourceBatchVisibility>();
        public DbSet<ResourceFolder> ResourceFolders => Set<ResourceFolder>();
        public DbSet<ResourceFolderAccess> ResourceFolderAccesses => Set<ResourceFolderAccess>();
        public DbSet<ResourceFolderBatchAccess> ResourceFolderBatchAccesses => Set<ResourceFolderBatchAccess>();
        public DbSet<ResourceFolderTeacherAccess> ResourceFolderTeacherAccesses => Set<ResourceFolderTeacherAccess>();

        // Communication & auditing
        public DbSet<Notification> Notifications => Set<Notification>();
        public DbSet<MobileAppInstallation> MobileAppInstallations => Set<MobileAppInstallation>();
        public DbSet<MobileAppCrash> MobileAppCrashes => Set<MobileAppCrash>();
        public DbSet<WebPushSubscription> WebPushSubscriptions => Set<WebPushSubscription>();
        public DbSet<WebPushKey> WebPushKeys => Set<WebPushKey>();
        public DbSet<NotificationPreference> NotificationPreferences => Set<NotificationPreference>();
        public DbSet<iucs.meettomanage.domain.Entities.Users.PasskeyCredential> PasskeyCredentials => Set<iucs.meettomanage.domain.Entities.Users.PasskeyCredential>();
        public DbSet<MobileAppDailyActivity> MobileAppDailyActivities => Set<MobileAppDailyActivity>();
        public DbSet<BulkEmailBlast> BulkEmailBlasts => Set<BulkEmailBlast>();
        public DbSet<BulkEmailRecipient> BulkEmailRecipients => Set<BulkEmailRecipient>();
        public DbSet<BulkEmailReply> BulkEmailReplies => Set<BulkEmailReply>();
        public DbSet<SupportTicket> SupportTickets => Set<SupportTicket>();
        public DbSet<SupportTicketMessage> SupportTicketMessages => Set<SupportTicketMessage>();
        public DbSet<StaffLeaveRequest> StaffLeaveRequests => Set<StaffLeaveRequest>();
        public DbSet<EmailTemplate> EmailTemplates => Set<EmailTemplate>();
        public DbSet<ProgressReport> ProgressReports => Set<ProgressReport>();
        public DbSet<AdmissionCampaign> AdmissionCampaigns => Set<AdmissionCampaign>();
        public DbSet<AdmissionCampaignRecipient> AdmissionCampaignRecipients => Set<AdmissionCampaignRecipient>();
        public DbSet<AuditLog> AuditLogs => Set<AuditLog>();
        public DbSet<DataDeletionLog> DataDeletionLogs => Set<DataDeletionLog>();

        // Phonics quest
        public DbSet<QuestAttempt> QuestAttempts => Set<QuestAttempt>();
        public DbSet<QuestPurchase> QuestPurchases => Set<QuestPurchase>();

        // "Ask a Doubt" chatbot
        public DbSet<ChatFaq> ChatFaqs => Set<ChatFaq>();
        public DbSet<ChatMessage> ChatMessages => Set<ChatMessage>();
        public DbSet<ChatEscalation> ChatEscalations => Set<ChatEscalation>();

        // Notes
        public DbSet<FloatingNote> FloatingNotes => Set<FloatingNote>();

        // Platform configuration
        public DbSet<AppSetting> AppSettings => Set<AppSetting>();
        public DbSet<MenuItem> MenuItems => Set<MenuItem>();
        public DbSet<Integration> Integrations => Set<Integration>();
        public DbSet<ShortLink> ShortLinks => Set<ShortLink>();

        protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder)
        {
            configurationBuilder.Properties<decimal>().HavePrecision(12, 2);
        }

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            base.OnModelCreating(modelBuilder);
            modelBuilder.ApplyConfigurationsFromAssembly(typeof(MeetToManageDbContext).Assembly);

            foreach (var entityType in modelBuilder.Model.GetEntityTypes())
            {
                // Persist enums as readable strings so the schema is self-documenting
                foreach (var property in entityType.GetProperties())
                {
                    var clrType = Nullable.GetUnderlyingType(property.ClrType) ?? property.ClrType;
                    if (clrType.IsEnum)
                    {
                        var converterType = typeof(EnumToStringConverter<>).MakeGenericType(clrType);
                        property.SetValueConverter((ValueConverter)Activator.CreateInstance(converterType)!);
                        property.SetMaxLength(64);
                    }
                }

                // Restrict by default: deletes must never cascade through academic or financial history
                foreach (var foreignKey in entityType.GetForeignKeys())
                {
                    foreignKey.DeleteBehavior = DeleteBehavior.Restrict;
                }

                if (typeof(BaseEntity).IsAssignableFrom(entityType.ClrType) && entityType.BaseType is null)
                {
                    // Soft-delete filter applied uniformly to every BaseEntity-derived table
                    var parameter = Expression.Parameter(entityType.ClrType, "e");
                    var body = Expression.Not(Expression.Property(parameter, nameof(BaseEntity.IsDeleted)));
                    modelBuilder.Entity(entityType.ClrType).HasQueryFilter(Expression.Lambda(body, parameter));

                    // Unique keys must only bind live rows, otherwise a soft-deleted row
                    // (e.g. a deleted user's email) blocks re-creation forever
                    foreach (var index in entityType.GetIndexes())
                    {
                        if (index.IsUnique && index.GetFilter() is null)
                        {
                            // Raw SQL: must use the final snake_case column name,
                            // SnakeCaseDatabase cannot rewrite filter strings
                            index.SetFilter("\"is_deleted\" = FALSE");
                        }
                    }
                }
            }

            SnakeCaseDatabase(modelBuilder);
        }

        #region Private Method
        private void SnakeCaseDatabase(ModelBuilder modelBuilder)
        {
            var mapper = new NpgsqlSnakeCaseNameTranslator();
            foreach (var entity in modelBuilder.Model.GetEntityTypes())
            {
                entity.SetTableName(mapper.TranslateMemberName(entity.GetTableName()!));

                foreach (var property in entity.GetProperties())
                {
                    property.SetColumnName(mapper.TranslateMemberName(property.Name));
                }

                foreach (var key in entity.GetKeys())
                {
                    key.SetName(mapper.TranslateMemberName(key.GetName()!));
                }

                foreach (var fk in entity.GetForeignKeys())
                {
                    fk.SetConstraintName(mapper.TranslateMemberName(fk.GetConstraintName()!));
                }

                foreach (var index in entity.GetIndexes())
                {
                    index.SetDatabaseName(mapper.TranslateMemberName(index.GetDatabaseName()!));
                }
            }
        }
        #endregion
    }
}
