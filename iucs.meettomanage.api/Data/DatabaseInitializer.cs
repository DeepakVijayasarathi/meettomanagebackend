using System.Text.Json;
using iucs.meettomanage.application.Common;
using iucs.meettomanage.application.Common.Interfaces;
using iucs.meettomanage.application.Dto.Users;
using iucs.meettomanage.domain.Data;
using iucs.meettomanage.domain.Entities.Academics;
using iucs.meettomanage.domain.Entities.Billing;
using iucs.meettomanage.domain.Entities.Communication;
using iucs.meettomanage.domain.Entities.Integrations;
using iucs.meettomanage.domain.Entities.Marketing;
using iucs.meettomanage.domain.Entities.Navigation;
using iucs.meettomanage.domain.Entities.Settings;
using iucs.meettomanage.domain.Entities.Users;
using iucs.meettomanage.domain.Enums;
using Microsoft.EntityFrameworkCore;

namespace iucs.meettomanage.api.Data
{
    /// <summary>
    /// Startup bootstrap: applies pending migrations and seeds the first admin
    /// account plus the two department payment accounts. Controlled by
    /// "Database:MigrateOnStartup" and the "Seed" configuration section.
    /// </summary>
    public static class DatabaseInitializer
    {
        public static async Task InitializeAsync(IServiceProvider services, IConfiguration configuration,
            iucs.meettomanage.domain.Entities.Tenancy.Tenant? tenant = null)
        {
            using var scope = services.CreateScope();
            if (tenant is not null)
                scope.ServiceProvider.GetRequiredService<iucs.meettomanage.api.Tenancy.TenantResolver>().BindForProvisioning(tenant);
            var context = scope.ServiceProvider.GetRequiredService<MeetToManageDbContext>();

            if (configuration.GetValue<bool>("Database:MigrateOnStartup"))
            {
                await context.Database.MigrateAsync();
            }

            await SeedAdminAsync(scope.ServiceProvider, context, configuration);
            await SeedMarketingUserAsync(scope.ServiceProvider, context, configuration);
            await EnsureAdminPinAsync(scope.ServiceProvider, context, configuration);
            await SeedDepartmentsAsync(context);
            await SeedPaymentAccountsAsync(context);
            await SeedSettingsAsync(context);
            await SeedPermissionModulesAsync(context);
            await SeedRolesAsync(context);
            await BackfillSystemRolePermissionsAsync(context);
            await SeedMenusAsync(context);
            await RemoveRetiredMenusAsync(context);
            await EnsureSubAdminIntegrationsMenuAsync(context);
            await EnsureSubAdminBatchesAndUsersMenusAsync(context);
            await EnsureSubAdminModuleMenusAsync(context);
            await EnsureDelegatedPortalSessionsMenuAsync(context);
            await EnsureDelegatedPortalCalendarMenuAsync(context);
            await EnsurePackagesAndStudentViewMenusAsync(context);
            await EnsureAdminSubscriptionMenuAsync(context);
            await EnsureAdminDepartmentsMenuAsync(context);
            await EnsureAdminQuizBankMenuAsync(context);
            await EnsureAdminActivityBankMenuAsync(context);
            await EnsureAdminServerMonitoringMenuAsync(context);
            await EnsureClassSessionLogsMenuAsync(context);
            await EnsureItAdminMenuAsync(context);
            await EnsureExecutiveMenuAsync(context);
            await RelabelExecutiveDashboardMenuAsync(context);
            await RelabelTeacherPayoutMenuAsync(context);
            await EnsureBulkEmailHistoryMenuAsync(context);
            await BackfillMenuRequiredModulesAsync(context);
            await SeedBlogPostsAsync(context);
            await EnsureSeoSettingsAsync(context);
            await SeedIntegrationsAsync(context);
            await EnsureCashPaymentMethodAsync(context);
            await EnsureSmsIntegrationAsync(context);
            await EnsureFcmIntegrationAsync(context);
            await EnsureJitsiAutoRecordConfigAsync(context);
            await SeedEmailTemplatesAsync(context);
            await ReconcileJoinLinkEmailTemplatesAsync(context);
            await ReconcilePayoutEmailTemplatesAsync(context);
            await ReconcileLeaveNotifyParentEmailTemplateAsync(context);
            await EnsureDemoCancelledLeaveEmailTemplateAsync(context);
            await ReconcileWelcomeCredentialsPinTemplateAsync(context);
            await EnsureEmailTemplatesMenuAsync(context);
            await EnsureProgressReportEmailTemplateAsync(context);
            await EnsureDemoScheduledTeacherEmailTemplateAsync(context);
            await EnsurePinResetEmailTemplateAsync(context);
            await EnsureParentFeedbackEmailTemplateAsync(context);
            await EnsureParentFeedbackMenusAsync(context);
            await EnsureHomeworkMenusAsync(context);
            await EnsureMitoReviewMenusAsync(context);
            await EnsureCertificateMenusAsync(context);
            await EnsureWaitlistMenusAsync(context);
            await EnsureDiscountMenusAsync(context);
            await EnsureSupportTicketEmailTemplatesAsync(context);
            await EnsureSupportTicketMenusAsync(context);
            await EnsureItTicketMenuAsync(context);
            await EnsureLearningPluginsMenusAsync(context);
            await EnsureFamilyGamesMenusAsync(context);
            await EnsurePayoutApprovalsMenusAsync(context);
            await EnsureStaffLeaveMenusAsync(context);
            await EnsureStaffPayrollMenusAsync(context);
            await EnsureAccessRequestEmailTemplatesAsync(context);
            await EnsurePaymentPlanReminderEmailTemplatesAsync(context);
            await EnsureEnrollmentNotificationEmailTemplatesAsync(context);
            await ReconcileOrgNameEmailTemplatesAsync(context);
            await EnsureProgressReportsMenuAsync(context);
            await EnsureStoreInquiriesMenuAsync(context);
            await EnsureAdminLeaveAndAvailabilityMenuAsync(context);
            await EnsureTeacherRecordingsMenuAsync(context);
            await EnsureAdminRecordingsMenuAsync(context);
            await EnsureCoordinatorRecordingsMenuAsync(context);
            await EnsureAdmissionPaymentTrackingMenuAsync(context);
            await EnsureTeacherAssignmentMenuAsync(context);
            await EnsureParentRecordingsMenuAsync(context);
            await EnsureChatbotMenusAsync(context);
            await EnsureAiInsightsMenuAsync(context);
            await EnsureApiMenuAsync(context);
            await SeedChatFaqsAsync(context);
            await EnsureAdditionalChatFaqsAsync(context);
            await BackfillPlainTextNotificationBodiesAsync(context);
            await EnsureAdmissionPipelineMenusAsync(context);
            await EnsurePresetPortalModuleMenusAsync(context);

            await context.SaveChangesAsync();
        }

        /// <summary>
        /// Reported live: "New Admission (no demo) option not available." That button lives on
        /// Leads &amp; Parents, which only the Admission portal linked -- Admin had no such page at
        /// all and the RM portal had the route but no menu item. Adds Leads &amp; Parents and Demo
        /// Scheduling next to each portal's Enrollment Review, gated on the Admission module
        /// (Admin passes implicitly; an RM sees them once granted Admission). Idempotent per path.
        /// </summary>
        public static async Task EnsureAdmissionPipelineMenusAsync(MeetToManageDbContext context)
        {
            foreach (var portal in new[] { "admin", "subadmin" })
            {
                await context.MenuItems.Where(m => m.Portal == portal).LoadAsync();
                var existing = context.MenuItems.Local.Where(m => m.Portal == portal).ToList();
                var anchor = existing.FirstOrDefault(m => m.Path == $"/{portal}/enrollments");
                if (anchor is null)
                {
                    continue;
                }

                var sortOrder = anchor.SortOrder;
                foreach (var (label, slug, icon) in new[] { ("Leads & Parents", "leads", "UserSearch"), ("Demo Scheduling", "demo-scheduling", "CalendarClock") })
                {
                    sortOrder++;
                    var path = $"/{portal}/{slug}";
                    if (existing.Any(m => m.Path == path))
                    {
                        continue;
                    }

                    var item = new MenuItem
                    {
                        Portal = portal,
                        Section = anchor.Section,
                        SectionOrder = anchor.SectionOrder,
                        Label = label,
                        Path = path,
                        Icon = icon,
                        SortOrder = sortOrder,
                        IsActive = true,
                        RequiredModule = PermissionModule.Admission.ToString(),
                    };
                    context.MenuItems.Add(item);
                    existing.Add(item);
                }
            }
        }

        /// <summary>
        /// Reported live: "I give permission but the menu doesn't show." The Coordinator,
        /// Admission and Management portals were seeded with only their own handful of screens,
        /// so granting one of them a module those screens don't cover (Parent Tickets, Batches,
        /// Billing, ...) changed nothing they could see -- every page was already routed there,
        /// just never linked. Copies the RM portal's module-gated items into each of these
        /// portals for every module the portal has no item for yet; the menu endpoint still
        /// hides anything the person's grants don't include, so nothing appears ungranted.
        /// Modules a portal already covers with its own tailored screen (e.g. Admission's
        /// Payment Tracking for Billing) are left alone, so existing menus don't change.
        /// Runs last so every earlier step's additions are visible. Idempotent per path.
        /// </summary>
        public static async Task EnsurePresetPortalModuleMenusAsync(MeetToManageDbContext context)
        {
            string[] portals = ["coordinator", "admission", "management"];
            await context.MenuItems.Where(m => m.Portal == "subadmin" || portals.Contains(m.Portal)).LoadAsync();
            var local = context.MenuItems.Local;

            var source = local
                .Where(m => m.Portal == "subadmin" && m.IsActive && m.RequiredModule != null)
                .OrderBy(m => m.SectionOrder).ThenBy(m => m.SortOrder)
                .ToList();

            foreach (var portal in portals)
            {
                var existing = local.Where(m => m.Portal == portal).ToList();
                var coveredModules = existing.Where(m => m.RequiredModule != null).Select(m => m.RequiredModule!).ToHashSet();
                var sectionOrders = existing
                    .Where(m => m.Section != null)
                    .GroupBy(m => m.Section!)
                    .ToDictionary(g => g.Key, g => g.Min(m => m.SectionOrder));
                var nextSectionOrder = existing.Count == 0 ? 1 : existing.Max(m => m.SectionOrder) + 1;

                foreach (var item in source)
                {
                    var path = $"/{portal}{item.Path["/subadmin".Length..]}";
                    if (coveredModules.Contains(item.RequiredModule!) || existing.Any(m => m.Path == path))
                    {
                        continue;
                    }

                    var section = item.Section ?? "More";
                    if (!sectionOrders.TryGetValue(section, out var sectionOrder))
                    {
                        sectionOrder = nextSectionOrder++;
                        sectionOrders[section] = sectionOrder;
                    }

                    var copy = new MenuItem
                    {
                        Portal = portal,
                        Section = section,
                        SectionOrder = sectionOrder,
                        Label = item.Label,
                        Path = path,
                        Icon = item.Icon,
                        SortOrder = existing.Where(m => m.Section == section).Select(m => m.SortOrder + 1).DefaultIfEmpty(0).Max(),
                        IsActive = true,
                        RequiredModule = item.RequiredModule,
                    };
                    context.MenuItems.Add(copy);
                    existing.Add(copy);
                }
            }
        }

        /// <summary>
        /// The marketing console's login (Marketing role) — created from deployment config, never
        /// in-app, so the academy's own admins can't create, see or reset it. Insert-once by email;
        /// after that the account changes its own PIN from the console. No config = no account.
        /// </summary>
        private static async Task SeedMarketingUserAsync(
            IServiceProvider services,
            MeetToManageDbContext context,
            IConfiguration configuration)
        {
            var email = configuration["Seed:MarketingEmail"]?.Trim().ToLowerInvariant();
            var pin = configuration["Seed:MarketingPin"]?.Trim();
            if (string.IsNullOrWhiteSpace(email) || string.IsNullOrWhiteSpace(pin))
            {
                return;
            }

            if (!System.Text.RegularExpressions.Regex.IsMatch(pin, @"^\d{4}$"))
            {
                throw new InvalidOperationException("Seed:MarketingPin must be exactly 4 digits.");
            }

            if (await context.Users.AnyAsync(u => u.Email == email))
            {
                return;
            }

            var hasher = services.GetRequiredService<IPasswordHasher>();
            context.Users.Add(new User
            {
                Email = email,
                PinHash = hasher.Hash(pin),
                FirstName = configuration["Seed:MarketingFirstName"] ?? "Marketing",
                LastName = configuration["Seed:MarketingLastName"] ?? "Team",
                Role = UserRole.Marketing,
            });
        }

        private static async Task SeedAdminAsync(
            IServiceProvider services,
            MeetToManageDbContext context,
            IConfiguration configuration)
        {
            var email = configuration["Seed:AdminEmail"];
            var pin = configuration["Seed:AdminPin"];
            if (string.IsNullOrWhiteSpace(email) || string.IsNullOrWhiteSpace(pin))
            {
                return;
            }

            if (await context.Users.AnyAsync(u => u.Role == UserRole.Admin))
            {
                return;
            }

            var hasher = services.GetRequiredService<IPasswordHasher>();
            context.Users.Add(new User
            {
                Email = email.Trim().ToLowerInvariant(),
                PinHash = hasher.Hash(pin),
                FirstName = configuration["Seed:AdminFirstName"] ?? "Meet to Manage",
                LastName = configuration["Seed:AdminLastName"] ?? "Admin",
                Role = UserRole.Admin,
            });
        }

        /// <summary>
        /// Migration for the PIN-login switch: keeps the seeded admin account's PinHash
        /// converged on Seed:AdminPin on every startup. Originally this only fired when the
        /// hash still verified against the old Seed:AdminPassword (a stricter one-time
        /// migration), but that requires this value to exactly match whatever the account
        /// was actually last hashed from — unverifiable from here, and got the account
        /// locked out in practice when it didn't line up. Unconditional convergence trades
        /// away "never overwrites a PIN changed since" for "the documented seed PIN always
        /// works," which matters more while there's no self-service PIN change yet.
        /// </summary>
        private static async Task EnsureAdminPinAsync(
            IServiceProvider services,
            MeetToManageDbContext context,
            IConfiguration configuration)
        {
            var email = configuration["Seed:AdminEmail"];
            var newPin = configuration["Seed:AdminPin"];
            if (string.IsNullOrWhiteSpace(email) || string.IsNullOrWhiteSpace(newPin))
            {
                return;
            }

            // Outside Development a PIN the admin changed must survive a restart, and a leaked or
            // forgotten seed value must not stay a standing backdoor. The seed PIN is applied once,
            // when the admin account is first created (SeedAdminAsync). Operators who really need
            // to force-reset it can set Seed:ForcePinConvergence=true for a single deploy.
            var env = services.GetService<IHostEnvironment>();
            if (env is not null && !env.IsDevelopment() && !configuration.GetValue<bool>("Seed:ForcePinConvergence"))
            {
                return;
            }

            var admin = context.Users.Local.FirstOrDefault(u => u.Email == email.Trim().ToLowerInvariant() && u.Role == UserRole.Admin)
                ?? await context.Users.FirstOrDefaultAsync(u => u.Email == email.Trim().ToLowerInvariant() && u.Role == UserRole.Admin);
            if (admin is null)
            {
                return;
            }

            var hasher = services.GetRequiredService<IPasswordHasher>();
            if (!hasher.Verify(newPin, admin.PinHash))
            {
                admin.PinHash = hasher.Hash(newPin);
            }
        }

        /// <summary>
        /// Departments used to be a fixed 2-value enum (Phonics, Maths); now they're an
        /// admin-manageable table (Settings/Departments screen can add more, e.g. Hindi,
        /// Abacus, Spoken English) but the two original ones still seed under fixed, known
        /// ids (<see cref="WellKnownDepartments"/>) so the handful of "default to Phonics"
        /// fallbacks elsewhere (BillingService, EnrollmentService) have a stable id to use.
        /// </summary>
        private static async Task SeedDepartmentsAsync(MeetToManageDbContext context)
        {
            if (await context.Departments.AnyAsync())
            {
                return;
            }

            context.Departments.AddRange(
                new Department { Id = WellKnownDepartments.Phonics, Name = "Phonics", IsActive = true },
                new Department { Id = WellKnownDepartments.Maths, Name = "Maths", IsActive = true });
        }

        private static async Task SeedPaymentAccountsAsync(MeetToManageDbContext context)
        {
            if (await context.PaymentAccounts.AnyAsync())
            {
                return;
            }

            // Defaults match the dual-gateway requirement (Phonics -> Razorpay, Maths -> Cashfree).
            // These only route live once the matching Settings -> Integrations record is enabled
            // with real credentials; until then PaymentGatewayDispatcher falls back to the
            // simulated gateway. Admin can repoint either account from Payment Gateway Mapping.
            context.PaymentAccounts.AddRange(
                new PaymentAccount
                {
                    Name = "Phonics Department Account",
                    DepartmentId = WellKnownDepartments.Phonics,
                    GatewayProvider = "razorpay",
                    GatewayAccountRef = "phonics-account",
                },
                new PaymentAccount
                {
                    Name = "Maths Department Account",
                    DepartmentId = WellKnownDepartments.Maths,
                    GatewayProvider = "cashfree",
                    GatewayAccountRef = "maths-account",
                });
        }

        private static async Task SeedSettingsAsync(MeetToManageDbContext context)
        {
            if (await context.AppSettings.AnyAsync())
            {
                return;
            }

            AppSetting Setting(SettingCategory category, string key, string? value, bool isPublic = false) =>
                new() { Category = category, Key = key, Value = value, IsPublic = isPublic };

            context.AppSettings.AddRange(
                Setting(SettingCategory.General, "org.name", "Meet to Manage", isPublic: true),
                Setting(SettingCategory.General, "org.domain", "app.meettomanage.cloud"),
                Setting(SettingCategory.General, "org.supportEmail", "support@meettomanage.cloud", isPublic: true),
                Setting(SettingCategory.General, "org.supportPhone", "+91 98200 00000"),
                Setting(SettingCategory.General, "org.timezone", "Asia/Kolkata (GMT +5:30)"),
                Setting(SettingCategory.Branding, "brand.name", "Meet to Manage", isPublic: true),
                Setting(SettingCategory.Branding, "brand.logoUrl", null, isPublic: true),
                Setting(SettingCategory.Branding, "brand.darkLogoUrl", null, isPublic: true),
                Setting(SettingCategory.Branding, "brand.faviconUrl", null, isPublic: true),
                Setting(SettingCategory.Branding, "brand.primaryColor", "#1E3A5F", isPublic: true),
                Setting(SettingCategory.Branding, "brand.accentColor", "#E63329", isPublic: true),
                Setting(SettingCategory.Notifications, "notify.feeReminders", "true"),
                Setting(SettingCategory.Notifications, "notify.leaveRequests", "true"),
                Setting(SettingCategory.Notifications, "notify.lowAttendance", "false"),
                Setting(SettingCategory.Notifications, "notify.weeklyDigest", "true"));

            context.AppSettings.AddRange(SeoSettingDefaults(Setting));
        }

        /// <summary>
        /// Per-page SEO title/description overrides for the public marketing site — the
        /// values already hardcoded as fallbacks in each page's &lt;Seo&gt; call, just also
        /// editable from Admin Settings without a deploy. Shared between the fresh-seed
        /// path above and EnsureSeoSettingsAsync's backfill for already-seeded databases.
        /// </summary>
        private static AppSetting[] SeoSettingDefaults(Func<SettingCategory, string, string?, bool, AppSetting> setting) =>
        [
            setting(SettingCategory.Seo, "seo.home.title", "Online Coaching Software & Academy Management | Meet to Manage", true),
            setting(SettingCategory.Seo, "seo.home.description", "Run live classes, automate fee collection, manage admissions and keep parents updated in one app. Built for tuition, abacus and phonics centres. Book a free demo.", true),
            setting(SettingCategory.Seo, "seo.pricing.title", "Pricing: Academy Management Software Plans | Meet to Manage", true),
            setting(SettingCategory.Seo, "seo.pricing.description", "One simple price per academy with live classes, admissions, automatic fee collection and a parent app included. Pay monthly or yearly. Book a free demo.", true),
            setting(SettingCategory.Seo, "seo.store.title", "Live Online Courses & Free Demo Classes | Meet to Manage", true),
            setting(SettingCategory.Seo, "seo.store.description", "Browse live online courses and book a free demo class in minutes. No account needed. Meet the teacher and try the live classroom before you enrol.", true),
            setting(SettingCategory.Seo, "seo.demo.title", "Book a Free Live Demo Class | Meet to Manage", true),
            setting(SettingCategory.Seo, "seo.demo.description", "Book a free live demo class and see how lessons run in the Meet to Manage virtual classroom, with whiteboard, quizzes and recordings. No account needed.", true),
            setting(SettingCategory.Seo, "seo.getStarted.title", "Book a Free Platform Demo for Your Academy | Meet to Manage", true),
            setting(SettingCategory.Seo, "seo.getStarted.description", "See live classes, admissions, fee collection and the parent app working together for your academy or coaching centre. Book a free 30-minute demo today.", true),
            setting(SettingCategory.Seo, "seo.blog.title", "Academy Growth & Management Blog | Meet to Manage", true),
            setting(SettingCategory.Seo, "seo.blog.description", "Practical guides for coaching centres and online academies on admissions, fee collection, scheduling, parent communication and student retention.", true),
            // Website analytics tag IDs, loaded by the public marketing pages only. Blank = off.
            setting(SettingCategory.Analytics, "analytics.gaMeasurementId", "", true),
            setting(SettingCategory.Analytics, "analytics.gtmContainerId", "", true),
            setting(SettingCategory.Analytics, "analytics.metaPixelId", "", true),
        ];

        /// <summary>
        /// Backfills the SEO settings above into a database seeded before they existed
        /// (SeedSettingsAsync only ever creates rows once, on a completely empty table).
        /// Per-key existence check, unlike a whole-table AnyAsync guard, since some
        /// installs may already have unrelated settings rows.
        /// </summary>
        private static async Task EnsureSeoSettingsAsync(MeetToManageDbContext context)
        {
            AppSetting Setting(SettingCategory category, string key, string? value, bool isPublic) =>
                new() { Category = category, Key = key, Value = value, IsPublic = isPublic };

            var existingKeys = await context.AppSettings
                .Where(s => s.Key.StartsWith("seo.") || s.Key.StartsWith("analytics."))
                .Select(s => s.Key)
                .ToListAsync();

            // A fresh tenant's base seed is still tracked and not yet committed.
            // Database queries alone cannot see those keys.
            existingKeys.AddRange(context.AppSettings.Local.Where(s => !s.IsDeleted).Select(s => s.Key));
            var missing = SeoSettingDefaults(Setting).Where(s => !existingKeys.Contains(s.Key));
            context.AppSettings.AddRange(missing);
        }

        /// <summary>
        /// The 12 built-in permission modules as real PermissionModuleDefinition rows (IsSystem
        /// = true, Key matching the PermissionModule enum's own name), so the Roles &amp;
        /// Permissions screen's module list is entirely DB-driven — an Admin-defined custom
        /// module sits in the same table alongside these, not a separate hardcoded list.
        /// Insert-if-absent only: never touches a row an Admin might have (in principle)
        /// already renamed, and never touches custom modules.
        /// </summary>
        private static async Task SeedPermissionModulesAsync(MeetToManageDbContext context)
        {
            (PermissionModule Module, string Label)[] builtIns =
            [
                (PermissionModule.UserManagement, "User Management"),
                (PermissionModule.CourseBatchManagement, "Courses & Batches"),
                (PermissionModule.SessionCalendarManagement, "Sessions & Calendar"),
                (PermissionModule.ContentAccessManagement, "Content & Resources"),
                (PermissionModule.BillingFinance, "Billing & Finance"),
                (PermissionModule.Payouts, "Payouts"),
                (PermissionModule.ReportsAnalytics, "Reports & Analytics"),
                (PermissionModule.Admission, "Admission"),
                (PermissionModule.LeaveManagement, "Leave Management"),
                (PermissionModule.Communication, "Communication"),
                (PermissionModule.Settings, "Settings"),
                (PermissionModule.SystemMonitoring, "Server Monitoring"),
                (PermissionModule.ClassSessionLogs, "Class Session Logs"),
                (PermissionModule.SupportTickets, "Support Tickets"),
                (PermissionModule.LearningPlugins, "Learning Plugins"),
            ];

            // Marketing was briefly seeded here; it's no longer grantable — the marketing console is
            // gated on the Marketing role, not a module — so drop its row from Roles & Permissions.
            var retiredMarketing = await context.PermissionModuleDefinitions
                .Where(m => m.IsSystem && m.Key == nameof(PermissionModule.Marketing))
                .ToListAsync();
            context.PermissionModuleDefinitions.RemoveRange(retiredMarketing);

            var existingKeys = await context.PermissionModuleDefinitions
                .Select(m => m.Key)
                .ToListAsync();
            var existingKeySet = existingKeys.ToHashSet(StringComparer.OrdinalIgnoreCase);

            for (var i = 0; i < builtIns.Length; i++)
            {
                var (module, label) = builtIns[i];
                var key = module.ToString();
                if (existingKeySet.Contains(key))
                {
                    continue;
                }

                context.PermissionModuleDefinitions.Add(new PermissionModuleDefinition
                {
                    Key = key,
                    Label = label,
                    IsSystem = true,
                    SortOrder = i,
                });
            }
        }

        private static async Task SeedRolesAsync(MeetToManageDbContext context)
        {
            // System roles mirror the platform's portals so the Roles & Permissions
            // screen ships with a ready-to-assign preset per persona. Reconciled on
            // every start (insert-if-absent + retire renamed/obsolete system roles),
            // never clobbering admin-created custom roles or hand-edited matrices.
            var desired = SystemRoleSeeds();
            var desiredNames = desired.Select(d => d.Name).ToHashSet();

            var existing = await context.RoleDefinitions
                .Include(r => r.Permissions)
                .ToListAsync();
            var existingByName = existing.ToDictionary(r => r.Name);

            foreach (var seed in desired)
            {
                if (existingByName.TryGetValue(seed.Name, out var current))
                {
                    // Backfill the default landing route on roles seeded before the
                    // column existed; leave the permission matrix the admin may have edited.
                    if (string.IsNullOrWhiteSpace(current.DefaultRoute))
                    {
                        current.DefaultRoute = seed.DefaultRoute;
                    }

                    // Keep system roles' display name/description in sync with the seed
                    // (e.g. the Sub Admin → Parent Relationship Manager rename).
                    if (current.IsSystem)
                    {
                        current.DisplayName = seed.DisplayName;
                        current.Description = seed.Description;
                    }

                    continue;
                }

                context.RoleDefinitions.Add(new RoleDefinition
                {
                    Name = seed.Name,
                    DisplayName = seed.DisplayName,
                    Description = seed.Description,
                    DefaultRoute = seed.DefaultRoute,
                    IsSystem = true,
                    Permissions = seed.Permissions.Select(p => new RolePermission
                    {
                        Module = p.Module,
                        CanView = p.CanView,
                        CanCreate = p.CanCreate,
                        CanEdit = p.CanEdit,
                        CanDelete = p.CanDelete,
                        CanApprove = p.CanApprove,
                    }).ToList(),
                });
            }

            // Retire obsolete system roles (e.g. the old "academic-coordinator",
            // replaced by "coordinator"). Clear any user assignment first so the
            // Restrict FK doesn't block the delete; the user's own permission grants
            // are untouched, only the named-role pointer is reset.
            var obsolete = existing.Where(r => r.IsSystem && !desiredNames.Contains(r.Name)).ToList();
            foreach (var role in obsolete)
            {
                var assignedUsers = await context.Users
                    .Where(u => u.RoleDefinitionId == role.Id)
                    .ToListAsync();
                foreach (var user in assignedUsers)
                {
                    user.RoleDefinitionId = null;
                }

                context.RolePermissions.RemoveRange(role.Permissions);
                context.RoleDefinitions.Remove(role);
            }
        }

        /// <summary>
        /// Additive-only upgrade for system roles seeded before a given module was part
        /// of their default grant (e.g. Admission gaining Billing &amp; Finance for cash
        /// confirmation). Only inserts a module row the role doesn't already have — an
        /// admin who has since edited/removed that module's grant is never overwritten.
        /// </summary>
        private static async Task BackfillSystemRolePermissionsAsync(MeetToManageDbContext context)
        {
            var additions = RequiredSystemRolePermissions.All;

            var roleNames = additions.Select(a => a.RoleName).Distinct().ToList();
            var roles = await context.RoleDefinitions
                .Include(r => r.Permissions)
                .Where(r => roleNames.Contains(r.Name))
                .ToListAsync();

            // Sub Admin personas (Academic Coordinator, Management, ...) don't read this
            // RoleDefinition live — LoadPermissionClaimsAsync resolves every Sub Admin's
            // access from their own SubAdminPermission rows, a snapshot copied in once when
            // the preset was assigned (deliberately editable per-person after that; see
            // AuthService.LoadPermissionClaimsAsync's own comment). Fixing the shared preset
            // above does nothing for someone who was already assigned it before the fix
            // shipped — confirmed the actual reason a Management-role test account kept
            // 403ing on GET /api/courses even after this grant existed on the "management"
            // RoleDefinition. Preloaded once for every role in `additions`, even non-Sub-Admin
            // ones (teacher/parent/admission), where this query simply returns nothing since
            // no user is both that role's assignee and UserRole.SubAdmin.
            // A Sub Admin with no role assigned at all lands on the Relationship Manager portal
            // (MenuService.ResolvePortalAsync), so it gets that preset's required grants too --
            // otherwise an older RM account created before role presets existed never heals.
            var roleIds = roles.Select(r => r.Id).ToList();
            var relationshipManagerRoleId = roles.FirstOrDefault(r => r.Name == "sub-admin")?.Id;
            var subAdminUserIds = (await context.Users
                    .Where(u => u.Role == UserRole.SubAdmin
                                && (u.RoleDefinitionId == null || roleIds.Contains(u.RoleDefinitionId.Value)))
                    .Select(u => new { u.Id, u.RoleDefinitionId })
                    .ToListAsync())
                .Select(u => new { u.Id, RoleDefinitionId = u.RoleDefinitionId ?? relationshipManagerRoleId })
                .Where(u => u.RoleDefinitionId.HasValue)
                .ToList();
            var existingSubAdminGrants = await context.SubAdminPermissions
                .Where(p => subAdminUserIds.Select(u => u.Id).Contains(p.UserId))
                .ToListAsync();

            foreach (var (roleName, module, view, create, edit, delete, approve) in additions)
            {
                var role = roles.FirstOrDefault(r => r.Name == roleName);
                if (role is null)
                {
                    continue;
                }

                var existing = role.Permissions.FirstOrDefault(p => p.Module == module.ToString());
                if (existing is null)
                {
                    context.RolePermissions.Add(new RolePermission
                    {
                        RoleDefinitionId = role.Id,
                        Module = module.ToString(),
                        CanView = view,
                        CanCreate = create,
                        CanEdit = edit,
                        CanDelete = delete,
                        CanApprove = approve,
                    });
                }
                else
                {
                    // A row already existing here isn't proof this addition already landed — the
                    // Permissions screen saves its whole matrix on every edit (RoleService.UpdateAsync),
                    // so an admin saving that role for an unrelated reason, without this module's box
                    // checked, creates exactly this row with every flag false. Skipping whenever *a*
                    // row exists (the previous check) meant that row permanently blocked this addition
                    // from ever taking effect — confirmed live: Management kept 403ing on GET
                    // /api/courses after this grant shipped, because a prior Permissions save had
                    // already created a CanView=false row for it. OR-in only the flags this addition
                    // asks for, so it can't revoke something an admin deliberately granted elsewhere.
                    existing.CanView = existing.CanView || view;
                    existing.CanCreate = existing.CanCreate || create;
                    existing.CanEdit = existing.CanEdit || edit;
                    existing.CanDelete = existing.CanDelete || delete;
                    existing.CanApprove = existing.CanApprove || approve;
                }

                foreach (var userId in subAdminUserIds.Where(u => u.RoleDefinitionId == role.Id).Select(u => u.Id))
                {
                    var grant = existingSubAdminGrants.FirstOrDefault(p => p.UserId == userId && p.Module == module.ToString());
                    if (grant is null)
                    {
                        grant = new SubAdminPermission
                        {
                            UserId = userId,
                            Module = module.ToString(),
                            CanView = view,
                            CanCreate = create,
                            CanEdit = edit,
                            CanDelete = delete,
                            CanApprove = approve,
                        };
                        context.SubAdminPermissions.Add(grant);
                        // existingSubAdminGrants is a plain preloaded list (no EF fixup, unlike
                        // role.Permissions above), so record the new row here too — otherwise a
                        // (role, module) pair listed twice in `additions` inserts it twice and
                        // startup dies on ix_sub_admin_permissions_user_id_module (seen live on
                        // a database that had never had the sub-admin SupportTickets grant).
                        existingSubAdminGrants.Add(grant);
                    }
                    else
                    {
                        grant.CanView = grant.CanView || view;
                        grant.CanCreate = grant.CanCreate || create;
                        grant.CanEdit = grant.CanEdit || edit;
                        grant.CanDelete = grant.CanDelete || delete;
                        grant.CanApprove = grant.CanApprove || approve;
                    }
                }
            }
        }

        private static IReadOnlyList<(string Name, string DisplayName, string Description, string DefaultRoute, PermissionDto[] Permissions)> SystemRoleSeeds()
        {
            PermissionDto Grant(PermissionModule module, bool view = false, bool create = false, bool edit = false, bool delete = false, bool approve = false) =>
                new() { Module = module.ToString(), CanView = view, CanCreate = create, CanEdit = edit, CanDelete = delete, CanApprove = approve };

            PermissionDto[] AllModulesFull() =>
                Enum.GetValues<PermissionModule>()
                    .Select(m => Grant(m, view: true, create: true, edit: true, delete: true, approve: true))
                    .ToArray();

            return
            [
                ("admin", "Admin", "Full access across every module.", "/admin", AllModulesFull()),
                ("teacher", "Teacher", "Class delivery: own schedule, content and leave.", "/teacher",
                [
                    Grant(PermissionModule.SessionCalendarManagement, view: true),
                    Grant(PermissionModule.ContentAccessManagement, view: true),
                    Grant(PermissionModule.LeaveManagement, view: true),
                    Grant(PermissionModule.Payouts, view: true),
                ]),
                ("parent", "Parent", "Family account holder; managed through the parent portal.", "/parent",
                [
                    Grant(PermissionModule.SessionCalendarManagement, view: true),
                    Grant(PermissionModule.ContentAccessManagement, view: true),
                    Grant(PermissionModule.BillingFinance, view: true),
                    Grant(PermissionModule.Communication, view: true),
                ]),
                ("sub-admin", "Parent Relationship Manager", "Parent relationship management account; grant modules as needed.", "/subadmin", []),
                ("admission", "Admission", "Demo-to-enrollment pipeline and lead follow-up.", "/admission",
                [
                    Grant(PermissionModule.Admission, view: true, create: true, edit: true, delete: true, approve: true),
                    Grant(PermissionModule.UserManagement, view: true),
                    Grant(PermissionModule.ReportsAnalytics, view: true),
                    // Payment Tracking + cash confirmation: Approve gates the "confirm collected" action itself.
                    Grant(PermissionModule.BillingFinance, view: true, edit: true, approve: true),
                ]),
                ("coordinator", "Coordinator", "Scheduling and calendar coordination with leave approval.", "/coordinator",
                [
                    Grant(PermissionModule.SessionCalendarManagement, view: true, create: true, edit: true),
                    Grant(PermissionModule.LeaveManagement, view: true, approve: true),
                    Grant(PermissionModule.UserManagement, view: true),
                    Grant(PermissionModule.CourseBatchManagement, view: true),
                ]),
                ("management", "Management", "Read-only executive dashboards and reports.", "/management",
                [
                    Grant(PermissionModule.ReportsAnalytics, view: true),
                    // /management/revenue's course-wise breakdown reads GET /api/courses,
                    // which is gated on this module, not ReportsAnalytics — without it the
                    // page's own API call 403'd and silently rendered "No records found,
                    // ₹0 total" instead of the real figures shown by the chart above it.
                    Grant(PermissionModule.CourseBatchManagement, view: true),
                ]),
                // Founder Dashboard = Management Dashboard + Admin Dashboard on one login (renamed
                // from "Admin & Management" 2026-09-22; the role Name/route are unchanged so no one
                // already assigned it is disturbed). Its menu (the "executive" portal, see
                // EnsureExecutiveMenuAsync) shows exactly the items whose module the role is
                // granted, so what it sees is edited on the Roles & Permissions screen, not in
                // code. Seeded with every module; trim it there for a narrower persona.
                ("admin-management", "Founder Dashboard", "Complete visibility and control — every Admin permission plus Management's business view, in one dashboard.", "/executive", AllModulesFull()),
                ("student", "Student", "Learner experience surfaced through the parent account.", "/student", []),
            ];
        }

        /// <summary>
        /// Removes menu items retired after the initial seed (the seed early-returns once
        /// any menu exists, so removals need their own idempotent pass). Drops the
        /// Coordinator "Scheduling" screen — the coordinator role is monitor-only — and the
        /// Teacher "Live Classroom" item, which hardcoded a demo-only mock session id
        /// ("/teacher/live/s-1") that always 404s in real API mode; "Start Class" on My
        /// Classes is the one entry point that actually knows which session/room to join.
        /// </summary>
        private static async Task RemoveRetiredMenusAsync(MeetToManageDbContext context)
        {
            // "/executive/overview" (ManagementDashboard) was merged into the "/executive" index
            // page (FounderDashboard) 2026-09-22 — the sidebar item is retired the same way as any
            // other dropped screen; the route itself still redirects (see App.tsx) for anyone with
            // the old link bookmarked.
            // "/admin/demo-requests" and "/admin/blog-posts" moved to the separate marketing console
            // (/marketing, Marketing role only) — marketing-site admin isn't the academy's business.
            var retiredPaths = new[] { "/coordinator/scheduling", "/teacher/live/s-1", "/executive/overview", "/admin/demo-requests", "/admin/blog-posts" };
            var stale = await context.MenuItems.Where(m => retiredPaths.Contains(m.Path)).ToListAsync();
            if (stale.Count > 0)
            {
                context.MenuItems.RemoveRange(stale);
            }
        }

        /// <summary>
        /// One-time relabel: the "/executive" dashboard menu item was seeded as "Overall
        /// Dashboard" before this persona was renamed "Founder Dashboard" (see SystemRoleSeeds'
        /// "admin-management" entry and EnsureExecutiveMenuAsync). SeedRolesAsync's own
        /// DisplayName sync doesn't reach MenuItem rows, so this exists purely to carry that
        /// rename onto an already-seeded database. Only touches a row still carrying the old
        /// default label, so a title an admin already customised via Menu Manager is left alone.
        /// </summary>
        private static async Task RelabelExecutiveDashboardMenuAsync(MeetToManageDbContext context)
        {
            var item = await context.MenuItems.FirstOrDefaultAsync(m => m.Portal == "executive" && m.Path == "/executive");
            if (item is not null && item.Label == "Overall Dashboard")
            {
                item.Label = "Founder Dashboard";
            }
        }

        /// <summary>
        /// One-time relabel: the teacher's "/teacher/payout" menu item was seeded as "My Payout"
        /// before the client asked for it to read "My Earnings" (the batch-wise breakdown is the
        /// same page, PayoutsController.MineSummary just added a new endpoint it now also calls).
        /// Only touches a row still carrying the old default label, so a title a teacher's admin
        /// already customised via Menu Manager is left alone.
        /// </summary>
        private static async Task RelabelTeacherPayoutMenuAsync(MeetToManageDbContext context)
        {
            var item = await context.MenuItems.FirstOrDefaultAsync(m => m.Portal == "teacher" && m.Path == "/teacher/payout");
            if (item is not null && item.Label == "My Payout")
            {
                item.Label = "My Earnings";
            }
        }

        /// <summary>
        /// (portal, section, label, path, lucide icon, required module); orders derive from
        /// array position. Shared by the first-boot seed and the existing-database backfill
        /// so the module mapping lives in exactly one place. A null module means the item is
        /// always visible (dashboards and other mandatory, non-delegable actions); Admin
        /// bypasses gating entirely regardless of what's set here.
        /// </summary>
        private static (string Portal, string? Section, string Label, string Path, string Icon, string? RequiredModule)[] MenuSeedItems() =>
        [
            ("admin", null, "Dashboard", "/admin", "LayoutDashboard", null),
            ("admin", "Academics", "Courses", "/admin/courses", "BookOpen", PermissionModule.CourseBatchManagement.ToString()),
            ("admin", "Academics", "Departments", "/admin/departments", "Building2", PermissionModule.CourseBatchManagement.ToString()),
            ("admin", "Academics", "Batches", "/admin/batches", "Layers", PermissionModule.CourseBatchManagement.ToString()),
            ("admin", "Academics", "Academic Calendar", "/admin/calendar", "CalendarDays", PermissionModule.SessionCalendarManagement.ToString()),
            ("admin", "Academics", "Sessions", "/admin/sessions", "CalendarClock", PermissionModule.SessionCalendarManagement.ToString()),
            ("admin", "Academics", "Recordings", "/admin/recordings", "Video", PermissionModule.SessionCalendarManagement.ToString()),
            ("admin", "Academics", "Quiz Bank", "/admin/quiz-bank", "Sparkles", PermissionModule.CourseBatchManagement.ToString()),
            ("admin", "Academics", "Homework & Tests", "/admin/homework", "BookOpenCheck", PermissionModule.CourseBatchManagement.ToString()),
            ("admin", "Academics", "Certificates", "/admin/certificates", "Award", PermissionModule.CourseBatchManagement.ToString()),
            ("admin", "Academics", "Batch Waitlist", "/admin/waitlist", "ListOrdered", PermissionModule.Admission.ToString()),
            ("admin", "People", "Users", "/admin/users", "Users", PermissionModule.UserManagement.ToString()),
            ("admin", "People", "Roles & Permissions", "/admin/permissions", "ShieldCheck", PermissionModule.UserManagement.ToString()),
            ("admin", "People", "Enrollment Review", "/admin/enrollments", "ClipboardCheck", PermissionModule.Admission.ToString()),
            ("admin", "People", "Store Inquiries", "/admin/store-inquiries", "ShoppingBag", PermissionModule.Admission.ToString()),
            ("admin", "People", "Parent Feedback", "/admin/parent-feedback", "Star", PermissionModule.Admission.ToString()),
            ("admin", "People", "Parent Tickets", "/admin/support-tickets", "LifeBuoy", PermissionModule.SupportTickets.ToString()),
            ("admin", "People", "Leave Management", "/admin/leave", "CalendarOff", PermissionModule.LeaveManagement.ToString()),
            ("admin", "People", "Staff Leave", "/admin/staff-leave", "CalendarOff", PermissionModule.UserManagement.ToString()),
            ("admin", "People", "Teacher Availability", "/admin/availability", "CalendarRange", PermissionModule.SessionCalendarManagement.ToString()),
            ("admin", "Content", "Content & Resources", "/admin/resources", "FolderOpen", PermissionModule.ContentAccessManagement.ToString()),
            ("admin", "Finance", "Billing & Finance", "/admin/billing", "Receipt", PermissionModule.BillingFinance.ToString()),
            ("admin", "Finance", "Packages & Subscriptions", "/admin/packages", "CreditCard", PermissionModule.BillingFinance.ToString()),
            ("admin", "Finance", "Payment Gateway Mapping", "/admin/payment-mapping", "Landmark", PermissionModule.BillingFinance.ToString()),
            ("admin", "Finance", "Teacher Payouts", "/admin/payouts", "Wallet", PermissionModule.Payouts.ToString()),
            ("admin", "Finance", "Payout Approvals", "/admin/payout-approvals", "ClipboardCheck", PermissionModule.Payouts.ToString()),
            ("admin", "Finance", "Fee Suspension", "/admin/fee-suspension", "Ban", PermissionModule.BillingFinance.ToString()),
            ("admin", "Finance", "Discounts", "/admin/discounts", "Percent", PermissionModule.BillingFinance.ToString()),
            ("admin", "Finance", "My Subscription", "/admin/subscription", "Gauge", null),
            ("admin", "Insights", "Reports & Analytics", "/admin/reports", "BarChart3", PermissionModule.ReportsAnalytics.ToString()),
            ("admin", "Insights", "AI Insights", "/admin/ai-insights", "Sparkles", PermissionModule.ReportsAnalytics.ToString()),
            ("admin", "Insights", "Mito Insights", "/admin/mito-insights", "Sparkles", PermissionModule.ReportsAnalytics.ToString()),
            ("admin", "Insights", "Bulk Email", "/admin/bulk-email", "Mail", PermissionModule.Communication.ToString()),
            ("admin", "Insights", "Bulk Email History", "/admin/bulk-email/history", "History", PermissionModule.Communication.ToString()),
            ("admin", "Insights", "Email Templates", "/admin/email-templates", "FileText", PermissionModule.Communication.ToString()),
            ("admin", "Insights", "Progress Reports", "/admin/progress-reports", "ScrollText", PermissionModule.Communication.ToString()),
            ("admin", "Insights", "Doubt Chatbot", "/admin/chatbot", "MessageCircleQuestion", PermissionModule.Communication.ToString()),
            ("admin", "System", "Settings & Branding", "/admin/settings", "Settings", PermissionModule.Settings.ToString()),
            ("admin", "System", "Raise Ticket to IT", "/admin/it-tickets", "LifeBuoy", null),
            ("teacher", null, "Dashboard", "/teacher", "LayoutDashboard", null),
            ("teacher", "Teaching", "My Classes", "/teacher/classes", "CalendarClock", PermissionModule.SessionCalendarManagement.ToString()),
            ("teacher", "Teaching", "Attendance & Records", "/teacher/attendance", "ClipboardList", PermissionModule.SessionCalendarManagement.ToString()),
            ("teacher", "Teaching", "Homework & Tests", "/teacher/homework", "BookOpenCheck", PermissionModule.SessionCalendarManagement.ToString()),
            ("teacher", "Teaching", "Mito Review", "/teacher/mito-review", "Sparkles", PermissionModule.SessionCalendarManagement.ToString()),
            ("teacher", "Teaching", "Recordings", "/teacher/recordings", "Video", PermissionModule.SessionCalendarManagement.ToString()),
            ("teacher", "Teaching", "Demo Feedback", "/teacher/demo-feedback", "ClipboardCheck", PermissionModule.SessionCalendarManagement.ToString()),
            ("teacher", "Teaching", "Student Doubts", "/teacher/doubts", "MessageCircleQuestion", PermissionModule.Communication.ToString()),
            ("teacher", "My Account", "Leave Management", "/teacher/leave", "CalendarOff", PermissionModule.LeaveManagement.ToString()),
            ("teacher", "My Account", "My Earnings", "/teacher/payout", "Banknote", PermissionModule.Payouts.ToString()),
            ("teacher", "My Account", "Resources", "/teacher/resources", "FolderOpen", PermissionModule.ContentAccessManagement.ToString()),
            ("parent", null, "Dashboard", "/parent", "LayoutDashboard", null),
            ("parent", "Learning", "Schedule & Live Class", "/parent/schedule", "CalendarClock", PermissionModule.SessionCalendarManagement.ToString()),
            ("parent", "Learning", "Homework & Tests", "/parent/homework", "BookOpenCheck", PermissionModule.SessionCalendarManagement.ToString()),
            ("parent", "Learning", "Certificates", "/parent/certificates", "Award", null),
            ("parent", "Learning", "Resources", "/parent/resources", "FolderOpen", PermissionModule.ContentAccessManagement.ToString()),
            ("parent", "Learning", "Recordings", "/parent/recordings", "Video", PermissionModule.ContentAccessManagement.ToString()),
            ("parent", "Learning", "Student View", "/student", "Sparkles", null),
            ("parent", "Account", "Payments & Billing", "/parent/billing", "CreditCard", PermissionModule.BillingFinance.ToString()),
            ("parent", "Account", "Notifications & Reports", "/parent/notifications", "Bell", PermissionModule.Communication.ToString()),
            ("parent", "Account", "Help & Support", "/parent/support", "LifeBuoy", null),
            ("parent", "Account", "Add Child", "/parent/add-child", "UserPlus", null),
            ("subadmin", null, "Dashboard", "/subadmin", "LayoutDashboard", null),
            ("subadmin", "Access", "My Permissions", "/subadmin/permissions", "ShieldCheck", null),
            ("subadmin", "Access", "Integrations", "/subadmin/integrations", "Plug", PermissionModule.Settings.ToString()),
            ("subadmin", "Delegated Work", "Batches", "/subadmin/batches", "Layers", PermissionModule.CourseBatchManagement.ToString()),
            ("subadmin", "Delegated Work", "Academic Calendar", "/subadmin/calendar", "CalendarDays", PermissionModule.SessionCalendarManagement.ToString()),
            ("subadmin", "Delegated Work", "Sessions", "/subadmin/sessions", "CalendarClock", PermissionModule.SessionCalendarManagement.ToString()),
            ("subadmin", "Delegated Work", "Users", "/subadmin/users", "Users", PermissionModule.UserManagement.ToString()),
            ("subadmin", "Delegated Work", "Parent Tickets", "/subadmin/support-tickets", "LifeBuoy", PermissionModule.SupportTickets.ToString()),
            ("subadmin", "Delegated Work", "Assigned Reports", "/subadmin/reports", "BarChart3", PermissionModule.ReportsAnalytics.ToString()),
            ("subadmin", "Delegated Work", "Audit Log", "/subadmin/audit-log", "History", null),
            ("subadmin", "Delegated Work", "My Leave", "/subadmin/my-leave", "CalendarOff", null),
            ("admission", null, "Dashboard", "/admission", "LayoutDashboard", null),
            ("admission", "Pipeline", "Demo Scheduling", "/admission/demo-scheduling", "CalendarClock", PermissionModule.Admission.ToString()),
            ("admission", "Pipeline", "Teacher Assignment", "/admission/demo-teacher-assignment", "UserCog", PermissionModule.Admission.ToString()),
            ("admission", "Pipeline", "Demo Feedback", "/admission/demo-feedback", "ClipboardCheck", PermissionModule.Admission.ToString()),
            ("admission", "Pipeline", "Conversion Board", "/admission/conversion", "KanbanSquare", PermissionModule.Admission.ToString()),
            ("admission", "Pipeline", "Batch Waitlist", "/admission/waitlist", "ListOrdered", PermissionModule.Admission.ToString()),
            ("admission", "Pipeline", "Academic Calendar", "/admission/calendar", "CalendarDays", PermissionModule.SessionCalendarManagement.ToString()),
            ("admission", "Pipeline", "Sessions", "/admission/sessions", "CalendarClock", PermissionModule.SessionCalendarManagement.ToString()),
            ("admission", "CRM", "Leads & Parents", "/admission/leads", "UserSearch", PermissionModule.Admission.ToString()),
            ("admission", "CRM", "Payment Tracking", "/admission/payments", "Link2", PermissionModule.BillingFinance.ToString()),
            ("admission", "Insights", "Reports", "/admission/reports", "BarChart3", PermissionModule.ReportsAnalytics.ToString()),
            ("admission", "Insights", "My Leave", "/admission/my-leave", "CalendarOff", null),
            ("admission", "Insights", "Parent Feedback", "/admission/parent-feedback", "Star", PermissionModule.Admission.ToString()),
            ("coordinator", null, "Dashboard", "/coordinator", "LayoutDashboard", null),
            ("coordinator", "Monitoring", "Academic Calendar", "/coordinator/calendar", "CalendarDays", PermissionModule.SessionCalendarManagement.ToString()),
            ("coordinator", "Monitoring", "Teacher Availability", "/coordinator/availability", "CalendarRange", PermissionModule.SessionCalendarManagement.ToString()),
            ("coordinator", "Monitoring", "Sessions", "/coordinator/sessions", "CalendarClock", PermissionModule.SessionCalendarManagement.ToString()),
            ("coordinator", "Monitoring", "My Leave", "/coordinator/my-leave", "CalendarOff", null),
            ("coordinator", "Monitoring", "Recordings", "/coordinator/recordings", "Video", PermissionModule.SessionCalendarManagement.ToString()),
            ("management", null, "Executive Overview", "/management", "LayoutDashboard", null),
            ("management", "Performance", "Revenue & Courses", "/management/revenue", "TrendingUp", PermissionModule.ReportsAnalytics.ToString()),
            ("management", "Performance", "Teacher & Batch Performance", "/management/performance", "Gauge", PermissionModule.ReportsAnalytics.ToString()),
            ("management", "Performance", "Academic Calendar", "/management/calendar", "CalendarDays", PermissionModule.SessionCalendarManagement.ToString()),
            ("management", "Performance", "Sessions", "/management/sessions", "CalendarClock", PermissionModule.SessionCalendarManagement.ToString()),
            ("management", "Performance", "Recordings", "/management/recordings", "Video", PermissionModule.SessionCalendarManagement.ToString()),
            ("management", "Performance", "Payout Approvals", "/management/payout-approvals", "ClipboardCheck", PermissionModule.Payouts.ToString()),
            ("management", "Performance", "My Leave", "/management/my-leave", "CalendarOff", null),
            ("management", "Insights", "Reports", "/management/reports", "FileBarChart", PermissionModule.ReportsAnalytics.ToString()),
            ("student", null, "My Learning", "/student", "Sparkles", null),
        ];

        /// <summary>
        /// Additive-only upgrade for menu items seeded before they carried a module gate:
        /// sets RequiredModule from the canonical mapping above, but only where it's still
        /// null — an admin who has since cleared or repointed an item's gate is never
        /// overwritten. New (portal, path) rows found here that don't exist yet are ignored;
        /// item creation is SeedMenusAsync's job, this only patches gating on existing rows.
        /// </summary>
        private static async Task BackfillMenuRequiredModulesAsync(MeetToManageDbContext context)
        {
            var existing = await context.MenuItems.ToListAsync();
            foreach (var (portal, _, _, path, _, requiredModule) in MenuSeedItems())
            {
                if (requiredModule is null)
                {
                    continue;
                }

                var item = existing.FirstOrDefault(m => m.Portal == portal && m.Path == path);
                if (item is not null && item.RequiredModule is null)
                {
                    item.RequiredModule = requiredModule;
                }
            }
        }

        /// <summary>
        /// Inserts the Sub Admin "Integrations" menu item into a database that was seeded
        /// before this screen existed (SeedMenusAsync only ever creates rows once). Placed
        /// right after "My Permissions" in the "Access" section, nudging Reports/Audit Log
        /// down a slot so nothing collides.
        /// </summary>
        private static async Task EnsureSubAdminIntegrationsMenuAsync(MeetToManageDbContext context)
        {
            const string path = "/subadmin/integrations";
            // On a fresh database SeedMenusAsync has already queued this row in the change
            // tracker (nothing is saved until the single SaveChangesAsync at the end), so a
            // database-only check would insert it twice (23505 on ix_menu_items_portal_path).
            if (context.MenuItems.Local.Any(m => m.Portal == "subadmin" && m.Path == path) ||
                await context.MenuItems.AnyAsync(m => m.Portal == "subadmin" && m.Path == path))
            {
                return;
            }

            var delegatedWork = await context.MenuItems
                .Where(m => m.Portal == "subadmin" && m.Section == "Delegated Work")
                .ToListAsync();
            foreach (var item in delegatedWork)
            {
                item.SortOrder += 1;
            }

            context.MenuItems.Add(new MenuItem
            {
                Portal = "subadmin",
                Section = "Access",
                SectionOrder = 1,
                Label = "Integrations",
                Path = path,
                Icon = "Plug",
                SortOrder = 1,
                IsActive = true,
                RequiredModule = PermissionModule.Settings.ToString(),
            });
        }

        /// <summary>
        /// Inserts the Sub Admin "Batches" and "Users" menu items into a database that was
        /// seeded before this baseline Relationship Manager access existed (SeedMenusAsync
        /// only ever creates rows once). Placed ahead of "Assigned Reports" in "Delegated
        /// Work", nudging Reports/Audit Log down two slots.
        /// </summary>
        private static async Task EnsureSubAdminBatchesAndUsersMenusAsync(MeetToManageDbContext context)
        {
            const string batchesPath = "/subadmin/batches";
            const string usersPath = "/subadmin/users";
            var alreadyHasBatches = context.MenuItems.Local.Any(m => m.Portal == "subadmin" && m.Path == batchesPath) ||
                await context.MenuItems.AnyAsync(m => m.Portal == "subadmin" && m.Path == batchesPath);
            var alreadyHasUsers = context.MenuItems.Local.Any(m => m.Portal == "subadmin" && m.Path == usersPath) ||
                await context.MenuItems.AnyAsync(m => m.Portal == "subadmin" && m.Path == usersPath);
            if (alreadyHasBatches && alreadyHasUsers)
            {
                return;
            }

            var delegatedWork = await context.MenuItems
                .Where(m => m.Portal == "subadmin" && m.Section == "Delegated Work")
                .ToListAsync();
            foreach (var item in delegatedWork)
            {
                item.SortOrder += 2;
            }

            if (!alreadyHasBatches)
            {
                context.MenuItems.Add(new MenuItem
                {
                    Portal = "subadmin",
                    Section = "Delegated Work",
                    SectionOrder = delegatedWork.FirstOrDefault()?.SectionOrder ?? 0,
                    Label = "Batches",
                    Path = batchesPath,
                    Icon = "Layers",
                    SortOrder = 0,
                    IsActive = true,
                    RequiredModule = PermissionModule.CourseBatchManagement.ToString(),
                });
            }

            if (!alreadyHasUsers)
            {
                context.MenuItems.Add(new MenuItem
                {
                    Portal = "subadmin",
                    Section = "Delegated Work",
                    SectionOrder = delegatedWork.FirstOrDefault()?.SectionOrder ?? 0,
                    Label = "Users",
                    Path = usersPath,
                    Icon = "Users",
                    SortOrder = 1,
                    IsActive = true,
                    RequiredModule = PermissionModule.UserManagement.ToString(),
                });
            }
        }

        /// <summary>
        /// A Relationship Manager's permission matrix can grant any module, but the sub admin
        /// portal was only ever seeded with a handful of menu items — so a granted Content &amp;
        /// Resources (or Courses, Billing, ...) produced no sidebar entry even though the page is
        /// already routed under /subadmin and the API already admits the SubAdmin role. Adds one
        /// module-gated item per already-routed screen, in new sections after the existing ones
        /// (Access / Delegated Work stay untouched). The menu endpoint hides anything the RM's
        /// role can't view, so ungranted modules stay invisible. Idempotent per path.
        /// </summary>
        public static async Task EnsureSubAdminModuleMenusAsync(MeetToManageDbContext context)
        {
            (string Section, string Label, string Slug, string Icon, PermissionModule Module)[] items =
            [
                ("Academics", "Courses", "courses", "BookOpen", PermissionModule.CourseBatchManagement),
                ("Academics", "Departments", "departments", "Building2", PermissionModule.CourseBatchManagement),
                ("Academics", "Quiz Bank", "quiz-bank", "Sparkles", PermissionModule.CourseBatchManagement),
                ("Academics", "Activity Bank", "activity-bank", "PencilRuler", PermissionModule.CourseBatchManagement),
                ("Academics", "Recordings", "recordings", "Video", PermissionModule.SessionCalendarManagement),
                ("Academics", "Teacher Availability", "availability", "CalendarRange", PermissionModule.SessionCalendarManagement),
                ("Content", "Content & Resources", "resources", "FolderOpen", PermissionModule.ContentAccessManagement),
                ("Admission", "Enrollment Review", "enrollments", "ClipboardCheck", PermissionModule.Admission),
                ("Admission", "Store Inquiries", "store-inquiries", "ShoppingBag", PermissionModule.Admission),
                ("Finance", "Billing & Finance", "billing", "Receipt", PermissionModule.BillingFinance),
                ("Finance", "Packages & Subscriptions", "packages", "CreditCard", PermissionModule.BillingFinance),
                ("Finance", "Payment Gateway Mapping", "payment-mapping", "Landmark", PermissionModule.BillingFinance),
                ("Finance", "Fee Suspension", "fee-suspension", "Ban", PermissionModule.BillingFinance),
                ("Finance", "Teacher Payouts", "payouts", "Wallet", PermissionModule.Payouts),
                ("Communication", "Bulk Email", "bulk-email", "Mail", PermissionModule.Communication),
                ("Communication", "Email Templates", "email-templates", "FileText", PermissionModule.Communication),
                ("Communication", "Progress Reports", "progress-reports", "ScrollText", PermissionModule.Communication),
                ("Communication", "Doubt Chatbot", "chatbot", "MessageCircleQuestion", PermissionModule.Communication),
                ("System", "Class Session Logs", "class-logs", "Radar", PermissionModule.ClassSessionLogs),
            ];

            var existing = await context.MenuItems.Where(m => m.Portal == "subadmin").ToListAsync();
            var all = existing.Concat(context.MenuItems.Local.Where(m => m.Portal == "subadmin" && !existing.Contains(m))).ToList();
            var sectionOrders = all
                .Where(m => m.Section != null)
                .GroupBy(m => m.Section!)
                .ToDictionary(g => g.Key, g => g.Min(m => m.SectionOrder));
            var nextSectionOrder = all.Count == 0 ? 1 : all.Max(m => m.SectionOrder) + 1;

            foreach (var (section, label, slug, icon, module) in items)
            {
                var path = $"/subadmin/{slug}";
                if (all.Any(m => m.Path == path))
                {
                    continue;
                }

                if (!sectionOrders.TryGetValue(section, out var sectionOrder))
                {
                    sectionOrder = nextSectionOrder++;
                    sectionOrders[section] = sectionOrder;
                }

                var sortOrder = all.Where(m => m.Section == section).Select(m => m.SortOrder + 1).DefaultIfEmpty(0).Max();
                var item = new MenuItem
                {
                    Portal = "subadmin",
                    Section = section,
                    SectionOrder = sectionOrder,
                    Label = label,
                    Path = path,
                    Icon = icon,
                    SortOrder = sortOrder,
                    IsActive = true,
                    RequiredModule = module.ToString(),
                };
                context.MenuItems.Add(item);
                all.Add(item);
            }
        }

        /// <summary>
        /// Full calendar visibility for the whole admin team: the RM, Admission and Management
        /// portals already routed /calendar (the shared Coordinator calendar, with its Join Class
        /// button) but never had a menu item for it. Placed alongside each portal's Sessions
        /// item. Idempotent per portal.
        /// </summary>
        private static async Task EnsureDelegatedPortalCalendarMenuAsync(MeetToManageDbContext context)
        {
            foreach (var (portal, slug, label, icon) in new[]
            {
                ("subadmin", "calendar", "Academic Calendar", "CalendarDays"),
                ("admission", "calendar", "Academic Calendar", "CalendarDays"),
                ("management", "calendar", "Academic Calendar", "CalendarDays"),
                // Management / Owners are the ones allowed to download recordings, so they need
                // to reach the Recordings page (already routed for this portal) in the first place.
                ("management", "recordings", "Recordings", "Video"),
            })
            {
                var path = $"/{portal}/{slug}";
                if (context.MenuItems.Local.Any(m => m.Portal == portal && m.Path == path) ||
                    await context.MenuItems.AnyAsync(m => m.Portal == portal && m.Path == path))
                {
                    continue;
                }

                var sessions = context.MenuItems.Local.FirstOrDefault(m => m.Portal == portal && m.Path == $"/{portal}/sessions")
                    ?? await context.MenuItems.FirstOrDefaultAsync(m => m.Portal == portal && m.Path == $"/{portal}/sessions");
                if (sessions is null)
                {
                    continue;
                }

                context.MenuItems.Add(new MenuItem
                {
                    Portal = portal,
                    Section = sessions.Section,
                    SectionOrder = sessions.SectionOrder,
                    Label = label,
                    Path = path,
                    Icon = icon,
                    SortOrder = sessions.SortOrder,
                    IsActive = true,
                    RequiredModule = PermissionModule.SessionCalendarManagement.ToString(),
                });
            }
        }

        /// <summary>
        /// Inserts a "Sessions" menu item (gated on SessionCalendarManagement, same module the
        /// backend's SessionsController already authorizes SubAdmin against) into each of the
        /// delegated portals a Sub Admin's preset can route to — subadmin itself, plus the
        /// Admission/Coordinator/Management display portals (see AppShell.tsx's
        /// SUBADMIN_PRESET_PORTALS comment: these aren't separate backend roles, just different
        /// presets of the same account). Appends after the last item in each portal's most
        /// scheduling-relevant existing section, same idiom as EnsureAdminQuizBankMenuAsync —
        /// nothing else in that section needs to shift. Idempotent per portal.
        /// </summary>
        private static async Task EnsureDelegatedPortalSessionsMenuAsync(MeetToManageDbContext context)
        {
            var targets = new[]
            {
                (Portal: "subadmin", Section: "Delegated Work", Path: "/subadmin/sessions"),
                (Portal: "admission", Section: "Pipeline", Path: "/admission/sessions"),
                (Portal: "coordinator", Section: "Monitoring", Path: "/coordinator/sessions"),
                (Portal: "management", Section: "Performance", Path: "/management/sessions"),
            };

            foreach (var (portal, section, path) in targets)
            {
                if (context.MenuItems.Local.Any(m => m.Portal == portal && m.Path == path) ||
                    await context.MenuItems.AnyAsync(m => m.Portal == portal && m.Path == path))
                {
                    continue;
                }

                var sectionItems = await context.MenuItems
                    .Where(m => m.Portal == portal && m.Section == section)
                    .ToListAsync();
                if (sectionItems.Count == 0)
                {
                    continue; // that section doesn't exist on this database yet — nothing sensible to append after
                }

                var last = sectionItems.OrderByDescending(m => m.SortOrder).First();

                context.MenuItems.Add(new MenuItem
                {
                    Portal = portal,
                    Section = section,
                    SectionOrder = last.SectionOrder,
                    Label = "Sessions",
                    Path = path,
                    Icon = "CalendarClock",
                    SortOrder = last.SortOrder + 1,
                    IsActive = true,
                    RequiredModule = PermissionModule.SessionCalendarManagement.ToString(),
                });
            }
        }

        /// <summary>
        /// Adds the Admin "My Subscription" menu item (the tenant's own SaaS plan, usage and invoices) to
        /// databases seeded before it existed. Idempotent; sits at the end of the Finance section.
        /// </summary>
        private static async Task EnsureAdminSubscriptionMenuAsync(MeetToManageDbContext context)
        {
            if (context.MenuItems.Local.Any(m => m.Portal == "admin" && m.Path == "/admin/subscription") ||
                await context.MenuItems.AnyAsync(m => m.Portal == "admin" && m.Path == "/admin/subscription"))
            {
                return;
            }

            var finance = await context.MenuItems.Where(m => m.Portal == "admin" && m.Section == "Finance").ToListAsync();
            if (finance.Count == 0)
            {
                return;
            }

            context.MenuItems.Add(new MenuItem
            {
                Portal = "admin",
                Section = "Finance",
                SectionOrder = finance[0].SectionOrder,
                Label = "My Subscription",
                Path = "/admin/subscription",
                Icon = "Gauge",
                SortOrder = finance.Max(m => m.SortOrder) + 1,
                IsActive = true,
                RequiredModule = null,
            });
        }

        /// <summary>
        /// Inserts the Admin "Packages &amp; Subscriptions" and Parent "Student View" menu
        /// items into databases seeded before those screens existed (SeedMenusAsync only
        /// ever creates rows once). Idempotent: each insert is skipped when the row exists.
        /// </summary>
        private static async Task EnsurePackagesAndStudentViewMenusAsync(MeetToManageDbContext context)
        {
            // Local checks mirror EnsureSubAdminIntegrationsMenuAsync: on a fresh database
            // these rows are already pending in the change tracker from SeedMenusAsync.
            if (!context.MenuItems.Local.Any(m => m.Portal == "admin" && m.Path == "/admin/packages") &&
                !await context.MenuItems.AnyAsync(m => m.Portal == "admin" && m.Path == "/admin/packages"))
            {
                // Slot directly after "Billing & Finance"; push the rest of Finance down one.
                var billing = await context.MenuItems
                    .FirstOrDefaultAsync(m => m.Portal == "admin" && m.Path == "/admin/billing");
                var financeItems = await context.MenuItems
                    .Where(m => m.Portal == "admin" && m.Section == "Finance")
                    .ToListAsync();
                var insertAt = (billing?.SortOrder ?? -1) + 1;
                foreach (var item in financeItems.Where(m => m.SortOrder >= insertAt))
                {
                    item.SortOrder += 1;
                }

                context.MenuItems.Add(new MenuItem
                {
                    Portal = "admin",
                    Section = "Finance",
                    SectionOrder = billing?.SectionOrder ?? 3,
                    Label = "Packages & Subscriptions",
                    Path = "/admin/packages",
                    Icon = "CreditCard",
                    SortOrder = insertAt,
                    IsActive = true,
                    RequiredModule = PermissionModule.BillingFinance.ToString(),
                });
            }

            if (!context.MenuItems.Local.Any(m => m.Portal == "parent" && m.Path == "/student") &&
                !await context.MenuItems.AnyAsync(m => m.Portal == "parent" && m.Path == "/student"))
            {
                var learningItems = await context.MenuItems
                    .Where(m => m.Portal == "parent" && m.Section == "Learning")
                    .ToListAsync();

                context.MenuItems.Add(new MenuItem
                {
                    Portal = "parent",
                    Section = "Learning",
                    SectionOrder = learningItems.FirstOrDefault()?.SectionOrder ?? 1,
                    Label = "Student View",
                    Path = "/student",
                    Icon = "Sparkles",
                    SortOrder = learningItems.Count == 0 ? 0 : learningItems.Max(m => m.SortOrder) + 1,
                    IsActive = true,
                    RequiredModule = null,
                });
            }
        }

        /// <summary>
        /// Inserts the Admin "Departments" menu item into a database that was seeded before
        /// the dynamic Department feature existed (SeedMenusAsync only ever creates rows
        /// once). Slotted directly after "Courses" in Academics, nudging Batches/Calendar/
        /// Sessions down a slot so nothing collides. Mirrors EnsureSubAdminIntegrationsMenuAsync.
        /// </summary>
        private static async Task EnsureAdminDepartmentsMenuAsync(MeetToManageDbContext context)
        {
            const string path = "/admin/departments";
            if (context.MenuItems.Local.Any(m => m.Portal == "admin" && m.Path == path) ||
                await context.MenuItems.AnyAsync(m => m.Portal == "admin" && m.Path == path))
            {
                return;
            }

            var courses = await context.MenuItems
                .FirstOrDefaultAsync(m => m.Portal == "admin" && m.Path == "/admin/courses");
            var academicsItems = await context.MenuItems
                .Where(m => m.Portal == "admin" && m.Section == "Academics")
                .ToListAsync();
            var insertAt = (courses?.SortOrder ?? -1) + 1;
            foreach (var item in academicsItems.Where(m => m.SortOrder >= insertAt))
            {
                item.SortOrder += 1;
            }

            context.MenuItems.Add(new MenuItem
            {
                Portal = "admin",
                Section = "Academics",
                SectionOrder = courses?.SectionOrder ?? 1,
                Label = "Departments",
                Path = path,
                Icon = "Building2",
                SortOrder = insertAt,
                IsActive = true,
                RequiredModule = PermissionModule.CourseBatchManagement.ToString(),
            });
        }

        /// <summary>
        /// Inserts the Admin "Quiz Bank" menu item into a database that was seeded before the
        /// admin-authored quiz bank existed (SeedMenusAsync only ever creates rows once).
        /// Appended after whatever the Academics section's last item currently is, rather than
        /// shifted in like EnsureAdminDepartmentsMenuAsync — nothing after it in that section
        /// needs to move.
        /// </summary>
        private static async Task EnsureAdminQuizBankMenuAsync(MeetToManageDbContext context)
        {
            const string path = "/admin/quiz-bank";
            if (context.MenuItems.Local.Any(m => m.Portal == "admin" && m.Path == path) ||
                await context.MenuItems.AnyAsync(m => m.Portal == "admin" && m.Path == path))
            {
                return;
            }

            var academicsItems = await context.MenuItems
                .Where(m => m.Portal == "admin" && m.Section == "Academics")
                .ToListAsync();
            if (academicsItems.Count == 0)
            {
                return; // no Academics section at all (unexpected) — nothing sensible to append after
            }

            var last = academicsItems.OrderByDescending(m => m.SortOrder).First();

            context.MenuItems.Add(new MenuItem
            {
                Portal = "admin",
                Section = "Academics",
                SectionOrder = last.SectionOrder,
                Label = "Quiz Bank",
                Path = path,
                Icon = "Sparkles",
                SortOrder = last.SortOrder + 1,
                IsActive = true,
                RequiredModule = PermissionModule.CourseBatchManagement.ToString(),
            });
        }

        /// <summary>
        /// Inserts the Admin "Activity Bank" menu item into a database that was seeded before
        /// the admin-authored whiteboard activity bank existed (SeedMenusAsync only ever
        /// creates rows once). Appended after whatever the Academics section's last item
        /// currently is, same placement rule as EnsureAdminQuizBankMenuAsync right above.
        /// </summary>
        private static async Task EnsureAdminActivityBankMenuAsync(MeetToManageDbContext context)
        {
            const string path = "/admin/activity-bank";
            if (context.MenuItems.Local.Any(m => m.Portal == "admin" && m.Path == path) ||
                await context.MenuItems.AnyAsync(m => m.Portal == "admin" && m.Path == path))
            {
                return;
            }

            var academicsItems = await context.MenuItems
                .Where(m => m.Portal == "admin" && m.Section == "Academics")
                .ToListAsync();
            if (academicsItems.Count == 0)
            {
                return; // no Academics section at all (unexpected) — nothing sensible to append after
            }

            var last = academicsItems.OrderByDescending(m => m.SortOrder).First();

            context.MenuItems.Add(new MenuItem
            {
                Portal = "admin",
                Section = "Academics",
                SectionOrder = last.SectionOrder,
                Label = "Activity Bank",
                Path = path,
                Icon = "PencilRuler",
                SortOrder = last.SortOrder + 1,
                IsActive = true,
                RequiredModule = PermissionModule.CourseBatchManagement.ToString(),
            });
        }

        /// <summary>
        /// Inserts the Admin "Server Monitoring" menu item into a database that was seeded
        /// before that screen existed (SeedMenusAsync only ever creates rows once). Appended
        /// after whatever the System section's last item currently is (today just "Settings &amp;
        /// Branding"), same idiom as EnsureAdminQuizBankMenuAsync.
        /// </summary>
        private static async Task EnsureAdminServerMonitoringMenuAsync(MeetToManageDbContext context)
        {
            const string path = "/admin/monitoring";
            if (context.MenuItems.Local.Any(m => m.Portal == "admin" && m.Path == path) ||
                await context.MenuItems.AnyAsync(m => m.Portal == "admin" && m.Path == path))
            {
                return;
            }

            var systemItems = await context.MenuItems
                .Where(m => m.Portal == "admin" && m.Section == "System")
                .ToListAsync();
            if (systemItems.Count == 0)
            {
                return; // no System section at all (unexpected) — nothing sensible to append after
            }

            var last = systemItems.OrderByDescending(m => m.SortOrder).First();

            context.MenuItems.Add(new MenuItem
            {
                Portal = "admin",
                Section = "System",
                SectionOrder = last.SectionOrder,
                Label = "Server Monitoring",
                Path = path,
                Icon = "Activity",
                SortOrder = last.SortOrder + 1,
                IsActive = true,
                RequiredModule = PermissionModule.SystemMonitoring.ToString(),
            });
        }

        /// <summary>
        /// Inserts the "Class Session Logs" menu item — live/next class status plus the
        /// durable teacher/student join-leave-end activity trail — into both the Admin
        /// portal (System section, visible immediately since Admin bypasses module gating)
        /// and the Sub Admin portal (Access section, gated on the new ClassSessionLogs
        /// module — deliberately not auto-granted to any role here; an Admin grants it to
        /// whichever persona, e.g. an "IT Admin" preset, needs it via Roles &amp; Permissions).
        /// Same idiom as EnsureAdminServerMonitoringMenuAsync right above.
        /// </summary>
        private static async Task EnsureClassSessionLogsMenuAsync(MeetToManageDbContext context)
        {
            const string adminPath = "/admin/class-logs";
            if (!context.MenuItems.Local.Any(m => m.Portal == "admin" && m.Path == adminPath) &&
                !await context.MenuItems.AnyAsync(m => m.Portal == "admin" && m.Path == adminPath))
            {
                var systemItems = await context.MenuItems
                    .Where(m => m.Portal == "admin" && m.Section == "System")
                    .ToListAsync();
                if (systemItems.Count > 0)
                {
                    var last = systemItems.OrderByDescending(m => m.SortOrder).First();
                    context.MenuItems.Add(new MenuItem
                    {
                        Portal = "admin",
                        Section = "System",
                        SectionOrder = last.SectionOrder,
                        Label = "Class Session Logs",
                        Path = adminPath,
                        Icon = "Radar",
                        SortOrder = last.SortOrder + 1,
                        IsActive = true,
                        RequiredModule = PermissionModule.ClassSessionLogs.ToString(),
                    });
                }
            }

            const string subAdminPath = "/subadmin/class-logs";
            if (!context.MenuItems.Local.Any(m => m.Portal == "subadmin" && m.Path == subAdminPath) &&
                !await context.MenuItems.AnyAsync(m => m.Portal == "subadmin" && m.Path == subAdminPath))
            {
                var accessItems = await context.MenuItems
                    .Where(m => m.Portal == "subadmin" && m.Section == "Access")
                    .ToListAsync();
                context.MenuItems.Add(new MenuItem
                {
                    Portal = "subadmin",
                    Section = "Access",
                    SectionOrder = accessItems.FirstOrDefault()?.SectionOrder ?? 0,
                    Label = "Class Session Logs",
                    Path = subAdminPath,
                    Icon = "Radar",
                    SortOrder = accessItems.Count == 0 ? 0 : accessItems.Max(m => m.SortOrder) + 1,
                    IsActive = true,
                    RequiredModule = PermissionModule.ClassSessionLogs.ToString(),
                });
            }
        }

        /// <summary>
        /// Seeds the full "itadmin" portal menu — a dedicated console for a Sub Admin
        /// persona (e.g. an "IT Admin" custom RoleDefinition) that needs Admin-portal-grade
        /// breadth, distinctly branded, rather than the generic "/subadmin" Relationship
        /// Manager console. Same idiom as MenuService.ResolvePortalAsync/AppShell's
        /// SUBADMIN_PRESET_PORTALS: it is not a separate backend role — the account is still
        /// UserRole.SubAdmin, routed here purely by RoleDefinition.DefaultRoute's first path
        /// segment (see MenuService.Portals, which must list "itadmin" for that to work).
        /// Mirrors the *current* full Admin menu (including items originally added via later
        /// Ensure* backfills — Activity Bank, Server Monitoring, Class Session Logs — not just
        /// MenuSeedItems()'s original set), gated by the exact same RequiredModule per item,
        /// so visibility is entirely a function of whatever modules the role has been granted
        /// (today, all 12). Runs once — if the portal already has any rows, this is a no-op;
        /// an Admin who has since edited/removed an item here is never overwritten.
        /// </summary>
        private static async Task EnsureItAdminMenuAsync(MeetToManageDbContext context)
        {
            if (context.MenuItems.Local.Any(m => m.Portal == "itadmin") ||
                await context.MenuItems.AnyAsync(m => m.Portal == "itadmin"))
            {
                return;
            }

            (string? Section, string Label, string Path, string Icon, string? RequiredModule)[] items =
            [
                (null, "Overall Dashboard", "/itadmin", "LayoutDashboard", null),
                ("Academics", "Courses", "/itadmin/courses", "BookOpen", PermissionModule.CourseBatchManagement.ToString()),
                ("Academics", "Departments", "/itadmin/departments", "Building2", PermissionModule.CourseBatchManagement.ToString()),
                ("Academics", "Batches", "/itadmin/batches", "Layers", PermissionModule.CourseBatchManagement.ToString()),
                ("Academics", "Academic Calendar", "/itadmin/calendar", "CalendarDays", PermissionModule.SessionCalendarManagement.ToString()),
                ("Academics", "Sessions", "/itadmin/sessions", "CalendarClock", PermissionModule.SessionCalendarManagement.ToString()),
                ("Academics", "Quiz Bank", "/itadmin/quiz-bank", "Sparkles", PermissionModule.CourseBatchManagement.ToString()),
                ("Academics", "Activity Bank", "/itadmin/activity-bank", "PencilRuler", PermissionModule.CourseBatchManagement.ToString()),
                ("People", "Users", "/itadmin/users", "Users", PermissionModule.UserManagement.ToString()),
                ("People", "Roles & Permissions", "/itadmin/permissions", "ShieldCheck", PermissionModule.UserManagement.ToString()),
                ("People", "Enrollment Review", "/itadmin/enrollments", "ClipboardCheck", PermissionModule.Admission.ToString()),
                ("People", "Store Inquiries", "/itadmin/store-inquiries", "ShoppingBag", PermissionModule.Admission.ToString()),
                ("People", "Leave Management", "/itadmin/leave", "CalendarOff", PermissionModule.LeaveManagement.ToString()),
                ("People", "Teacher Availability", "/itadmin/availability", "CalendarRange", PermissionModule.SessionCalendarManagement.ToString()),
                ("Content", "Content & Resources", "/itadmin/resources", "FolderOpen", PermissionModule.ContentAccessManagement.ToString()),
                ("Finance", "Billing & Finance", "/itadmin/billing", "Receipt", PermissionModule.BillingFinance.ToString()),
                ("Finance", "Packages & Subscriptions", "/itadmin/packages", "CreditCard", PermissionModule.BillingFinance.ToString()),
                ("Finance", "Payment Gateway Mapping", "/itadmin/payment-mapping", "Landmark", PermissionModule.BillingFinance.ToString()),
                ("Finance", "Teacher Payouts", "/itadmin/payouts", "Wallet", PermissionModule.Payouts.ToString()),
                ("Finance", "Fee Suspension", "/itadmin/fee-suspension", "Ban", PermissionModule.BillingFinance.ToString()),
                ("Insights", "Reports & Analytics", "/itadmin/reports", "BarChart3", PermissionModule.ReportsAnalytics.ToString()),
                ("Insights", "Bulk Email", "/itadmin/bulk-email", "Mail", PermissionModule.Communication.ToString()),
                ("Insights", "Bulk Email History", "/itadmin/bulk-email/history", "History", PermissionModule.Communication.ToString()),
                ("Insights", "Email Templates", "/itadmin/email-templates", "FileText", PermissionModule.Communication.ToString()),
                ("Insights", "Progress Reports", "/itadmin/progress-reports", "ScrollText", PermissionModule.Communication.ToString()),
                ("Insights", "Doubt Chatbot", "/itadmin/chatbot", "MessageCircleQuestion", PermissionModule.Communication.ToString()),
                ("System", "Settings & Branding", "/itadmin/settings", "Settings", PermissionModule.Settings.ToString()),
                ("System", "Server Monitoring", "/itadmin/monitoring", "Activity", PermissionModule.SystemMonitoring.ToString()),
                ("System", "Class Session Logs", "/itadmin/class-logs", "Radar", PermissionModule.ClassSessionLogs.ToString()),
            ];

            var sectionOrders = new Dictionary<string, int>();
            var sortOrders = new Dictionary<string, int>();
            foreach (var (section, label, path, icon, requiredModule) in items)
            {
                var sectionKey = section ?? "";
                if (!sectionOrders.TryGetValue(sectionKey, out var sectionOrder))
                {
                    sectionOrder = sectionOrders.Count;
                    sectionOrders[sectionKey] = sectionOrder;
                }

                var sortOrder = sortOrders.TryGetValue(sectionKey, out var current) ? current : 0;
                sortOrders[sectionKey] = sortOrder + 1;

                context.MenuItems.Add(new MenuItem
                {
                    Portal = "itadmin",
                    Section = section,
                    SectionOrder = sectionOrder,
                    Label = label,
                    Path = path,
                    Icon = icon,
                    SortOrder = sortOrder,
                    RequiredModule = requiredModule,
                    IsActive = true,
                });
            }
        }

        /// <summary>
        /// Seeds the "executive" portal menu — the landing console for the "admin-management"
        /// Sub Admin persona (see SystemRoleSeeds), branded "Founder Dashboard": every Admin-portal
        /// item plus the Management executive pages (Revenue &amp; Courses, Teacher &amp; Batch
        /// Performance, Management Reports — the old standalone "Executive Overview" item now
        /// merges into the Founder Dashboard landing page itself), each gated by the same
        /// RequiredModule as its Admin/Management original. Nothing about who sees what is decided
        /// in code — MenuService only shows an item when the user's role grants View on its
        /// module, so narrowing this persona is a Roles &amp; Permissions edit, and any row can be
        /// reordered/hidden in Menu Manager. The Admin and Management portals themselves are
        /// untouched. Same idiom as EnsureItAdminMenuAsync: runs once, a no-op if the portal
        /// already has rows.
        /// </summary>
        private static async Task EnsureExecutiveMenuAsync(MeetToManageDbContext context)
        {
            if (context.MenuItems.Local.Any(m => m.Portal == "executive") ||
                await context.MenuItems.AnyAsync(m => m.Portal == "executive"))
            {
                return;
            }

            (string? Section, string Label, string Path, string Icon, string? RequiredModule)[] items =
            [
                (null, "Founder Dashboard", "/executive", "LayoutDashboard", null),
                ("Management", "Revenue & Courses", "/executive/revenue", "TrendingUp", PermissionModule.ReportsAnalytics.ToString()),
                ("Management", "Teacher & Batch Performance", "/executive/performance", "Gauge", PermissionModule.ReportsAnalytics.ToString()),
                ("Management", "Management Reports", "/executive/management-reports", "FileBarChart", PermissionModule.ReportsAnalytics.ToString()),
                ("Academics", "Courses", "/executive/courses", "BookOpen", PermissionModule.CourseBatchManagement.ToString()),
                ("Academics", "Departments", "/executive/departments", "Building2", PermissionModule.CourseBatchManagement.ToString()),
                ("Academics", "Batches", "/executive/batches", "Layers", PermissionModule.CourseBatchManagement.ToString()),
                ("Academics", "Academic Calendar", "/executive/calendar", "CalendarDays", PermissionModule.SessionCalendarManagement.ToString()),
                ("Academics", "Sessions", "/executive/sessions", "CalendarClock", PermissionModule.SessionCalendarManagement.ToString()),
                ("Academics", "Recordings", "/executive/recordings", "Video", PermissionModule.SessionCalendarManagement.ToString()),
                ("Academics", "Quiz Bank", "/executive/quiz-bank", "Sparkles", PermissionModule.CourseBatchManagement.ToString()),
                ("Academics", "Activity Bank", "/executive/activity-bank", "PencilRuler", PermissionModule.CourseBatchManagement.ToString()),
                ("People", "Users", "/executive/users", "Users", PermissionModule.UserManagement.ToString()),
                ("People", "Roles & Permissions", "/executive/permissions", "ShieldCheck", PermissionModule.UserManagement.ToString()),
                ("People", "Enrollment Review", "/executive/enrollments", "ClipboardCheck", PermissionModule.Admission.ToString()),
                ("People", "Store Inquiries", "/executive/store-inquiries", "ShoppingBag", PermissionModule.Admission.ToString()),
                ("People", "Parent Feedback", "/executive/parent-feedback", "Star", PermissionModule.Admission.ToString()),
                ("People", "Parent Tickets", "/executive/support-tickets", "LifeBuoy", PermissionModule.SupportTickets.ToString()),
                ("People", "Leave Management", "/executive/leave", "CalendarOff", PermissionModule.LeaveManagement.ToString()),
                ("People", "Staff Leave", "/executive/staff-leave", "CalendarOff", PermissionModule.UserManagement.ToString()),
                ("People", "Teacher Availability", "/executive/availability", "CalendarRange", PermissionModule.SessionCalendarManagement.ToString()),
                ("Content", "Content & Resources", "/executive/resources", "FolderOpen", PermissionModule.ContentAccessManagement.ToString()),
                ("Finance", "Billing & Finance", "/executive/billing", "Receipt", PermissionModule.BillingFinance.ToString()),
                ("Finance", "Packages & Subscriptions", "/executive/packages", "CreditCard", PermissionModule.BillingFinance.ToString()),
                ("Finance", "Payment Gateway Mapping", "/executive/payment-mapping", "Landmark", PermissionModule.BillingFinance.ToString()),
                ("Finance", "Teacher Payouts", "/executive/payouts", "Wallet", PermissionModule.Payouts.ToString()),
                ("Finance", "Payout Approvals", "/executive/payout-approvals", "ClipboardCheck", PermissionModule.Payouts.ToString()),
                ("Finance", "Fee Suspension", "/executive/fee-suspension", "Ban", PermissionModule.BillingFinance.ToString()),
                ("Insights", "Reports & Analytics", "/executive/reports", "BarChart3", PermissionModule.ReportsAnalytics.ToString()),
                ("Insights", "Bulk Email", "/executive/bulk-email", "Mail", PermissionModule.Communication.ToString()),
                ("Insights", "Bulk Email History", "/executive/bulk-email/history", "History", PermissionModule.Communication.ToString()),
                ("Insights", "Email Templates", "/executive/email-templates", "FileText", PermissionModule.Communication.ToString()),
                ("Insights", "Progress Reports", "/executive/progress-reports", "ScrollText", PermissionModule.Communication.ToString()),
                ("Insights", "Doubt Chatbot", "/executive/chatbot", "MessageCircleQuestion", PermissionModule.Communication.ToString()),
                ("System", "Settings & Branding", "/executive/settings", "Settings", PermissionModule.Settings.ToString()),
                ("System", "Server Monitoring", "/executive/monitoring", "Activity", PermissionModule.SystemMonitoring.ToString()),
                ("System", "Class Session Logs", "/executive/class-logs", "Radar", PermissionModule.ClassSessionLogs.ToString()),
            ];

            var sectionOrders = new Dictionary<string, int>();
            var sortOrders = new Dictionary<string, int>();
            foreach (var (section, label, path, icon, requiredModule) in items)
            {
                var sectionKey = section ?? "";
                if (!sectionOrders.TryGetValue(sectionKey, out var sectionOrder))
                {
                    sectionOrder = sectionOrders.Count;
                    sectionOrders[sectionKey] = sectionOrder;
                }

                var sortOrder = sortOrders.TryGetValue(sectionKey, out var current) ? current : 0;
                sortOrders[sectionKey] = sortOrder + 1;

                context.MenuItems.Add(new MenuItem
                {
                    Portal = "executive",
                    Section = section,
                    SectionOrder = sectionOrder,
                    Label = label,
                    Path = path,
                    Icon = icon,
                    SortOrder = sortOrder,
                    RequiredModule = requiredModule,
                    IsActive = true,
                });
            }
        }

        /// <summary>
        /// The public blog was originally static frontend content; this seeds those same
        /// three posts into the database so the live site's /blog doesn't go empty the
        /// moment it switches to being DB-backed. Only runs once (empty table).
        /// </summary>
        private static async Task SeedBlogPostsAsync(MeetToManageDbContext context)
        {
            if (await context.BlogPosts.AnyAsync())
            {
                return;
            }

            context.BlogPosts.AddRange(
                new BlogPost
                {
                    Title = "5 signs your academy has outgrown spreadsheets",
                    Slug = "signs-academy-outgrown-spreadsheets",
                    Excerpt = "Spreadsheets and a WhatsApp group get a small academy through its first year. Here's how to tell you've outgrown them.",
                    ReadMinutes = 5,
                    IsPublished = true,
                    PublishedAtUtc = new DateTime(2026, 7, 14, 0, 0, 0, DateTimeKind.Utc),
                    Content = """
                        Every academy starts the same way: a spreadsheet for fees, a WhatsApp group for parents, and a notebook for who's teaching what. It works — until it doesn't. The signs are usually small at first, and then all at once you're spending more time managing the tools than managing the teaching.

                        ## 1. Fee reminders live in someone's memory, not a system

                        If the question "did we remind the Sharmas about this month's fee?" can only be answered by asking a specific person, you don't have a billing process — you have a person who hasn't taken a day off in months. Reminders, invoices and fee-suspension need to happen the same way every time, whether or not that person is online.

                        ## 2. A demo booking depends on one person checking their inbox

                        A prospective family books a demo. It sits in an inbox. Someone eventually notices, assigns a teacher, and hopes the parent still wants it. Every hour that booking sits unassigned is an hour a competing academy might answer first.

                        ## 3. You can't answer "which classes are struggling" without a meeting

                        By the time attendance problems or disengaged students show up in a status meeting, they've usually been visible in the room for weeks. If finding that out requires asking around rather than looking at a dashboard, you're managing reactively.

                        ## 4. Every new teacher gets onboarded differently

                        Without a shared system, each teacher learns scheduling, attendance and reporting from whoever trained them — which means everyone does it slightly differently, and nobody's fully sure what "correct" looks like.

                        ## 5. Parents ask questions your team can't answer without digging

                        "Has my child's fee been paid?" "When's the next class?" "What did the teacher say after the demo?" These should be one-lookup answers. If they require checking three different places, the gap is felt by the people you're trying to keep happiest.

                        None of this means the spreadsheet era was a mistake — it's just a stage. Meet to Manage exists for the next one: live teaching, scheduling, admissions, billing and reporting in a single role-based system, so the answer to all five questions above is "check the dashboard," not "let me ask around."
                        """,
                },
                new BlogPost
                {
                    Title = "What actually happens between a demo booking and an enrolled family",
                    Slug = "demo-booking-to-enrolled-family",
                    Excerpt = "A demo booking is the start of a pipeline, not a one-off event. Here's every step that has to work for it to end in an enrolled family.",
                    ReadMinutes = 4,
                    IsPublished = true,
                    PublishedAtUtc = new DateTime(2026, 7, 28, 0, 0, 0, DateTimeKind.Utc),
                    Content = """
                        A "book a free demo" button looks simple from the outside. Behind it is a small pipeline with several places a family can quietly fall through — and most academies never see exactly where it happens, because they're only tracking the two ends: bookings in, enrollments out.

                        ## 1. The booking itself

                        A parent picks a time. If that time isn't checked against a teacher's real availability, the academy either double-books a slot or has to call back and renegotiate — the first friction point, and an easy one to remove by only ever offering times a teacher can actually take.

                        ## 2. Assigning a teacher

                        Someone has to match the booking to a teacher who's free, qualified for the subject, and not already overloaded that day. Done manually, this is where bookings sit unassigned the longest — and where an automatic assignment rule removes the single biggest delay in the pipeline.

                        ## 3. Running the demo, and capturing what happened

                        The demo happens. What the teacher observed — engagement, fit, any concerns — needs to reach whoever follows up with the family, in writing, not as a verbal aside days later.

                        ## 4. The follow-up window

                        Families who don't hear back within a day or two start looking elsewhere. A conversion pipeline with a visible status (new → contacted → converted → closed) means a stalled follow-up is visible to a manager, not just invisible to everyone until the family is gone.

                        ## 5. Turning "converted" into an actual enrollment

                        Interest still has to become a package selection, a payment, and a first scheduled class — the handoff from admissions to billing to scheduling, which is exactly where three separate tools tend to lose a family in the cracks between them.

                        Every one of these steps is a real feature in Meet to Manage's admissions CRM: real-availability booking, automatic teacher assignment, structured demo feedback, and a conversion pipeline that carries a family all the way to enrollment — instead of ending, quietly, at step two.
                        """,
                },
                new BlogPost
                {
                    Title = "How automatic fee-suspension turns an awkward conversation into a non-event",
                    Slug = "automatic-fee-suspension-payment-conversations",
                    Excerpt = "Chasing a late fee is uncomfortable for everyone. Here's why automating the suspension — and the restoration — removes the discomfort entirely.",
                    ReadMinutes = 4,
                    IsPublished = true,
                    PublishedAtUtc = new DateTime(2026, 8, 11, 0, 0, 0, DateTimeKind.Utc),
                    Content = """
                        Nobody who runs an academy enjoys the fee conversation. It's awkward to chase a payment from a family you have a warm relationship with, and it's awkward to let it slide indefinitely because chasing it feels worse than the lost revenue. Most academies end up doing a bit of both, inconsistently, depending on who's asking.

                        ## The manual version has two failure modes

                        Chase too hard, too early, and you strain a relationship over what might just be a missed notification. Chase too late or too rarely, and fees quietly go uncollected for months because the person responsible for follow-up has forty other things to do.

                        ## Automation removes the judgment call, on both sides

                        A subscription with an unpaid invoice past its due date gets an automatic reminder, then — if it's still unpaid — an automatic suspension. Nobody on the team had to decide to be the one who follows up, and nobody had to guess how many days is "enough" before acting.

                        ## The restoration matters as much as the suspension

                        The moment the parent pays — through either of two supported payment gateways — access is restored automatically, immediately, without anyone on staff needing to notice the payment came in and manually flip the switch back. The family experiences a brief pause, not a punitive process someone has to intervene to end.

                        The result isn't a harsher policy — it's a consistent one, applied the same way to every family, every time, without anyone on the team having to be the one who enforces it. That's the difference between a fee policy and a fee conversation, and it's exactly what Meet to Manage's billing automation is built to remove.
                        """,
                });
        }

        private static async Task SeedMenusAsync(MeetToManageDbContext context)
        {
            if (await context.MenuItems.AnyAsync())
            {
                return;
            }

            var items = MenuSeedItems();
            var sectionOrders = new Dictionary<string, int>();
            var sortOrders = new Dictionary<string, int>();
            foreach (var (portal, section, label, path, icon, requiredModule) in items)
            {
                var sectionKey = $"{portal}|{section}";
                if (!sectionOrders.TryGetValue(sectionKey, out var sectionOrder))
                {
                    sectionOrder = sectionOrders.Count(kv => kv.Key.StartsWith($"{portal}|", StringComparison.Ordinal));
                    sectionOrders[sectionKey] = sectionOrder;
                }

                var sortOrder = sortOrders.TryGetValue(sectionKey, out var current) ? current : 0;
                sortOrders[sectionKey] = sortOrder + 1;

                context.MenuItems.Add(new MenuItem
                {
                    Portal = portal,
                    Section = section,
                    SectionOrder = sectionOrder,
                    Label = label,
                    Path = path,
                    Icon = icon,
                    SortOrder = sortOrder,
                    RequiredModule = requiredModule,
                    IsActive = true,
                });
            }
        }

        private static async Task SeedIntegrationsAsync(MeetToManageDbContext context)
        {
            if (await context.Integrations.AnyAsync())
            {
                return;
            }

            string Json(Dictionary<string, string?> config) => JsonSerializer.Serialize(config);

            context.Integrations.AddRange(
                new Integration
                {
                    Key = "email",
                    Name = "Email (SMTP)",
                    Category = IntegrationCategory.Email,
                    Description = "Transactional email for confirmations, reminders and reports.",
                    IsEnabled = true,
                    IsSystem = true,
                    ConfigJson = Json(new() { ["fromAddress"] = "support@meettomanage.cloud", ["smtpHost"] = "", ["smtpPort"] = "587" }),
                },
                new Integration
                {
                    Key = "whatsapp",
                    Name = "WhatsApp Business API",
                    Category = IntegrationCategory.Messaging,
                    Description = "Parent communication and reminders over WhatsApp.",
                    IsEnabled = false,
                    IsSystem = true,
                    ConfigJson = Json(new() { ["phoneNumberId"] = "", ["accessToken"] = "" }),
                },
                new Integration
                {
                    Key = "razorpay",
                    Name = "Razorpay",
                    Category = IntegrationCategory.PaymentGateway,
                    Description = "Payment gateway — Phonics department.",
                    IsEnabled = true,
                    IsSystem = true,
                    ConfigJson = Json(new() { ["keyId"] = "", ["keySecret"] = "", ["webhookSecret"] = "" }),
                },
                new Integration
                {
                    Key = "cashfree",
                    Name = "Cashfree",
                    Category = IntegrationCategory.PaymentGateway,
                    Description = "Payment gateway — Maths department.",
                    IsEnabled = true,
                    IsSystem = true,
                    ConfigJson = Json(new() { ["appId"] = "", ["secretKey"] = "" }),
                },
                new Integration
                {
                    Key = "zoom",
                    Name = "Zoom",
                    Category = IntegrationCategory.VideoConferencing,
                    Description = "Alternate live classroom video conferencing.",
                    IsEnabled = false,
                    IsSystem = true,
                    ConfigJson = Json(new() { ["apiKey"] = "", ["apiSecret"] = "" }),
                },
                new Integration
                {
                    Key = "jitsi",
                    Name = "Jitsi Meet",
                    Category = IntegrationCategory.VideoConferencing,
                    Description = "Primary live classroom video conferencing (self-hosted).",
                    IsEnabled = true,
                    IsSystem = true,
                    // appId/appSecret are optional: blank means every join is unsigned, exactly
                    // today's behaviour. Set both (and turn on prosody token_verification on the
                    // Jitsi deployment — see docs/JITSI_ARCHITECTURE.md) to require a valid,
                    // room-scoped token to join. autoRecord defaults on to match current behaviour.
                    ConfigJson = Json(new() { ["domain"] = "meet.techmisai.com", ["appId"] = "", ["appSecret"] = "", ["autoRecord"] = "true", ["defaultLobby"] = "true" }),
                },
                CashPaymentMethod());
        }

        /// <summary>
        /// Cash is a first-class payment method managed like a gateway in Settings → Integrations,
        /// so it shows in the parent Pay-Now popup only while enabled. Runs every startup (insert-if-absent)
        /// so it also lands in databases that were seeded before Cash existed.
        /// </summary>
        private static async Task EnsureCashPaymentMethodAsync(MeetToManageDbContext context)
        {
            // On a fresh database SeedIntegrationsAsync has already queued this row in the
            // change tracker but nothing is saved until the single SaveChangesAsync at the
            // end, so a database-only existence check would insert "cash" twice (23505 on
            // ix_integrations_key). Check pending local entities first.
            if (context.Integrations.Local.Any(i => i.Key == "cash") ||
                await context.Integrations.AnyAsync(i => i.Key == "cash"))
            {
                return;
            }

            context.Integrations.Add(CashPaymentMethod());
        }

        private static Integration CashPaymentMethod() => new()
        {
            Key = "cash",
            Name = "Cash",
            Category = IntegrationCategory.PaymentGateway,
            Description = "Offline cash payment collected at the centre.",
            IsEnabled = true,
            IsSystem = true,
            ConfigJson = "{}",
        };

        /// <summary>
        /// Push notifications for the family app (Firebase Cloud Messaging). Per-tenant master data: projectId plus the
        /// service-account JSON the sender signs with. Insert-if-absent every startup, like the other system integrations.
        /// </summary>
        private static async Task EnsureFcmIntegrationAsync(MeetToManageDbContext context)
        {
            if (context.Integrations.Local.Any(i => i.Key == "fcm") ||
                await context.Integrations.AnyAsync(i => i.Key == "fcm"))
            {
                return;
            }

            context.Integrations.Add(new Integration
            {
                Key = "fcm",
                Name = "Push notifications (Firebase)",
                Category = IntegrationCategory.Messaging,
                Description = "Push notifications to the family app through Firebase Cloud Messaging (FCM v1).",
                IsEnabled = false,
                IsSystem = true,
                ConfigJson = JsonSerializer.Serialize(new Dictionary<string, string?>
                {
                    ["projectId"] = "",
                    ["serviceAccountKey"] = "",
                }),
            });
        }

        /// <summary>
        /// SMS reminders/credentials channel (MSG91 or Twilio). Insert-if-absent every
        /// startup so it also lands in databases seeded before SMS support existed.
        /// </summary>
        private static async Task EnsureSmsIntegrationAsync(MeetToManageDbContext context)
        {
            // Local check mirrors EnsureCashPaymentMethodAsync: never trust the database
            // alone while unsaved seed rows are still sitting in the change tracker.
            if (context.Integrations.Local.Any(i => i.Key == "sms") ||
                await context.Integrations.AnyAsync(i => i.Key == "sms"))
            {
                return;
            }

            context.Integrations.Add(new Integration
            {
                Key = "sms",
                Name = "SMS",
                Category = IntegrationCategory.Messaging,
                Description = "Transactional SMS for reminders and onboarding credentials (provider: msg91 or twilio).",
                IsEnabled = false,
                IsSystem = true,
                ConfigJson = JsonSerializer.Serialize(new Dictionary<string, string?>
                {
                    ["provider"] = "msg91",
                    ["authKey"] = "",
                    ["senderId"] = "",
                    ["accountSid"] = "",
                    ["authToken"] = "",
                    ["fromNumber"] = "",
                }),
            });
        }

        /// <summary>
        /// Backfills the "autoRecord" key into an already-seeded "jitsi" Integration's ConfigJson
        /// (databases created before this toggle existed). Runs every startup, no-ops once the
        /// key is present so it never clobbers an admin's own on/off choice made in Settings.
        /// </summary>
        private static async Task EnsureJitsiAutoRecordConfigAsync(MeetToManageDbContext context)
        {
            var jitsi = context.Integrations.Local.FirstOrDefault(i => i.Key == "jitsi")
                ?? await context.Integrations.FirstOrDefaultAsync(i => i.Key == "jitsi");
            if (jitsi is null)
            {
                return;
            }

            var config = string.IsNullOrWhiteSpace(jitsi.ConfigJson)
                ? new Dictionary<string, string?>()
                : JsonSerializer.Deserialize<Dictionary<string, string?>>(jitsi.ConfigJson) ?? new Dictionary<string, string?>();

            if (config.ContainsKey("autoRecord"))
            {
                return;
            }

            config["autoRecord"] = "true";
            jitsi.ConfigJson = JsonSerializer.Serialize(config);
        }

        /// <summary>
        /// Retrofits the "Email Templates" admin menu item into a database that was seeded
        /// before it existed (mirrors EnsureSubAdminIntegrationsMenuAsync). Fresh databases
        /// already get it from MenuSeedItems(); this only fires for pre-existing ones.
        /// </summary>
        private static async Task EnsureEmailTemplatesMenuAsync(MeetToManageDbContext context)
        {
            if (context.MenuItems.Local.Any(m => m.Portal == "admin" && m.Path == "/admin/email-templates") ||
                await context.MenuItems.AnyAsync(m => m.Portal == "admin" && m.Path == "/admin/email-templates"))
            {
                return;
            }

            var bulkEmail = await context.MenuItems
                .FirstOrDefaultAsync(m => m.Portal == "admin" && m.Path == "/admin/bulk-email");

            context.MenuItems.Add(new MenuItem
            {
                Portal = "admin",
                Section = "Insights",
                SectionOrder = bulkEmail?.SectionOrder ?? 4,
                Label = "Email Templates",
                Path = "/admin/email-templates",
                Icon = "FileText",
                SortOrder = (bulkEmail?.SortOrder ?? 0) + 1,
                IsActive = true,
                RequiredModule = PermissionModule.Communication.ToString(),
            });
        }

        /// <summary>
        /// Retrofits the "Bulk Email History" admin menu item into a database that was seeded
        /// before it existed (mirrors EnsureEmailTemplatesMenuAsync). Fresh databases already
        /// get it from MenuSeedItems(); this only fires for pre-existing ones.
        /// </summary>
        private static async Task EnsureBulkEmailHistoryMenuAsync(MeetToManageDbContext context)
        {
            if (context.MenuItems.Local.Any(m => m.Portal == "admin" && m.Path == "/admin/bulk-email/history") ||
                await context.MenuItems.AnyAsync(m => m.Portal == "admin" && m.Path == "/admin/bulk-email/history"))
            {
                return;
            }

            var bulkEmail = await context.MenuItems
                .FirstOrDefaultAsync(m => m.Portal == "admin" && m.Path == "/admin/bulk-email");

            context.MenuItems.Add(new MenuItem
            {
                Portal = "admin",
                Section = "Insights",
                SectionOrder = bulkEmail?.SectionOrder ?? 4,
                Label = "Bulk Email History",
                Path = "/admin/bulk-email/history",
                Icon = "History",
                SortOrder = (bulkEmail?.SortOrder ?? 0) + 1,
                IsActive = true,
                RequiredModule = PermissionModule.Communication.ToString(),
            });
        }

        /// <summary>
        /// Retrofits the "Progress Reports" admin menu item into a database that was seeded
        /// before it existed (mirrors EnsureEmailTemplatesMenuAsync). Fresh databases already
        /// get it from MenuSeedItems(); this only fires for pre-existing ones.
        /// </summary>
        private static async Task EnsureProgressReportsMenuAsync(MeetToManageDbContext context)
        {
            if (context.MenuItems.Local.Any(m => m.Portal == "admin" && m.Path == "/admin/progress-reports") ||
                await context.MenuItems.AnyAsync(m => m.Portal == "admin" && m.Path == "/admin/progress-reports"))
            {
                return;
            }

            var emailTemplates = await context.MenuItems
                .FirstOrDefaultAsync(m => m.Portal == "admin" && m.Path == "/admin/email-templates");

            context.MenuItems.Add(new MenuItem
            {
                Portal = "admin",
                Section = "Insights",
                SectionOrder = emailTemplates?.SectionOrder ?? 4,
                Label = "Progress Reports",
                Path = "/admin/progress-reports",
                Icon = "ScrollText",
                SortOrder = (emailTemplates?.SortOrder ?? 0) + 1,
                IsActive = true,
                RequiredModule = PermissionModule.Communication.ToString(),
            });
        }

        /// <summary>
        /// Retrofits the Admin "Doubt Chatbot" and Teacher "Student Doubts" menu items into a
        /// database seeded before the chatbot feature existed (mirrors EnsureProgressReportsMenuAsync).
        /// Fresh databases already get both from MenuSeedItems().
        /// </summary>
        private static async Task EnsureChatbotMenusAsync(MeetToManageDbContext context)
        {
            if (!context.MenuItems.Local.Any(m => m.Portal == "admin" && m.Path == "/admin/chatbot") &&
                !await context.MenuItems.AnyAsync(m => m.Portal == "admin" && m.Path == "/admin/chatbot"))
            {
                var progressReports = await context.MenuItems
                    .FirstOrDefaultAsync(m => m.Portal == "admin" && m.Path == "/admin/progress-reports");

                context.MenuItems.Add(new MenuItem
                {
                    Portal = "admin",
                    Section = "Insights",
                    SectionOrder = progressReports?.SectionOrder ?? 4,
                    Label = "Doubt Chatbot",
                    Path = "/admin/chatbot",
                    Icon = "MessageCircleQuestion",
                    SortOrder = (progressReports?.SortOrder ?? 0) + 1,
                    IsActive = true,
                    RequiredModule = PermissionModule.Communication.ToString(),
                });
            }

            if (!context.MenuItems.Local.Any(m => m.Portal == "teacher" && m.Path == "/teacher/doubts") &&
                !await context.MenuItems.AnyAsync(m => m.Portal == "teacher" && m.Path == "/teacher/doubts"))
            {
                var demoFeedback = await context.MenuItems
                    .FirstOrDefaultAsync(m => m.Portal == "teacher" && m.Path == "/teacher/demo-feedback");

                context.MenuItems.Add(new MenuItem
                {
                    Portal = "teacher",
                    Section = "Teaching",
                    SectionOrder = demoFeedback?.SectionOrder ?? 0,
                    Label = "Student Doubts",
                    Path = "/teacher/doubts",
                    Icon = "MessageCircleQuestion",
                    SortOrder = (demoFeedback?.SortOrder ?? 0) + 1,
                    IsActive = true,
                    RequiredModule = PermissionModule.Communication.ToString(),
                });
            }
        }

        /// <summary>Adds the owner-facing AI intelligence page to databases seeded before it existed.</summary>
        /// <summary>
        /// Admin > API &amp; Website: ready-to-copy public API links and the embeddable demo-booking form. Sits under
        /// Settings &amp; Branding, gated on the Settings module. Idempotent per path.
        /// </summary>
        private static async Task EnsureApiMenuAsync(MeetToManageDbContext context)
        {
            if (context.MenuItems.Local.Any(m => m.Portal == "admin" && m.Path == "/admin/api") ||
                await context.MenuItems.AnyAsync(m => m.Portal == "admin" && m.Path == "/admin/api")) return;

            var settings = await context.MenuItems.FirstOrDefaultAsync(m => m.Portal == "admin" && m.Path == "/admin/settings");
            context.MenuItems.Add(new MenuItem
            {
                Portal = "admin", Section = settings?.Section ?? "System", SectionOrder = settings?.SectionOrder ?? 9,
                Label = "API & Website", Path = "/admin/api", Icon = "Plug",
                SortOrder = (settings?.SortOrder ?? 0) + 1, IsActive = true,
                RequiredModule = PermissionModule.Settings.ToString(),
            });
        }

        private static async Task EnsureAiInsightsMenuAsync(MeetToManageDbContext context)
        {
            if (context.MenuItems.Local.Any(m => m.Portal == "admin" && m.Path == "/admin/ai-insights") ||
                await context.MenuItems.AnyAsync(m => m.Portal == "admin" && m.Path == "/admin/ai-insights")) return;

            var reports = await context.MenuItems.FirstOrDefaultAsync(m => m.Portal == "admin" && m.Path == "/admin/reports");
            context.MenuItems.Add(new MenuItem
            {
                Portal = "admin", Section = "Insights", SectionOrder = reports?.SectionOrder ?? 4,
                Label = "AI Insights", Path = "/admin/ai-insights", Icon = "Sparkles",
                SortOrder = (reports?.SortOrder ?? 0) + 1, IsActive = true,
                RequiredModule = PermissionModule.ReportsAnalytics.ToString(),
            });
        }

        /// <summary>
        /// Starter FAQ knowledge base for the "Ask a Doubt" chatbot — without this, a fresh
        /// database has zero FAQs and every question (including a plain "hi") falls through
        /// to teacher escalation, which is technically correct but useless out of the box.
        /// Only runs once: skipped entirely once any ChatFaq row exists, so an admin's own
        /// edits/deletes here are never re-added or overwritten on the next startup.
        /// </summary>
        private static async Task SeedChatFaqsAsync(MeetToManageDbContext context)
        {
            if (context.ChatFaqs.Local.Count > 0 || await context.ChatFaqs.AnyAsync())
            {
                return;
            }

            (string Question, string Answer, string Keywords, string Category)[] seeds =
            [
                ("How do I join my live class?",
                 "Go to Schedule & Live Class (or My Classes if you're a teacher) and tap \"Join\" once the session shows as live — it opens a few minutes before the scheduled start time.",
                 "join, live, class, session, meeting, link", "Classes"),
                ("How do I schedule a demo class?",
                 "Demo scheduling is handled by our Admission team — reach out via the contact details on your enrollment confirmation, or ask here and a teacher will follow up to arrange a time.",
                 "schedule, demo, trial, book, appointment", "Classes"),
                ("How do I pay my fees?",
                 "Open Payments & Billing from your portal menu, pick the invoice, and pay by card, UPI, or bank transfer. You'll get a receipt by email once it clears.",
                 "pay, fees, fee, billing, invoice, payment, money", "Billing"),
                ("I forgot my password, what do I do?",
                 "Use \"Forgot password\" on the login screen to reset it by email. If you don't get the email within a few minutes, check your spam folder or contact your coordinator.",
                 "forgot, password, pin, login, reset, locked, access", "Account"),
                ("Where can I find recordings of past classes?",
                 "Recordings live under Recordings in your portal menu, listed by course and date, usually available within a couple of hours after the class ends.",
                 "recording, recordings, video, past, missed, replay", "Classes"),
                ("How do I check attendance?",
                 "Attendance & Records shows every session's status. Teachers mark it right after class; it usually reflects within a few minutes.",
                 "attendance, present, absent, records", "Classes"),
                ("How do I contact my teacher?",
                 "Use Notifications & Reports to message through the platform, or ask during your next live class — teachers don't share personal contact details directly.",
                 "contact, teacher, message, talk, reach", "Communication"),
                ("Where do I get homework or study resources?",
                 "Check Resources in your portal menu — teachers upload homework, worksheets and study material there, organized by course.",
                 "homework, resources, worksheet, study, material, assignment", "Classes"),
            ];

            for (var i = 0; i < seeds.Length; i++)
            {
                var (question, answer, keywords, category) = seeds[i];
                context.ChatFaqs.Add(new ChatFaq
                {
                    Question = question,
                    Answer = answer,
                    Keywords = keywords,
                    Category = category,
                    IsActive = true,
                    SortOrder = i,
                });
            }
        }

        /// <summary>
        /// Widens the chatbot's free, rule-based coverage with more common doubts, added after
        /// the original starter set shipped. SeedChatFaqsAsync only ever runs once (it bails
        /// the instant any ChatFaq row exists), so new starter entries need their own
        /// idempotent, per-question backfill here instead of just growing that seed array.
        /// </summary>
        private static async Task EnsureAdditionalChatFaqsAsync(MeetToManageDbContext context)
        {
            (string Question, string Answer, string Keywords, string Category)[] additions =
            [
                ("My audio or video isn't working during class",
                 "Refresh the page and rejoin first — that fixes it most of the time. Otherwise check your browser has given the site camera/microphone permission, and that no other app (Zoom, another tab) is already using your camera or mic.",
                 "audio, video, mic, microphone, camera, sound, hear, see, not working", "Classes"),
                ("How do I use the whiteboard in class?",
                 "The whiteboard opens automatically inside the live classroom. Your teacher controls who can draw — if you can't, ask them to give you board access during the session.",
                 "whiteboard, draw, board, write", "Classes"),
                ("How does the quiz during class work?",
                 "When a teacher launches a live quiz, it pops up automatically in your classroom window — just pick your answer before time runs out. There's nothing to open separately.",
                 "quiz, test, question, live quiz", "Classes"),
                ("Can I get a refund if I cancel?",
                 "Refund and cancellation requests are reviewed case-by-case — raise it here or with Admission and a teacher/admin will get back to you with the details for your enrollment.",
                 "refund, cancel, cancellation, money back", "Billing"),
                ("How do I add another child to my account?",
                 "Use Add Child from your parent portal menu to enroll a sibling under the same account — you'll see both children from the same login afterward.",
                 "add child, sibling, another child, second child, enroll", "Account"),
                ("How do I request leave as a teacher?",
                 "Use Leave Management in your portal menu to submit a request with your dates — your coordinator gets notified and approves or declines it there.",
                 "leave, time off, absence, sick, vacation", "Account"),
                ("When will I get my payout?",
                 "Check My Payout in your portal menu for the schedule and status of your upcoming payout — it's calculated from your completed, attendance-confirmed classes.",
                 "payout, salary, payment, earn, earnings, paid", "Billing"),
                ("What if my internet disconnects during class?",
                 "Just rejoin the same class link as soon as you're back online — the session keeps running, and you'll rejoin right where it is. Recordings are also available afterward if you miss too much.",
                 "internet, disconnect, connection, dropped, lost, reconnect", "Classes"),
            ];

            var existingQuestions = (context.ChatFaqs.Local.Count > 0 ? context.ChatFaqs.Local.AsEnumerable() : [])
                .Concat(await context.ChatFaqs.ToListAsync())
                .Select(f => f.Question)
                .ToHashSet();

            var nextSortOrder = (context.ChatFaqs.Local.Count > 0 ? context.ChatFaqs.Local.Max(f => (int?)f.SortOrder) : null)
                ?? await context.ChatFaqs.MaxAsync(f => (int?)f.SortOrder)
                ?? -1;
            nextSortOrder++;

            foreach (var (question, answer, keywords, category) in additions)
            {
                if (existingQuestions.Contains(question))
                {
                    continue;
                }

                context.ChatFaqs.Add(new ChatFaq
                {
                    Question = question,
                    Answer = answer,
                    Keywords = keywords,
                    Category = category,
                    IsActive = true,
                    SortOrder = nextSortOrder++,
                });
            }
        }

        /// <summary>
        /// Retrofits the "Store Inquiries" admin menu item into a database that was seeded
        /// before it existed (mirrors EnsureProgressReportsMenuAsync). Fresh databases already
        /// get it from MenuSeedItems(); this only fires for pre-existing ones.
        /// </summary>
        private static async Task EnsureStoreInquiriesMenuAsync(MeetToManageDbContext context)
        {
            if (context.MenuItems.Local.Any(m => m.Portal == "admin" && m.Path == "/admin/store-inquiries") ||
                await context.MenuItems.AnyAsync(m => m.Portal == "admin" && m.Path == "/admin/store-inquiries"))
            {
                return;
            }

            var enrollmentReview = await context.MenuItems
                .FirstOrDefaultAsync(m => m.Portal == "admin" && m.Path == "/admin/enrollments");

            context.MenuItems.Add(new MenuItem
            {
                Portal = "admin",
                Section = "People",
                SectionOrder = enrollmentReview?.SectionOrder ?? 2,
                Label = "Store Inquiries",
                Path = "/admin/store-inquiries",
                Icon = "ShoppingBag",
                SortOrder = (enrollmentReview?.SortOrder ?? 0) + 1,
                IsActive = true,
                RequiredModule = PermissionModule.Admission.ToString(),
            });
        }

        /// <summary>
        /// Retrofits the Admin "Leave Management" and "Teacher Availability" menu items into a
        /// database that was seeded before this method existed. These two screens
        /// (/admin/leave, /admin/availability) have been live routes in the frontend all
        /// along, but were never part of the Admin portal's own menu seed — only the
        /// teacher's own Leave Management and the coordinator's own Teacher Availability
        /// were — so an Admin account could reach both pages directly by URL but never saw a
        /// sidebar link to either of them. Fresh databases already get both from
        /// MenuSeedItems(); this only fires for pre-existing ones.
        /// </summary>
        private static async Task EnsureAdminLeaveAndAvailabilityMenuAsync(MeetToManageDbContext context)
        {
            var storeInquiries = await context.MenuItems
                .FirstOrDefaultAsync(m => m.Portal == "admin" && m.Path == "/admin/store-inquiries");
            var sectionOrder = storeInquiries?.SectionOrder ?? 2;
            var nextSortOrder = (storeInquiries?.SortOrder ?? 0) + 1;

            if (!context.MenuItems.Local.Any(m => m.Portal == "admin" && m.Path == "/admin/leave") &&
                !await context.MenuItems.AnyAsync(m => m.Portal == "admin" && m.Path == "/admin/leave"))
            {
                context.MenuItems.Add(new MenuItem
                {
                    Portal = "admin",
                    Section = "People",
                    SectionOrder = sectionOrder,
                    Label = "Leave Management",
                    Path = "/admin/leave",
                    Icon = "CalendarOff",
                    SortOrder = nextSortOrder++,
                    IsActive = true,
                    RequiredModule = PermissionModule.LeaveManagement.ToString(),
                });
            }

            if (!context.MenuItems.Local.Any(m => m.Portal == "admin" && m.Path == "/admin/availability") &&
                !await context.MenuItems.AnyAsync(m => m.Portal == "admin" && m.Path == "/admin/availability"))
            {
                context.MenuItems.Add(new MenuItem
                {
                    Portal = "admin",
                    Section = "People",
                    SectionOrder = sectionOrder,
                    Label = "Teacher Availability",
                    Path = "/admin/availability",
                    Icon = "CalendarRange",
                    SortOrder = nextSortOrder,
                    IsActive = true,
                    RequiredModule = PermissionModule.SessionCalendarManagement.ToString(),
                });
            }
        }

        /// <summary>
        /// Retrofits the Teacher's own "Recordings" menu item into a database that was seeded
        /// before this method existed. /teacher/recordings has been a real, working route
        /// (TeacherRecordings.tsx) all along, but the Teaching section's own seed never
        /// included it -- only the Parent portal's Recordings item did -- so a teacher account
        /// could reach the page directly by URL but had no sidebar link to it. Fresh databases
        /// already get it from MenuSeedItems(); this only fires for pre-existing ones.
        /// </summary>
        private static async Task EnsureTeacherRecordingsMenuAsync(MeetToManageDbContext context)
        {
            const string path = "/teacher/recordings";
            if (context.MenuItems.Local.Any(m => m.Portal == "teacher" && m.Path == path) ||
                await context.MenuItems.AnyAsync(m => m.Portal == "teacher" && m.Path == path))
            {
                return;
            }

            var attendance = await context.MenuItems
                .FirstOrDefaultAsync(m => m.Portal == "teacher" && m.Path == "/teacher/attendance");
            if (attendance is null)
            {
                return; // no Teaching section item to anchor after (unexpected) — nothing sensible to append after
            }

            // Insert right after Attendance & Records, shifting Demo Feedback/Student Doubts
            // (and anything else in the section after them) up by one — matches TEACHER_NAV's
            // own ordering (My Classes, Attendance & Records, Recordings, Demo Feedback, ...)
            // rather than just tacking it onto the end of the section.
            var toShift = await context.MenuItems
                .Where(m => m.Portal == "teacher" && m.Section == "Teaching" && m.SortOrder > attendance.SortOrder)
                .ToListAsync();
            foreach (var item in toShift)
            {
                item.SortOrder += 1;
            }

            context.MenuItems.Add(new MenuItem
            {
                Portal = "teacher",
                Section = "Teaching",
                SectionOrder = attendance.SectionOrder,
                Label = "Recordings",
                Path = path,
                Icon = "Video",
                SortOrder = attendance.SortOrder + 1,
                IsActive = true,
                RequiredModule = PermissionModule.SessionCalendarManagement.ToString(),
            });
        }

        /// <summary>
        /// Retrofits the Admin "Recordings" menu item (AdminRecordings.tsx, /admin/recordings)
        /// into a database that was seeded before this item existed. Mirrors
        /// EnsureTeacherRecordingsMenuAsync -- this only fires for pre-existing databases;
        /// fresh ones already get it from MenuSeedItems(). Admin previously had no
        /// institution-wide view of registered recordings -- deleting a stray/wrong one
        /// meant opening the right class's own row in Sessions first, one at a time.
        /// </summary>
        private static async Task EnsureAdminRecordingsMenuAsync(MeetToManageDbContext context)
        {
            const string path = "/admin/recordings";
            if (context.MenuItems.Local.Any(m => m.Portal == "admin" && m.Path == path) ||
                await context.MenuItems.AnyAsync(m => m.Portal == "admin" && m.Path == path))
            {
                return;
            }

            var sessions = await context.MenuItems
                .FirstOrDefaultAsync(m => m.Portal == "admin" && m.Path == "/admin/sessions");
            if (sessions is null)
            {
                return; // no Academics section item to anchor after (unexpected) — nothing sensible to append after
            }

            // Insert right after Sessions, shifting Quiz Bank (and anything else in the
            // section after it) up by one — matches the fresh-seed ordering in MenuSeedItems().
            var toShift = await context.MenuItems
                .Where(m => m.Portal == "admin" && m.Section == "Academics" && m.SortOrder > sessions.SortOrder)
                .ToListAsync();
            foreach (var item in toShift)
            {
                item.SortOrder += 1;
            }

            context.MenuItems.Add(new MenuItem
            {
                Portal = "admin",
                Section = "Academics",
                SectionOrder = sessions.SectionOrder,
                Label = "Recordings",
                Path = path,
                Icon = "Video",
                SortOrder = sessions.SortOrder + 1,
                IsActive = true,
                RequiredModule = PermissionModule.SessionCalendarManagement.ToString(),
            });
        }

        /// <summary>
        /// Retrofits the Coordinator "Recordings" menu item (/coordinator/recordings, the same
        /// AdminRecordings.tsx page every Sub Admin-type portal mounts) into a database seeded
        /// before it existed. The coordinator's only path to a recording used to be opening a
        /// completed session on the Calendar one at a time. Anchored right after the portal's
        /// own "Sessions" item; fresh databases get it from MenuSeedItems().
        /// </summary>
        private static async Task EnsureCoordinatorRecordingsMenuAsync(MeetToManageDbContext context)
        {
            const string path = "/coordinator/recordings";
            if (context.MenuItems.Local.Any(m => m.Portal == "coordinator" && m.Path == path) ||
                await context.MenuItems.AnyAsync(m => m.Portal == "coordinator" && m.Path == path))
            {
                return;
            }

            var sessions = await context.MenuItems
                .FirstOrDefaultAsync(m => m.Portal == "coordinator" && m.Path == "/coordinator/sessions");
            if (sessions is null)
            {
                return; // no Sessions item to anchor after (unexpected) — nothing sensible to append after
            }

            var toShift = await context.MenuItems
                .Where(m => m.Portal == "coordinator" && m.Section == sessions.Section && m.SortOrder > sessions.SortOrder)
                .ToListAsync();
            foreach (var item in toShift)
            {
                item.SortOrder += 1;
            }

            context.MenuItems.Add(new MenuItem
            {
                Portal = "coordinator",
                Section = sessions.Section,
                SectionOrder = sessions.SectionOrder,
                Label = "Recordings",
                Path = path,
                Icon = "Video",
                SortOrder = sessions.SortOrder + 1,
                IsActive = true,
                RequiredModule = PermissionModule.SessionCalendarManagement.ToString(),
            });
        }

        /// <summary>
        /// Retrofits the Admission "Payment Tracking" menu item into a database that was
        /// seeded before it existed. It's been in MenuSeedItems() (fresh-database seed) all
        /// along, and /admission/payments (AdmissionPayments.tsx) has been a real, working
        /// route the whole time -- but a database seeded before this row was added to
        /// MenuSeedItems() never got it backfilled, leaving an Admission account with no
        /// sidebar link to it despite the page working fine if reached directly by URL.
        /// </summary>
        private static async Task EnsureAdmissionPaymentTrackingMenuAsync(MeetToManageDbContext context)
        {
            const string path = "/admission/payments";
            if (context.MenuItems.Local.Any(m => m.Portal == "admission" && m.Path == path) ||
                await context.MenuItems.AnyAsync(m => m.Portal == "admission" && m.Path == path))
            {
                return;
            }

            var leads = await context.MenuItems
                .FirstOrDefaultAsync(m => m.Portal == "admission" && m.Path == "/admission/leads");
            if (leads is null)
            {
                return; // no CRM section item to anchor after (unexpected) — nothing sensible to append after
            }

            context.MenuItems.Add(new MenuItem
            {
                Portal = "admission",
                Section = "CRM",
                SectionOrder = leads.SectionOrder,
                Label = "Payment Tracking",
                Path = path,
                Icon = "Link2",
                SortOrder = leads.SortOrder + 1,
                IsActive = true,
                RequiredModule = PermissionModule.BillingFinance.ToString(),
            });
        }

        /// <summary>
        /// Retrofits the "Teacher Assignment" menu item (/…/demo-teacher-assignment,
        /// DemoTeacherAssignment.tsx) across every portal that routes to it -- Admission,
        /// Coordinator, Management and Sub Admin all register the same route in App.tsx, but
        /// none of their menu seeds ever included a link to it (unlike Demo Scheduling,
        /// Payment Tracking, etc., which sit right next to it in each portal's own Pipeline /
        /// Delegated Work section). Anchored right after each portal's own "Demo Scheduling"
        /// item, wherever that happens to already be, rather than a hardcoded position --
        /// these 4 portals' menu rows are largely backfilled by other ad-hoc patch methods
        /// over time, so their exact section/sort layout isn't something to assume here.
        /// </summary>
        private static async Task EnsureTeacherAssignmentMenuAsync(MeetToManageDbContext context)
        {
            const string path = "demo-teacher-assignment";
            var label = "Teacher Assignment";

            foreach (var portal in new[] { "admission", "coordinator", "management", "subadmin" })
            {
                var fullPath = $"/{portal}/{path}";
                if (context.MenuItems.Local.Any(m => m.Portal == portal && m.Path == fullPath) ||
                    await context.MenuItems.AnyAsync(m => m.Portal == portal && m.Path == fullPath))
                {
                    continue;
                }

                var demoScheduling = await context.MenuItems
                    .FirstOrDefaultAsync(m => m.Portal == portal && m.Path == $"/{portal}/demo-scheduling");
                if (demoScheduling is null)
                {
                    continue; // this portal doesn't have Demo Scheduling seeded yet either — nothing sensible to anchor after
                }

                var siblings = await context.MenuItems
                    .Where(m => m.Portal == portal && m.Section == demoScheduling.Section && m.SortOrder > demoScheduling.SortOrder)
                    .ToListAsync();
                foreach (var sibling in siblings)
                {
                    sibling.SortOrder += 1;
                }

                context.MenuItems.Add(new MenuItem
                {
                    Portal = portal,
                    Section = demoScheduling.Section,
                    SectionOrder = demoScheduling.SectionOrder,
                    Label = label,
                    Path = fullPath,
                    Icon = "UserCog",
                    SortOrder = demoScheduling.SortOrder + 1,
                    IsActive = true,
                    RequiredModule = PermissionModule.Admission.ToString(),
                });
            }
        }

        /// <summary>
        /// Retrofits the "Recordings" parent menu item (mirrors EnsureProgressReportsMenuAsync).
        /// Fresh databases already get it from MenuSeedItems(); a pre-existing one only had
        /// "Resources &amp; Recordings" → /parent/resources, whose own Recordings tab actually
        /// reads a different, unrelated data source (the generic Resource library, not
        /// SessionRecording) — so this also renames that older row back to plain "Resources"
        /// (only if it still has its original label, so a since-hand-edited one is left alone)
        /// to stop the two screens claiming the same name for two different things.
        /// </summary>
        private static async Task EnsureParentRecordingsMenuAsync(MeetToManageDbContext context)
        {
            var resources = await context.MenuItems
                .FirstOrDefaultAsync(m => m.Portal == "parent" && m.Path == "/parent/resources");
            if (resources is not null && resources.Label == "Resources & Recordings")
            {
                resources.Label = "Resources";
            }

            if (context.MenuItems.Local.Any(m => m.Portal == "parent" && m.Path == "/parent/recordings") ||
                await context.MenuItems.AnyAsync(m => m.Portal == "parent" && m.Path == "/parent/recordings"))
            {
                return;
            }

            context.MenuItems.Add(new MenuItem
            {
                Portal = "parent",
                Section = "Learning",
                SectionOrder = resources?.SectionOrder ?? 0,
                Label = "Recordings",
                Path = "/parent/recordings",
                Icon = "Video",
                SortOrder = (resources?.SortOrder ?? 0) + 1,
                IsActive = true,
                RequiredModule = PermissionModule.ContentAccessManagement.ToString(),
            });
        }

        /// <summary>
        /// SeedEmailTemplatesAsync is insert-only, so a live DB that predates this template
        /// never picks it up on its own — inserts just the "progress-report" row if missing.
        /// </summary>
        private static async Task EnsureProgressReportEmailTemplateAsync(MeetToManageDbContext context)
        {
            if (context.EmailTemplates.Local.Any(t => t.Key == "progress-report") ||
                await context.EmailTemplates.AnyAsync(t => t.Key == "progress-report"))
            {
                return;
            }

            var seed = EmailTemplateSeedData.All.First(s => s.Key == "progress-report");
            context.EmailTemplates.Add(new EmailTemplate
            {
                Key = seed.Key,
                Name = seed.Name,
                Description = seed.Description,
                Category = seed.Category,
                Subject = seed.Subject,
                HtmlBody = seed.HtmlBody,
                PlaceholdersJson = JsonSerializer.Serialize(seed.Placeholders),
                IsActive = true,
                IsSystem = true,
            });
        }

        /// <summary>
        /// SeedEmailTemplatesAsync is insert-only, so a live DB that predates the batch payment
        /// plan feature never picks these up on its own — inserts the
        /// "payment-plan-reminder-sessions" / "payment-plan-reminder-date" rows if missing,
        /// mirroring EnsureProgressReportEmailTemplateAsync.
        /// </summary>
        /// <summary>
        /// Insert-if-missing for the enrollment notification templates (SeedEmailTemplatesAsync only
        /// fills an empty table), mirroring EnsurePaymentPlanReminderEmailTemplatesAsync.
        /// </summary>
        private static async Task EnsureEnrollmentNotificationEmailTemplatesAsync(MeetToManageDbContext context)
        {
            foreach (var key in new[] { "enrollment-submitted-staff", "enrollment-approved-parent" })
            {
                if (context.EmailTemplates.Local.Any(t => t.Key == key) || await context.EmailTemplates.AnyAsync(t => t.Key == key))
                {
                    continue;
                }
                var seed = EmailTemplateSeedData.All.First(s => s.Key == key);
                context.EmailTemplates.Add(new EmailTemplate
                {
                    Key = seed.Key,
                    Name = seed.Name,
                    Description = seed.Description,
                    Category = seed.Category,
                    Subject = seed.Subject,
                    HtmlBody = seed.HtmlBody,
                    PlaceholdersJson = JsonSerializer.Serialize(seed.Placeholders),
                    IsActive = true,
                    IsSystem = true,
                });
            }
            await context.SaveChangesAsync();
        }

        private static async Task EnsurePaymentPlanReminderEmailTemplatesAsync(MeetToManageDbContext context)
        {
            foreach (var key in new[] { "payment-plan-reminder-sessions", "payment-plan-reminder-date" })
            {
                if (context.EmailTemplates.Local.Any(t => t.Key == key) ||
                    await context.EmailTemplates.AnyAsync(t => t.Key == key))
                {
                    continue;
                }

                var seed = EmailTemplateSeedData.All.First(s => s.Key == key);
                context.EmailTemplates.Add(new EmailTemplate
                {
                    Key = seed.Key,
                    Name = seed.Name,
                    Description = seed.Description,
                    Category = seed.Category,
                    Subject = seed.Subject,
                    HtmlBody = seed.HtmlBody,
                    PlaceholdersJson = JsonSerializer.Serialize(seed.Placeholders),
                    IsActive = true,
                    IsSystem = true,
                });
            }
        }

        /// <summary>
        /// SeedEmailTemplatesAsync is insert-only, so a live DB that predates the fixed
        /// per-teacher demo meeting link feature never picks this up on its own — inserts just
        /// the "demo-scheduled-teacher" row if missing, mirroring EnsureProgressReportEmailTemplateAsync.
        /// </summary>
        private static async Task EnsureDemoScheduledTeacherEmailTemplateAsync(MeetToManageDbContext context)
        {
            if (context.EmailTemplates.Local.Any(t => t.Key == "demo-scheduled-teacher") ||
                await context.EmailTemplates.AnyAsync(t => t.Key == "demo-scheduled-teacher"))
            {
                return;
            }

            var seed = EmailTemplateSeedData.All.First(s => s.Key == "demo-scheduled-teacher");
            context.EmailTemplates.Add(new EmailTemplate
            {
                Key = seed.Key,
                Name = seed.Name,
                Description = seed.Description,
                Category = seed.Category,
                Subject = seed.Subject,
                HtmlBody = seed.HtmlBody,
                PlaceholdersJson = JsonSerializer.Serialize(seed.Placeholders),
                IsActive = true,
                IsSystem = true,
            });
        }

        /// <summary>Inserts the "parent-feedback-received" alert template into a DB seeded before it existed.</summary>
        private static async Task EnsureParentFeedbackEmailTemplateAsync(MeetToManageDbContext context)
        {
            const string key = "parent-feedback-received";
            if (context.EmailTemplates.Local.Any(t => t.Key == key) || await context.EmailTemplates.AnyAsync(t => t.Key == key))
            {
                return;
            }

            var seed = EmailTemplateSeedData.All.First(s => s.Key == key);
            context.EmailTemplates.Add(new EmailTemplate
            {
                Key = seed.Key,
                Name = seed.Name,
                Description = seed.Description,
                Category = seed.Category,
                Subject = seed.Subject,
                HtmlBody = seed.HtmlBody,
                PlaceholdersJson = JsonSerializer.Serialize(seed.Placeholders),
                IsActive = true,
                IsSystem = true,
            });
        }

        /// <summary>
        /// Adds the "Parent Feedback" page to the Admin (People) and Admission (Insights) menus in a
        /// DB seeded before it existed. Gated on the Admission module, same as the demo-feedback
        /// screens next to it, so who sees it stays admin-configurable through Roles and Permissions.
        /// </summary>
        /// <summary>Adds "Homework &amp; Tests" to the Teacher, Parent and Admin menus in a DB seeded before it existed.</summary>
        private static async Task EnsureHomeworkMenusAsync(MeetToManageDbContext context)
        {
            foreach (var (portal, anchorPath, module) in new[]
            {
                ("teacher", "/teacher/attendance", PermissionModule.SessionCalendarManagement),
                ("parent", "/parent/schedule", PermissionModule.SessionCalendarManagement),
                ("admin", "/admin/quiz-bank", PermissionModule.CourseBatchManagement),
            })
            {
                var path = $"/{portal}/homework";
                if (context.MenuItems.Local.Any(m => m.Portal == portal && m.Path == path) ||
                    await context.MenuItems.AnyAsync(m => m.Portal == portal && m.Path == path))
                {
                    continue;
                }

                var anchor = await context.MenuItems.FirstOrDefaultAsync(m => m.Portal == portal && m.Path == anchorPath);
                if (anchor is null)
                {
                    continue;
                }

                context.MenuItems.Add(new MenuItem
                {
                    Portal = portal,
                    Section = anchor.Section,
                    SectionOrder = anchor.SectionOrder,
                    Label = "Homework & Tests",
                    Path = path,
                    Icon = "BookOpenCheck",
                    SortOrder = anchor.SortOrder + 1,
                    IsActive = true,
                    RequiredModule = module.ToString(),
                });
            }
        }

        /// <summary>Adds Mito usage and flagged-answer review to the Admin and Teacher menus in a DB seeded before it existed.</summary>
        private static async Task EnsureMitoReviewMenusAsync(MeetToManageDbContext context)
        {
            foreach (var (portal, anchorPath, path, label, module) in new[]
            {
                ("admin", "/admin/ai-insights", "/admin/mito-insights", "Mito Insights", PermissionModule.ReportsAnalytics),
                ("teacher", "/teacher/doubts", "/teacher/mito-review", "Mito Review", PermissionModule.SessionCalendarManagement),
            })
            {
                if (context.MenuItems.Local.Any(m => m.Portal == portal && m.Path == path) ||
                    await context.MenuItems.AnyAsync(m => m.Portal == portal && m.Path == path))
                {
                    continue;
                }

                var anchor = await context.MenuItems.FirstOrDefaultAsync(m => m.Portal == portal && m.Path == anchorPath);
                if (anchor is null)
                {
                    continue;
                }

                context.MenuItems.Add(new MenuItem
                {
                    Portal = portal,
                    Section = anchor.Section,
                    SectionOrder = anchor.SectionOrder,
                    Label = label,
                    Path = path,
                    Icon = "Sparkles",
                    SortOrder = anchor.SortOrder + 1,
                    IsActive = true,
                    RequiredModule = module.ToString(),
                });
            }
        }

        /// <summary>Adds completion certificates to the Admin and Parent menus in a DB seeded before they existed.</summary>
        private static async Task EnsureCertificateMenusAsync(MeetToManageDbContext context)
        {
            foreach (var (portal, anchorPath, module) in new[]
            {
                ("admin", "/admin/homework", (PermissionModule?)PermissionModule.CourseBatchManagement),
                ("parent", "/parent/homework", null),
            })
            {
                var path = $"/{portal}/certificates";
                if (context.MenuItems.Local.Any(m => m.Portal == portal && m.Path == path) ||
                    await context.MenuItems.AnyAsync(m => m.Portal == portal && m.Path == path))
                {
                    continue;
                }

                var anchor = context.MenuItems.Local.FirstOrDefault(m => m.Portal == portal && m.Path == anchorPath)
                    ?? await context.MenuItems.FirstOrDefaultAsync(m => m.Portal == portal && m.Path == anchorPath);
                if (anchor is null)
                {
                    continue;
                }

                context.MenuItems.Add(new MenuItem
                {
                    Portal = portal,
                    Section = anchor.Section,
                    SectionOrder = anchor.SectionOrder,
                    Label = "Certificates",
                    Path = path,
                    Icon = "Award",
                    SortOrder = anchor.SortOrder + 1,
                    IsActive = true,
                    RequiredModule = module?.ToString(),
                });
            }
        }

        /// <summary>Adds the batch waitlist to the Admission and Admin menus in a DB seeded before it existed.</summary>
        private static async Task EnsureWaitlistMenusAsync(MeetToManageDbContext context)
        {
            foreach (var (portal, anchorPath) in new[] { ("admission", "/admission/conversion"), ("admin", "/admin/certificates") })
            {
                var path = $"/{portal}/waitlist";
                if (context.MenuItems.Local.Any(m => m.Portal == portal && m.Path == path) ||
                    await context.MenuItems.AnyAsync(m => m.Portal == portal && m.Path == path))
                {
                    continue;
                }

                var anchor = context.MenuItems.Local.FirstOrDefault(m => m.Portal == portal && m.Path == anchorPath)
                    ?? await context.MenuItems.FirstOrDefaultAsync(m => m.Portal == portal && m.Path == anchorPath);
                if (anchor is null)
                {
                    continue;
                }

                context.MenuItems.Add(new MenuItem
                {
                    Portal = portal,
                    Section = anchor.Section,
                    SectionOrder = anchor.SectionOrder,
                    Label = "Batch Waitlist",
                    Path = path,
                    Icon = "ListOrdered",
                    SortOrder = anchor.SortOrder + 1,
                    IsActive = true,
                    RequiredModule = PermissionModule.Admission.ToString(),
                });
            }
        }

        /// <summary>Adds "Discounts" to the Admin Finance menu in a DB seeded before it existed.</summary>
        private static async Task EnsureDiscountMenusAsync(MeetToManageDbContext context)
        {
            const string path = "/admin/discounts";
            if (context.MenuItems.Local.Any(m => m.Portal == "admin" && m.Path == path) ||
                await context.MenuItems.AnyAsync(m => m.Portal == "admin" && m.Path == path))
            {
                return;
            }

            var anchor = context.MenuItems.Local.FirstOrDefault(m => m.Portal == "admin" && m.Path == "/admin/fee-suspension")
                ?? await context.MenuItems.FirstOrDefaultAsync(m => m.Portal == "admin" && m.Path == "/admin/fee-suspension");
            if (anchor is null)
            {
                return;
            }

            context.MenuItems.Add(new MenuItem
            {
                Portal = "admin",
                Section = anchor.Section,
                SectionOrder = anchor.SectionOrder,
                Label = "Discounts",
                Path = path,
                Icon = "Percent",
                SortOrder = anchor.SortOrder + 1,
                IsActive = true,
                RequiredModule = PermissionModule.BillingFinance.ToString(),
            });
        }

        private static async Task EnsureParentFeedbackMenusAsync(MeetToManageDbContext context)
        {
            foreach (var (portal, anchorPath, section) in new[]
            {
                ("admin", "/admin/store-inquiries", "People"),
                ("admission", "/admission/reports", "Insights"),
            })
            {
                var path = $"/{portal}/parent-feedback";
                if (context.MenuItems.Local.Any(m => m.Portal == portal && m.Path == path) ||
                    await context.MenuItems.AnyAsync(m => m.Portal == portal && m.Path == path))
                {
                    continue;
                }

                var anchor = await context.MenuItems.FirstOrDefaultAsync(m => m.Portal == portal && m.Path == anchorPath);
                if (anchor is null)
                {
                    continue;
                }

                context.MenuItems.Add(new MenuItem
                {
                    Portal = portal,
                    Section = section,
                    SectionOrder = anchor.SectionOrder,
                    Label = "Parent Feedback",
                    Path = path,
                    Icon = "Star",
                    SortOrder = anchor.SortOrder + 1,
                    IsActive = true,
                    RequiredModule = PermissionModule.Admission.ToString(),
                });
            }
        }

        /// <summary>
        /// Adds "Payout Approvals" (short classes waiting for a full / partial / no-payout
        /// decision) to the Admin, Management and Founder menus in a DB seeded before it existed,
        /// gated on the Payouts module like Teacher Payouts next to it.
        /// </summary>
        private static async Task EnsurePayoutApprovalsMenusAsync(MeetToManageDbContext context)
        {
            foreach (var (portal, anchorPath) in new[]
            {
                ("admin", "/admin/payouts"),
                ("management", "/management/sessions"),
                ("executive", "/executive/payouts"),
            })
            {
                var path = $"/{portal}/payout-approvals";
                if (context.MenuItems.Local.Any(m => m.Portal == portal && m.Path == path) ||
                    await context.MenuItems.AnyAsync(m => m.Portal == portal && m.Path == path))
                {
                    continue;
                }

                var anchor = context.MenuItems.Local.FirstOrDefault(m => m.Portal == portal && m.Path == anchorPath)
                    ?? await context.MenuItems.FirstOrDefaultAsync(m => m.Portal == portal && m.Path == anchorPath);
                if (anchor is null)
                {
                    continue;
                }

                context.MenuItems.Add(new MenuItem
                {
                    Portal = portal,
                    Section = anchor.Section,
                    SectionOrder = anchor.SectionOrder,
                    Label = "Payout Approvals",
                    Path = path,
                    Icon = "ClipboardCheck",
                    SortOrder = anchor.SortOrder + 1,
                    IsActive = true,
                    RequiredModule = PermissionModule.Payouts.ToString(),
                });
            }
        }

        /// <summary>
        /// Staff leave, for a DB seeded before it existed: "My Leave" (always visible) in each
        /// admin-team portal, and "Staff Leave" review for Admin / Founder, gated on UserManagement.
        /// Admin also gets its own "My Leave" (client requirement: Admin can apply for leave too,
        /// alongside the "Staff Leave" review screen it already had) — reviewed only by Management,
        /// never by another Admin (StaffLeaveService.ReviewAsync's own carve-out).
        /// </summary>
        private static async Task EnsureStaffLeaveMenusAsync(MeetToManageDbContext context)
        {
            foreach (var (portal, anchorPath, label, slug, module) in new[]
            {
                ("subadmin", "/subadmin/audit-log", "My Leave", "my-leave", (string?)null),
                ("admission", "/admission/reports", "My Leave", "my-leave", null),
                ("coordinator", "/coordinator/sessions", "My Leave", "my-leave", null),
                ("management", "/management/sessions", "My Leave", "my-leave", null),
                ("admin", "/admin/leave", "Staff Leave", "staff-leave", PermissionModule.UserManagement.ToString()),
                ("executive", "/executive/leave", "Staff Leave", "staff-leave", PermissionModule.UserManagement.ToString()),
                ("admin", "/admin/staff-leave", "My Leave", "my-leave", (string?)null),
                ("executive", "/executive/staff-leave", "My Leave", "my-leave", null),
                // Teacher-leave review for the Sub Admin-type portals. Coordinator's preset has always
                // held LeaveManagement view+approve ("leave approval"), but only Admin/IT Admin/
                // Executive had a screen to use it on. Gated on the module, so it shows only for
                // accounts actually granted LeaveManagement.
                ("subadmin", "/subadmin/my-leave", "Leave Management", "leave", PermissionModule.LeaveManagement.ToString()),
                ("admission", "/admission/my-leave", "Leave Management", "leave", PermissionModule.LeaveManagement.ToString()),
                ("coordinator", "/coordinator/my-leave", "Leave Management", "leave", PermissionModule.LeaveManagement.ToString()),
                ("management", "/management/my-leave", "Leave Management", "leave", PermissionModule.LeaveManagement.ToString()),
            })
            {
                var path = $"/{portal}/{slug}";
                if (context.MenuItems.Local.Any(m => m.Portal == portal && m.Path == path) ||
                    await context.MenuItems.AnyAsync(m => m.Portal == portal && m.Path == path))
                {
                    continue;
                }

                var anchor = context.MenuItems.Local.FirstOrDefault(m => m.Portal == portal && m.Path == anchorPath)
                    ?? await context.MenuItems.FirstOrDefaultAsync(m => m.Portal == portal && m.Path == anchorPath);
                if (anchor is null)
                {
                    continue;
                }

                context.MenuItems.Add(new MenuItem
                {
                    Portal = portal,
                    Section = anchor.Section,
                    SectionOrder = anchor.SectionOrder,
                    Label = label,
                    Path = path,
                    Icon = "CalendarOff",
                    SortOrder = anchor.SortOrder + 1,
                    IsActive = true,
                    RequiredModule = module,
                });
            }
        }

        /// <summary>
        /// Staff pay (client requirement — fixed salary for Coordinator/Relationship
        /// Manager/Admin, collection percentage for Admission): "My Salary" (self-view, always
        /// visible) in every admin-team portal including Admin/Founder, and "Staff Payroll" (set
        /// / edit amounts) for Admin and Founder only, gated on Payouts.
        /// </summary>
        private static async Task EnsureStaffPayrollMenusAsync(MeetToManageDbContext context)
        {
            foreach (var (portal, anchorPath, label, slug, module) in new[]
            {
                ("subadmin", "/subadmin/my-leave", "My Salary", "my-salary", (string?)null),
                ("admission", "/admission/my-leave", "My Salary", "my-salary", null),
                ("coordinator", "/coordinator/my-leave", "My Salary", "my-salary", null),
                ("management", "/management/my-leave", "My Salary", "my-salary", null),
                ("admin", "/admin/my-leave", "My Salary", "my-salary", null),
                ("executive", "/executive/my-leave", "My Salary", "my-salary", null),
                ("admin", "/admin/payout-approvals", "Staff Payroll", "staff-payroll", PermissionModule.Payouts.ToString()),
                ("executive", "/executive/payout-approvals", "Staff Payroll", "staff-payroll", PermissionModule.Payouts.ToString()),
            })
            {
                var path = $"/{portal}/{slug}";
                if (context.MenuItems.Local.Any(m => m.Portal == portal && m.Path == path) ||
                    await context.MenuItems.AnyAsync(m => m.Portal == portal && m.Path == path))
                {
                    continue;
                }

                var anchor = context.MenuItems.Local.FirstOrDefault(m => m.Portal == portal && m.Path == anchorPath)
                    ?? await context.MenuItems.FirstOrDefaultAsync(m => m.Portal == portal && m.Path == anchorPath);
                if (anchor is null)
                {
                    continue;
                }

                context.MenuItems.Add(new MenuItem
                {
                    Portal = portal,
                    Section = anchor.Section,
                    SectionOrder = anchor.SectionOrder,
                    Label = label,
                    Path = path,
                    Icon = "Wallet",
                    SortOrder = anchor.SortOrder + 1,
                    IsActive = true,
                    RequiredModule = module,
                });
            }
        }

        /// <summary>Inserts the support-ticket, short-class payout-approval, parent-cancellation and staff-leave templates into a DB seeded before they existed.</summary>
        private static async Task EnsureSupportTicketEmailTemplatesAsync(MeetToManageDbContext context)
        {
            foreach (var key in new[] { "support-ticket-raised", "support-ticket-parent-replied", "support-ticket-updated", "short-class-payout-approval", "class-cancelled-by-parent", "staff-leave-submitted", "staff-leave-reviewed", "parent-enrollment-welcome" })
            {
                if (context.EmailTemplates.Local.Any(t => t.Key == key) || await context.EmailTemplates.AnyAsync(t => t.Key == key))
                {
                    continue;
                }

                var seed = EmailTemplateSeedData.All.First(s => s.Key == key);
                context.EmailTemplates.Add(new EmailTemplate
                {
                    Key = seed.Key,
                    Name = seed.Name,
                    Description = seed.Description,
                    Category = seed.Category,
                    Subject = seed.Subject,
                    HtmlBody = seed.HtmlBody,
                    PlaceholdersJson = JsonSerializer.Serialize(seed.Placeholders),
                    IsActive = true,
                    IsSystem = true,
                });
            }
        }

        /// <summary>
        /// Adds the games/resources library to Admin and Teacher menus. The dedicated module
        /// makes its visibility grantable in Roles &amp; Permissions instead of coupling it to
        /// course editing. Admin bypasses permission checks; other roles need View access.
        /// </summary>
        private static async Task EnsureLearningPluginsMenusAsync(MeetToManageDbContext context)
        {
            foreach (var (portal, anchorPath, path) in new[]
            {
                ("admin", "/admin/activity-bank", "/admin/learning-plugins"),
                ("teacher", "/teacher/attendance", "/teacher/learning-plugins"),
            })
            {
                var anchor = context.MenuItems.Local.FirstOrDefault(m => m.Portal == portal && m.Path == anchorPath)
                    ?? await context.MenuItems.FirstOrDefaultAsync(m => m.Portal == portal && m.Path == anchorPath);
                var existing = context.MenuItems.Local.FirstOrDefault(m => m.Portal == portal && m.Path == path)
                    ?? await context.MenuItems.FirstOrDefaultAsync(m => m.Portal == portal && m.Path == path);
                if (existing is not null)
                {
                    existing.Section = "Games & Activities";
                    existing.SectionOrder = anchor?.SectionOrder + 1 ?? existing.SectionOrder;
                    existing.Label = "Learning Games & Activities";
                    existing.SortOrder = 0;
                    existing.RequiredModule = PermissionModule.LearningPlugins.ToString();
                    existing.IsActive = true;
                    continue;
                }

                if (anchor is null)
                {
                    continue;
                }

                context.MenuItems.Add(new MenuItem
                {
                    Portal = portal,
                    Section = "Games & Activities",
                    SectionOrder = anchor.SectionOrder + 1,
                    Label = "Learning Games & Activities",
                    Path = path,
                    Icon = "Gamepad2",
                    SortOrder = 0,
                    IsActive = true,
                    RequiredModule = PermissionModule.LearningPlugins.ToString(),
                });
            }
        }

        /// <summary>
        /// Adds "Learning Games" and "Leaderboard" to the student view. Students learn through a parent's
        /// account, so the parent portal gets them too, beside "Student View". Always visible: the game
        /// subjects an academy plays are controlled by its plan, not by a role permission.
        /// </summary>
        private static async Task EnsureFamilyGamesMenusAsync(MeetToManageDbContext context)
        {
            foreach (var portal in new[] { "parent", "student" })
            {
                var anchor = context.MenuItems.Local.FirstOrDefault(m => m.Portal == portal && m.Path == "/student")
                    ?? await context.MenuItems.FirstOrDefaultAsync(m => m.Portal == portal && m.Path == "/student");
                if (anchor is null) continue;
                var order = anchor.SortOrder;
                foreach (var (label, path, icon) in new[] { ("Learning Games", "/student/games", "Gamepad2"), ("Leaderboard", "/student/leaderboard", "Trophy") })
                {
                    order++;
                    if (context.MenuItems.Local.Any(m => m.Portal == portal && m.Path == path) ||
                        await context.MenuItems.AnyAsync(m => m.Portal == portal && m.Path == path)) continue;
                    context.MenuItems.Add(new MenuItem
                    {
                        Portal = portal, Section = anchor.Section, SectionOrder = anchor.SectionOrder, Label = label,
                        Path = path, Icon = icon, SortOrder = order, IsActive = true,
                    });
                }
            }
        }

        /// <summary>
        /// Adds "Raise Ticket to IT" (tenant admin → platform team's Todo Tickets board) to a DB seeded
        /// before it existed. Always visible to Admin: it is not gated on a permission module.
        /// </summary>
        private static async Task EnsureItTicketMenuAsync(MeetToManageDbContext context)
        {
            const string path = "/admin/it-tickets";
            if (context.MenuItems.Local.Any(m => m.Portal == "admin" && m.Path == path) ||
                await context.MenuItems.AnyAsync(m => m.Portal == "admin" && m.Path == path)) return;

            // Prefer the System section; if an operator renamed/removed it, still add the item (last section).
            var anchor = await context.MenuItems.Where(m => m.Portal == "admin" && m.Section == "System")
                .OrderByDescending(m => m.SortOrder).FirstOrDefaultAsync();
            var sectionOrder = anchor?.SectionOrder
                ?? (await context.MenuItems.Where(m => m.Portal == "admin").MaxAsync(m => (int?)m.SectionOrder) ?? 0) + 1;
            var sortOrder = anchor?.SortOrder + 1
                ?? (await context.MenuItems.Where(m => m.Portal == "admin").MaxAsync(m => (int?)m.SortOrder) ?? 0) + 1;
            context.MenuItems.Add(new MenuItem
            {
                Portal = "admin", Section = "System", SectionOrder = sectionOrder, Label = "Raise Ticket to IT",
                Path = path, Icon = "LifeBuoy", SortOrder = sortOrder, IsActive = true,
            });
        }

        /// <summary>
        /// Adds parent support tickets to a DB seeded before they existed: "Help &amp; Support" for
        /// parents (always visible — every family must be able to reach the team now that WhatsApp
        /// and phone contact are being retired) and "Parent Tickets" for Admin, Relationship
        /// Managers and the Founder Dashboard, gated on the SupportTickets module.
        /// </summary>
        private static async Task EnsureSupportTicketMenusAsync(MeetToManageDbContext context)
        {
            foreach (var (portal, anchorPath, section, label, path, module) in new[]
            {
                ("parent", "/parent/notifications", "Account", "Help & Support", "/parent/support", (string?)null),
                ("admin", "/admin/parent-feedback", "People", "Parent Tickets", "/admin/support-tickets", PermissionModule.SupportTickets.ToString()),
                ("subadmin", "/subadmin/users", "Delegated Work", "Parent Tickets", "/subadmin/support-tickets", PermissionModule.SupportTickets.ToString()),
                ("executive", "/executive/parent-feedback", "People", "Parent Tickets", "/executive/support-tickets", PermissionModule.SupportTickets.ToString()),
            })
            {
                if (context.MenuItems.Local.Any(m => m.Portal == portal && m.Path == path) ||
                    await context.MenuItems.AnyAsync(m => m.Portal == portal && m.Path == path))
                {
                    continue;
                }

                var anchor = await context.MenuItems.FirstOrDefaultAsync(m => m.Portal == portal && m.Path == anchorPath);
                if (anchor is null)
                {
                    continue;
                }

                context.MenuItems.Add(new MenuItem
                {
                    Portal = portal,
                    Section = section,
                    SectionOrder = anchor.SectionOrder,
                    Label = label,
                    Path = path,
                    Icon = "LifeBuoy",
                    SortOrder = anchor.SortOrder + 1,
                    IsActive = true,
                    RequiredModule = module,
                });
            }
        }

        /// <summary>
        /// SeedEmailTemplatesAsync is insert-only, so a live DB that predates the self-service
        /// PIN reset feature never picks it up on its own — inserts just the "pin-reset" row
        /// if missing, mirroring EnsureProgressReportEmailTemplateAsync.
        /// </summary>
        private static async Task EnsurePinResetEmailTemplateAsync(MeetToManageDbContext context)
        {
            if (context.EmailTemplates.Local.Any(t => t.Key == "pin-reset") ||
                await context.EmailTemplates.AnyAsync(t => t.Key == "pin-reset"))
            {
                return;
            }

            var seed = EmailTemplateSeedData.All.First(s => s.Key == "pin-reset");
            context.EmailTemplates.Add(new EmailTemplate
            {
                Key = seed.Key,
                Name = seed.Name,
                Description = seed.Description,
                Category = seed.Category,
                Subject = seed.Subject,
                HtmlBody = seed.HtmlBody,
                PlaceholdersJson = JsonSerializer.Serialize(seed.Placeholders),
                IsActive = true,
                IsSystem = true,
            });
        }

        /// <summary>
        /// Email Template Master: every automated system email's Subject/HtmlBody, built from
        /// the shared <see cref="EmailTemplateSeedData"/> catalog (also used by tests, so both
        /// exercise identical rendered content). Insert-only (skips entirely once any row
        /// exists) so an admin's edits are never overwritten by a later deploy.
        /// </summary>
        private static async Task SeedEmailTemplatesAsync(MeetToManageDbContext context)
        {
            if (await context.EmailTemplates.AnyAsync())
            {
                return;
            }

            context.EmailTemplates.AddRange(EmailTemplateSeedData.All.Select(seed => new EmailTemplate
            {
                Key = seed.Key,
                Name = seed.Name,
                Description = seed.Description,
                Category = seed.Category,
                Subject = seed.Subject,
                HtmlBody = seed.HtmlBody,
                PlaceholdersJson = JsonSerializer.Serialize(seed.Placeholders),
                IsActive = true,
                IsSystem = true,
            }));
        }

        /// <summary>
        /// SeedEmailTemplatesAsync is insert-only, so a live DB that predates the Sub Admin
        /// "request additional access" feature never picks these up on its own — inserts
        /// whichever of the two rows is missing, mirroring EnsurePinResetEmailTemplateAsync.
        /// </summary>
        private static async Task EnsureAccessRequestEmailTemplatesAsync(MeetToManageDbContext context)
        {
            foreach (var key in new[] { "access-request-submitted-admin-alert", "access-request-reviewed" })
            {
                if (context.EmailTemplates.Local.Any(t => t.Key == key) ||
                    await context.EmailTemplates.AnyAsync(t => t.Key == key))
                {
                    continue;
                }

                var seed = EmailTemplateSeedData.All.First(s => s.Key == key);
                context.EmailTemplates.Add(new EmailTemplate
                {
                    Key = seed.Key,
                    Name = seed.Name,
                    Description = seed.Description,
                    Category = seed.Category,
                    Subject = seed.Subject,
                    HtmlBody = seed.HtmlBody,
                    PlaceholdersJson = JsonSerializer.Serialize(seed.Placeholders),
                    IsActive = true,
                    IsSystem = true,
                });
            }
        }

        /// <summary>
        /// SeedEmailTemplatesAsync is insert-only, so a live DB never picks up template text
        /// changes on its own. Client-reported: the salary emails were hard to read (one
        /// unformatted block of text). Replaces the payout-statement and salary-slip templates
        /// with the sectioned layout, skipping any row that already has the new
        /// {{BreakdownHtml}} token (idempotent, and leaves an admin's own later edits alone).
        /// </summary>
        private static async Task ReconcilePayoutEmailTemplatesAsync(MeetToManageDbContext context)
        {
            foreach (var seed in EmailTemplateSeedData.All.Where(s => s.Key is "payout-statement" or "salary-slip"))
            {
                var existing = await context.EmailTemplates.FirstOrDefaultAsync(t => t.Key == seed.Key);
                if (existing is null || existing.HtmlBody.Contains("{{BreakdownHtml}}"))
                {
                    continue;
                }

                existing.Subject = seed.Subject;
                existing.HtmlBody = seed.HtmlBody;
                existing.PlaceholdersJson = JsonSerializer.Serialize(seed.Placeholders);
            }
        }

        /// <summary>
        /// SeedEmailTemplatesAsync is insert-only, so a live DB never picks up template text
        /// changes on its own — this backfills the direct {{JoinUrl}} join-link button into
        /// the two templates that gained it, skipping any row that already has the token
        /// (idempotent, and leaves an admin's own subsequent edits alone).
        /// </summary>
        private static async Task ReconcileJoinLinkEmailTemplatesAsync(MeetToManageDbContext context)
        {
            foreach (var seed in EmailTemplateSeedData.All.Where(s => s.Key is "demo-confirmed" or "session-reminder-parent" or "demo-teacher-assigned"))
            {
                var existing = await context.EmailTemplates.FirstOrDefaultAsync(t => t.Key == seed.Key);
                if (existing is null || existing.HtmlBody.Contains("{{JoinUrl}}"))
                {
                    continue;
                }

                existing.Subject = seed.Subject;
                existing.HtmlBody = seed.HtmlBody;
                existing.PlaceholdersJson = JsonSerializer.Serialize(seed.Placeholders);
            }
        }

        /// <summary>
        /// SeedEmailTemplatesAsync is insert-only, so a live DB never picks up template text
        /// changes on its own. Client-reported confusion: a parent who already got the 1-hour
        /// SessionReminderBackgroundService reminder for a class, then had it cancelled by the
        /// teacher's leave, got only a vague "on leave {{Window}}... will be rescheduled" email —
        /// no mention of which class, and "rescheduled" isn't even what actually happens (unlike
        /// a parent's own cancellation, a teacher-leave cancellation doesn't auto-create a make-up
        /// session; NotifyAffectedFamiliesAsync's own doc comment has the detail). Replaces it
        /// with one naming each family's own cancelled class(es) by name/time. Skips any row that
        /// already has the new {{SessionsList}} token (idempotent, and leaves an admin's own
        /// subsequent edits alone).
        /// </summary>
        private static async Task ReconcileLeaveNotifyParentEmailTemplateAsync(MeetToManageDbContext context)
        {
            var seed = EmailTemplateSeedData.All.First(s => s.Key == "leave-notify-parent");
            var existing = await context.EmailTemplates.FirstOrDefaultAsync(t => t.Key == seed.Key);
            if (existing is null || existing.HtmlBody.Contains("{{SessionsList}}"))
            {
                return;
            }

            existing.Subject = seed.Subject;
            existing.HtmlBody = seed.HtmlBody;
            existing.PlaceholdersJson = JsonSerializer.Serialize(seed.Placeholders);
        }

        /// <summary>
        /// SeedEmailTemplatesAsync is insert-only, so a DB seeded before this template existed
        /// never picks it up: a demo's parent/lead previously got no automated email at all when
        /// the assigned teacher's leave cancelled their demo — only internal admission staff were
        /// told, and had to remember to pass it on themselves (see NotifyAffectedFamiliesAsync).
        /// </summary>
        private static async Task EnsureDemoCancelledLeaveEmailTemplateAsync(MeetToManageDbContext context)
        {
            const string key = "demo-cancelled-teacher-leave";
            if (context.EmailTemplates.Local.Any(t => t.Key == key) ||
                await context.EmailTemplates.AnyAsync(t => t.Key == key))
            {
                return;
            }

            var seed = EmailTemplateSeedData.All.First(s => s.Key == key);
            context.EmailTemplates.Add(new EmailTemplate
            {
                Key = seed.Key,
                Name = seed.Name,
                Description = seed.Description,
                Category = seed.Category,
                Subject = seed.Subject,
                HtmlBody = seed.HtmlBody,
                PlaceholdersJson = JsonSerializer.Serialize(seed.Placeholders),
                IsActive = true,
                IsSystem = true,
            });
        }

        /// <summary>
        /// Notification.Body used to store the full rendered HTML email verbatim; the in-app
        /// bell/feed rendered that raw markup as text (visible as literal "&lt;div style=..."
        /// in the UI). NotificationService now strips it to plain text at write time via
        /// <see cref="HtmlText.PlainTextFromHtml"/>, but that only fixed notifications created
        /// after the change — rows written earlier still hold raw HTML. Runs every startup,
        /// scoped to rows that still look like markup, so it's cheap once the backlog is clean
        /// and never touches a row that's already plain text (including one that coincidentally
        /// used "&lt;"/"&gt;" — re-stripping plain text is a no-op).
        /// </summary>
        private static async Task BackfillPlainTextNotificationBodiesAsync(MeetToManageDbContext context)
        {
            var stale = await context.Notifications
                .Where(n => n.Body.Contains("<") && n.Body.Contains(">"))
                .ToListAsync();

            foreach (var notification in stale)
            {
                notification.Body = HtmlText.PlainTextFromHtml(notification.Body);
            }
        }

        /// <summary>
        /// SeedEmailTemplatesAsync is insert-only, so a live DB seeded before the PIN-login
        /// switch still has "welcome-credentials" rendering {{TemporaryPassword}} — a token
        /// UserService no longer supplies (it now sends TemporaryPin), so that row would
        /// render blank. Reconciles it to the new copy/token, unless it's already been
        /// updated (or an admin edited it since — same accepted trade-off as
        /// ReconcileJoinLinkEmailTemplatesAsync above).
        /// </summary>
        private static async Task ReconcileWelcomeCredentialsPinTemplateAsync(MeetToManageDbContext context)
        {
            var seed = EmailTemplateSeedData.All.First(s => s.Key == "welcome-credentials");
            var existing = await context.EmailTemplates.FirstOrDefaultAsync(t => t.Key == seed.Key);
            if (existing is null || existing.HtmlBody.Contains("{{TemporaryPin}}"))
            {
                return;
            }

            existing.Subject = seed.Subject;
            existing.HtmlBody = seed.HtmlBody;
            existing.PlaceholdersJson = JsonSerializer.Serialize(seed.Placeholders);
        }

        /// <summary>
        /// SeedEmailTemplatesAsync is insert-only, so a live DB seeded before every template's
        /// header/footer (and two subjects/bodies) switched from a hardcoded "The Reader Nest"
        /// to {{OrgName}} — resolved live from Settings -> Branding by EmailTemplateService,
        /// see docs/WHITE_LABEL_BRANDING.md's "Product naming" row — still has the old fixed
        /// text baked in. Reconciles every template still missing the token, skipping any an
        /// admin has already edited themselves (same trade-off as the other Reconcile* methods
        /// above: an admin's own subsequent edit is left alone, not overwritten again later).
        /// </summary>
        private static async Task ReconcileOrgNameEmailTemplatesAsync(MeetToManageDbContext context)
        {
            foreach (var seed in EmailTemplateSeedData.All)
            {
                var existing = await context.EmailTemplates.FirstOrDefaultAsync(t => t.Key == seed.Key);
                if (existing is null || existing.HtmlBody.Contains("{{OrgName}}"))
                {
                    continue;
                }

                existing.Subject = seed.Subject;
                existing.HtmlBody = seed.HtmlBody;
                existing.PlaceholdersJson = JsonSerializer.Serialize(seed.Placeholders);
            }
        }
    }
}
