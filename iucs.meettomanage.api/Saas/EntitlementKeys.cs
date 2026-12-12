using iucs.meettomanage.domain.Entities.Saas;
using iucs.meettomanage.domain.Enums;

namespace iucs.meettomanage.api.Saas;

/// <summary>The catalogue of things a plan can grant. Keys are stored in plan_entitlement.key.</summary>
public static class EntitlementKeys
{
    public const long Unlimited = -1;

    // Limits (Number). -1 = unlimited.
    public const string MaxStudents = "max_students";
    public const string MaxStaff = "max_staff";
    public const string MaxStorageMb = "max_storage_mb";
    public const string MaxSessionMinutesPerMonth = "max_session_minutes_per_month";
    public const string MaxSessionsPerMonth = "max_sessions_per_month";
    public const string MaxRecordingsPerMonth = "max_recordings_per_month";
    public const string RecordingRetentionDays = "recording_retention_days";
    /// <summary>AI tokens (prompt + reply) an academy may use on the platform's AI key each calendar month.</summary>
    public const string MaxAiTokensPerMonth = "max_ai_tokens_per_month";

    // Features (Bool, 0/1).
    public const string WhiteLabel = "feature_white_label";
    public const string ApiAccess = "feature_api_access";
    public const string Whatsapp = "feature_whatsapp";
    public const string CustomDomain = "feature_custom_domain";
    public const string PaymentGateway = "feature_payment_gateway";
    public const string Recordings = "feature_recordings";
    /// <summary>
    /// Recording on the video server (Jibri), which ties up a recording server for the whole class.
    /// Unlike other features, a plan that doesn't mention it allows it, so plans made before it keep
    /// server recording; plans that switch it off record in the teacher's browser only.
    /// </summary>
    public const string ServerRecording = "feature_server_recording";

    public sealed record Definition(string Key, string Label, EntitlementValueType Type, string Unit);

    public static readonly IReadOnlyList<Definition> Catalog =
    [
        new(MaxStudents, "Active students", EntitlementValueType.Number, "students"),
        new(MaxStaff, "Staff & teacher accounts", EntitlementValueType.Number, "accounts"),
        new(MaxStorageMb, "File storage", EntitlementValueType.Number, "MB"),
        new(MaxSessionMinutesPerMonth, "Live-session minutes per month", EntitlementValueType.Number, "minutes"),
        new(MaxSessionsPerMonth, "Sessions per month", EntitlementValueType.Number, "sessions"),
        new(MaxRecordingsPerMonth, "Recordings per month", EntitlementValueType.Number, "recordings"),
        new(RecordingRetentionDays, "Recording retention", EntitlementValueType.Number, "days"),
        new(MaxAiTokensPerMonth, "AI tokens per month (Mito, chatbot, copilot)", EntitlementValueType.Number, "tokens"),
        new(WhiteLabel, "White-label branding", EntitlementValueType.Bool, ""),
        new(ApiAccess, "API & webhook access", EntitlementValueType.Bool, ""),
        new(Whatsapp, "WhatsApp / SMS notifications", EntitlementValueType.Bool, ""),
        new(CustomDomain, "Custom domain", EntitlementValueType.Bool, ""),
        new(PaymentGateway, "Fee collection gateway", EntitlementValueType.Bool, ""),
        new(Recordings, "Session recordings", EntitlementValueType.Bool, ""),
        new(ServerRecording, "Server recording (otherwise browser only)", EntitlementValueType.Bool, ""),
    ];

    // Modules (Bool, 0/1). Unlike features, a plan that does not mention a module includes it,
    // so plans created before module gating keep every module until the operator switches one off.
    public const string ModulePrefix = "module_";

    public static string ModuleKey(PermissionModule module) => ModulePrefix + module;
    public static string ModuleKey(string module) => ModulePrefix + module;
    public static bool IsModuleKey(string key) => key.StartsWith(ModulePrefix, StringComparison.Ordinal);

    private static readonly IReadOnlyDictionary<PermissionModule, string> ModuleLabels = new Dictionary<PermissionModule, string>
    {
        [PermissionModule.UserManagement] = "Users & students",
        [PermissionModule.CourseBatchManagement] = "Courses & batches",
        [PermissionModule.SessionCalendarManagement] = "Sessions & calendar",
        [PermissionModule.ContentAccessManagement] = "Content & resources",
        [PermissionModule.BillingFinance] = "Fees, invoices & finance",
        [PermissionModule.Payouts] = "Teacher payouts & payroll",
        [PermissionModule.ReportsAnalytics] = "Reports & analytics",
        [PermissionModule.Admission] = "Admissions & enquiries",
        [PermissionModule.LeaveManagement] = "Leave management",
        [PermissionModule.Communication] = "Communication",
        [PermissionModule.Settings] = "Settings",
        [PermissionModule.SystemMonitoring] = "Live monitoring",
        [PermissionModule.Marketing] = "Marketing",
        [PermissionModule.ClassSessionLogs] = "Class session logs",
        [PermissionModule.SupportTickets] = "Support tickets",
        [PermissionModule.LearningPlugins] = "Learning plug-ins",
    };

    public static readonly IReadOnlyList<Definition> Modules = Enum.GetValues<PermissionModule>()
        .Select(m => new Definition(ModuleKey(m), "Module: " + ModuleLabels.GetValueOrDefault(m, m.ToString()), EntitlementValueType.Bool, ""))
        .ToList();

    /// <summary>
    /// Learning Game Centre subjects. Each is a module_ switch, so a plan includes every subject until the
    /// operator switches one off, and a per-academy override can add or remove a subject for one academy.
    /// </summary>
    public static readonly IReadOnlyList<string> GameSubjects = ["Phonics", "Grammar", "English", "Abacus"];

    public static string SubjectKey(string subject) => ModulePrefix + "games_" + subject.ToLowerInvariant();

    public static readonly IReadOnlyList<Definition> Subjects = GameSubjects
        .Select(s => new Definition(SubjectKey(s), "Module: Learning games – " + s, EntitlementValueType.Bool, ""))
        .ToList();

    public static readonly IReadOnlyList<Definition> All = [.. Catalog, .. Modules, .. Subjects];

    /// <summary>
    /// Menu pages every plan keeps even when their module is switched off. Enrollment Review
    /// (approving a parent's child) is how any academy gets students; its endpoints carry
    /// [AnyPlan]. The frontend mirrors this rule in AppShell's plan-lock check.
    /// </summary>
    public static bool IsAnyPlanMenuPath(string path) => path.EndsWith("/enrollments", StringComparison.OrdinalIgnoreCase);

    public static Definition? Find(string key) => All.FirstOrDefault(x => x.Key == key);
}
