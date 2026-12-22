using iucs.meettomanage.application.Common.Interfaces;
using iucs.meettomanage.application.Helper;
using iucs.meettomanage.application.Services;
using Microsoft.Extensions.DependencyInjection;

namespace iucs.meettomanage.application
{
    public static class DependencyInjection
    {
        // MonitoringOptions is bound in the API layer's Program.cs (like JwtOptions) — this
        // project doesn't reference the config-binder package needed for the IConfiguration
        // overload of Configure<T>.
        public static IServiceCollection AddApplication(this IServiceCollection services)
        {
            services.AddScoped<IMonitoringService, MonitoringService>();
            services.AddScoped<IAcademyHealthService, AcademyHealthService>();
            services.AddScoped<IClassTelemetryService, ClassTelemetryService>();
            services.AddScoped<IAcademyDiagnosticsService, AcademyDiagnosticsService>();
            services.AddScoped<IAcademyHealthAlertService, AcademyHealthAlertService>();
            services.AddScoped<IClassTelemetryService, ClassTelemetryService>();
            services.AddScoped<IAcademyDiagnosticsService, AcademyDiagnosticsService>();
            services.AddScoped<IAcademySetupHealthService, AcademySetupHealthService>();
            services.AddScoped<IAcademyEngagementService, AcademyEngagementService>();
            services.AddScoped<IServerLogService, ServerLogService>();
            services.AddScoped<IDatabaseBackupService, DatabaseBackupService>();
            services.AddScoped<IBurstWorkerUsageService, BurstWorkerUsageService>();
            services.AddScoped<IRecordingPipelineService, RecordingPipelineService>();
            services.AddScoped<ICallQualityIncidentService, CallQualityIncidentService>();
            services.AddScoped<IBurstWorkerControlService, BurstWorkerControlService>();
            services.AddScoped<IServerControlService, ServerControlService>();
            services.AddSingleton<IClassroomPresenceTracker, ClassroomPresenceTracker>();
            services.AddSingleton<IPasswordHasher, BcryptPasswordHasher>();
            services.AddSingleton<IPinVault, AesGcmPinVault>();
            services.AddScoped<IAuditLogService, AuditLogService>();
            services.AddScoped<IShortLinkService, ShortLinkService>();
            services.AddScoped<INotificationService, NotificationService>();
            services.AddScoped<IEmailTemplateService, EmailTemplateService>();
            services.AddScoped<IAuthService, AuthService>();
            services.AddScoped<IUserService, UserService>();
            services.AddScoped<ICourseService, CourseService>();
            services.AddScoped<IDepartmentService, DepartmentService>();
            services.AddScoped<IBatchService, BatchService>();
            services.AddScoped<ISessionService, SessionService>();
            services.AddScoped<IDemoBookingService, DemoBookingService>();
            services.AddScoped<IResourceService, ResourceService>();
            services.AddScoped<IGamificationService, GamificationService>();
            services.AddScoped<IBillingService, BillingService>();
            services.AddScoped<IPayoutService, PayoutService>();
            services.AddScoped<IStaffPayoutService, StaffPayoutService>();
            services.AddScoped<IProgressReportService, ProgressReportService>();
            services.AddScoped<IParentFeedbackService, ParentFeedbackService>();
            services.AddScoped<IAssignmentService, AssignmentService>();
            services.AddScoped<IMitoUsageService, MitoUsageService>();
            services.AddScoped<ICertificateService, CertificateService>();
            services.AddScoped<IWaitlistService, WaitlistService>();
            services.AddScoped<IDiscountService, DiscountService>();
            services.AddScoped<IResourceFolderService, ResourceFolderService>();
            services.AddScoped<IStoreService, StoreService>();
            services.AddScoped<IPlatformDemoRequestService, PlatformDemoRequestService>();
            services.AddScoped<IMarketingOperationsService, MarketingOperationsService>();
            services.AddScoped<IMarketingChatLogService, MarketingChatLogService>();
            services.AddScoped<IBlogService, BlogService>();
            services.AddScoped<IMarketingAnalyticsService, MarketingAnalyticsService>();
            services.AddScoped<IAcademicOpsService, AcademicOpsService>();
            services.AddScoped<ILeaveCancellationReportService, LeaveCancellationReportService>();
            services.AddScoped<IClassSessionEventLogService, ClassSessionEventLogService>();
            services.AddScoped<IClassSessionLogService, ClassSessionLogService>();
            services.AddScoped<IEnrollmentService, EnrollmentService>();
            services.AddScoped<IChildSchedulePreferenceService, ChildSchedulePreferenceService>();
            services.AddScoped<IManualAdmissionService, ManualAdmissionService>();
            services.AddScoped<IAdmissionPaymentService, AdmissionPaymentService>();
            services.AddScoped<IUserDeletionService, UserDeletionService>();
            services.AddScoped<IParentPortalService, ParentPortalService>();
            services.AddScoped<IReportsService, ReportsService>();
            services.AddScoped<ISettingsService, SettingsService>();
            services.AddScoped<IMenuService, MenuService>();
            services.AddScoped<IRoleService, RoleService>();
            services.AddScoped<IPermissionModuleService, PermissionModuleService>();
            services.AddScoped<IIntegrationService, IntegrationService>();
            services.AddScoped<IFloatingNoteService, FloatingNoteService>();
            services.AddScoped<IAccessRequestService, AccessRequestService>();
            services.AddScoped<IQuizQuestionService, QuizQuestionService>();
            services.AddScoped<IWhiteboardActivityService, WhiteboardActivityService>();
            services.AddScoped<IChatbotService, ChatbotService>();
            services.AddScoped<ISupportTicketService, SupportTicketService>();
            services.AddScoped<IStaffLeaveService, StaffLeaveService>();
            services.AddScoped<IReviewService, ReviewService>();
            services.AddScoped<IGrowthOperationsService, GrowthOperationsService>();
            return services;
        }
    }
}
