using iucs.meettomanage.api.Tenancy;
using System.Security.Claims;
using iucs.meettomanage.application.Common.Exceptions;
using iucs.meettomanage.application.Common.Interfaces;
using iucs.meettomanage.application.Dto.Mito;
using iucs.meettomanage.application.Services;
using iucs.meettomanage.domain.Enums;
using iucs.meettomanage.domain.Entities.Academics;
using iucs.meettomanage.domain.Entities.Quizzes;
using iucs.meettomanage.domain.Repository;
using Microsoft.EntityFrameworkCore;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace iucs.meettomanage.api.Controllers;

[ApiController]
[Route("api/mito")]
[Authorize(Roles = nameof(UserRole.Parent))]
public class MitoController : ControllerBase
{
    private readonly IParentPortalService _portal;
    private readonly IMitoAssistant _mito;
    private readonly IUnitOfWork _unitOfWork;
    private readonly ISettingsService _settings;
    private readonly IAssignmentService _assignments;
    private readonly IMitoUsageService _usage;

    public MitoController(IParentPortalService portal, IMitoAssistant mito, IUnitOfWork unitOfWork, ISettingsService settings, IAssignmentService assignments, IMitoUsageService usage)
    {
        _usage = usage;
        _assignments = assignments;
        _portal = portal;
        _mito = mito;
        _unitOfWork = unitOfWork;
        _settings = settings;
    }

    [HttpGet("config")]
    public async Task<ActionResult<MitoConfigurationResponse>> Configuration(CancellationToken cancellationToken) =>
        Ok(await GetConfigurationAsync(cancellationToken));

    [HttpPost("chat")]
    [RequiresAi]
    [EnableRateLimiting("mito-chat")]
    public async Task<ActionResult<MitoChatResponse>> Chat(MitoChatRequest request, CancellationToken cancellationToken)
    {
        var configuration = await GetConfigurationAsync(cancellationToken);
        RequireEnabled(configuration, chat: true, mode: request.Mode);
        var userId = Guid.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier)!);
        var dashboard = await _portal.GetDashboardAsync(userId, cancellationToken);
        var child = dashboard.Children.SingleOrDefault(x => x.ChildId == request.ChildId)
            ?? throw new NotFoundException("Student not found.");
        var now = DateTime.UtcNow;
        var sessions = await _portal.GetScheduleAsync(userId, now.AddDays(-30), now.AddDays(30), cancellationToken);
        var relevant = sessions.Where(s => s.ChildIds?.Contains(request.ChildId) == true).ToList();
        var upcoming = relevant.Where(s => s.ScheduledEndAtUtc >= now)
            .OrderBy(s => s.ScheduledStartAtUtc).Take(8)
            .Select(s => $"{s.BatchName ?? "Class"} with {s.TeacherName} at {s.ScheduledStartAtUtc:u}").ToList();
        var recent = relevant.Where(s => s.Status == SessionStatus.Completed && !string.IsNullOrWhiteSpace(s.Summary))
            .OrderByDescending(s => s.ScheduledStartAtUtc).Take(5)
            .Select(s => $"{s.BatchName ?? "Class"}: {s.Summary}").ToList();
        var work = await _assignments.ListForParentAsync(userId, request.ChildId, cancellationToken);
        var pendingWork = work.Where(w => w.Status == AssignmentSubmissionStatus.Pending && (w.DueAtUtc is null || w.DueAtUtc >= now.AddDays(-7)))
            .OrderBy(w => w.DueAtUtc ?? DateTime.MaxValue).Take(8)
            .Select(w => $"{w.Kind} \"{w.Title}\"{(w.Topic is null ? "" : $" on {w.Topic}")} for {w.BatchName}{(w.DueAtUtc is null ? "" : $", due {w.DueAtUtc:u}")}{(w.IsOverdue ? " (overdue)" : "")}")
            .ToList();
        var results = work.Where(w => w.Marks is not null || w.Feedback is not null).Take(5)
            .Select(w => $"\"{w.Title}\"{(w.Topic is null ? "" : $" ({w.Topic})")}: {(w.Marks is null ? "checked" : $"{w.Marks:0.##}/{w.MaxMarks:0.##}")}{(w.ClassAverage is null ? "" : $", class average {w.ClassAverage:0.#}")}{(w.Feedback is null ? "" : $", teacher said: {w.Feedback}")}")
            .ToList();
        var context = new MitoStudentContext(child.Name, child.AcademicLevel, child.ClassesCompleted,
            child.ClassesRemaining, child.AttendancePercent, upcoming, recent, pendingWork, results);
        // Refuse before counting the student's daily request: an academy whose monthly AI allowance is used up
        // must not also burn its students' daily Mito quota on answers that can't be given.
        if (HttpContext.RequestServices.GetService<iucs.meettomanage.api.Saas.AiTokenMeter>() is { } meter
            && HttpContext.RequestServices.GetService<iucs.meettomanage.api.Tenancy.TenantContext>()?.TenantId is { } tenantId)
            await meter.EnsureWithinAllowanceAsync(tenantId, cancellationToken);
        var remaining = await _usage.RecordAsync(request.ChildId, request.Mode, configuration.DailyLimit, cancellationToken);
        var reply = await _mito.ReplyAsync(context, request.Messages, request.Mode, cancellationToken);
        reply.RemainingToday = remaining;
        return Ok(reply);
    }

    /// <summary>A family reports a Mito answer as wrong or unhelpful, for their teacher to review.</summary>
    [HttpPost("flag")]
    [RequiresAi]
    [EnableRateLimiting("mito-chat")]
    public async Task<IActionResult> Flag(FlagMitoAnswerRequest request, CancellationToken cancellationToken)
    {
        var userId = Guid.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier)!);
        await RequireChildAsync(userId, request.ChildId, cancellationToken);
        await _usage.FlagAsync(request, cancellationToken);
        return NoContent();
    }

    [HttpGet("today")]
    [RequiresAi]
    public async Task<ActionResult<MitoTodayResponse>> Today([FromQuery] Guid childId, CancellationToken cancellationToken)
    {
        RequireEnabled(await GetConfigurationAsync(cancellationToken));
        var userId = Guid.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier)!);
        var dashboard = await _portal.GetDashboardAsync(userId, cancellationToken);
        var child = dashboard.Children.SingleOrDefault(x => x.ChildId == childId)
            ?? throw new NotFoundException("Student not found.");
        var now = DateTime.UtcNow;
        var end = now.Date.AddDays(1);
        var sessions = await _portal.GetScheduleAsync(userId, now.Date, end, cancellationToken);
        return Ok(new MitoTodayResponse
        {
            StudentName = child.Name,
            GeneratedAtUtc = now,
            Items = sessions.Where(x => x.ChildIds?.Contains(childId) == true)
                .OrderBy(x => x.ScheduledStartAtUtc)
                .Select(x => new MitoTodayItem
                {
                    SessionId = x.Id, Title = x.BatchName ?? "Class", TeacherName = x.TeacherName,
                    StartsAtUtc = x.ScheduledStartAtUtc, EndsAtUtc = x.ScheduledEndAtUtc, Status = x.Status.ToString(),
                }).ToList(),
            Homework = (await _assignments.ListForParentAsync(userId, childId, cancellationToken))
                .Where(w => w.Status == AssignmentSubmissionStatus.Pending && (w.DueAtUtc is null || w.DueAtUtc <= now.AddDays(7)))
                .OrderBy(w => w.DueAtUtc ?? DateTime.MaxValue).Take(10)
                .Select(w => new MitoHomeworkItem
                {
                    SubmissionId = w.SubmissionId, Title = w.Title, Kind = w.Kind.ToString(), BatchName = w.BatchName,
                    DueAtUtc = w.DueAtUtc, IsOverdue = w.IsOverdue,
                }).ToList(),
        });
    }

    [HttpGet("progress")]
    [RequiresAi]
    public async Task<ActionResult<MitoProgressResponse>> Progress([FromQuery] Guid childId, CancellationToken cancellationToken)
    {
        RequireEnabled(await GetConfigurationAsync(cancellationToken));
        var userId = Guid.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier)!);
        var dashboard = await _portal.GetDashboardAsync(userId, cancellationToken);
        var child = dashboard.Children.SingleOrDefault(x => x.ChildId == childId)
            ?? throw new NotFoundException("Student not found.");
        var attendance = child.AttendancePercent is null ? "Attendance will appear after classes are recorded."
            : $"Attendance is {child.AttendancePercent:0.#}%.";
        return Ok(new MitoProgressResponse
        {
            StudentName = child.Name, AcademicLevel = child.AcademicLevel,
            ClassesCompleted = child.ClassesCompleted, ClassesRemaining = child.ClassesRemaining,
            AttendancePercent = child.AttendancePercent,
            Summary = $"{child.ClassesCompleted} classes completed and {child.ClassesRemaining} upcoming. {attendance}",
        });
    }

    /// <summary>Returns only teacher/admin-authored questions from this student's enrolled courses. Correct answers stay server-side.</summary>
    [HttpPost("quiz")]
    [RequiresAi]
    [EnableRateLimiting("mito-chat")]
    public async Task<ActionResult<IReadOnlyList<MitoQuizQuestionDto>>> Quiz(MitoQuizRequest request, CancellationToken cancellationToken)
    {
        var quizConfiguration = await GetConfigurationAsync(cancellationToken);
        RequireEnabled(quizConfiguration, quiz: true);
        var userId = Guid.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier)!);
        await RequireChildAsync(userId, request.ChildId, cancellationToken);
        await _usage.RecordAsync(request.ChildId, "quiz", quizConfiguration.DailyLimit, cancellationToken);
        var scopes = await _unitOfWork.Repository<BatchEnrollment>().Query()
            .Where(x => x.ChildId == request.ChildId && x.Status == EnrollmentStatus.Active)
            .Select(x => new { x.Batch.CourseId, x.Batch.Course.DepartmentId }).ToListAsync(cancellationToken);
        var courseIds = scopes.Select(x => x.CourseId).Distinct().ToList();
        var departmentIds = scopes.Select(x => x.DepartmentId).Distinct().ToList();
        var bank = await _unitOfWork.Repository<QuizQuestion>().Query()
            .Include(x => x.Course).Include(x => x.Options)
            .Where(x => (x.CourseId != null && courseIds.Contains(x.CourseId.Value))
                || (x.CourseId == null && departmentIds.Contains(x.DepartmentId)))
            .ToListAsync(cancellationToken);
        var selected = bank.OrderBy(_ => Random.Shared.Next()).Take(request.Count).Select(x => new MitoQuizQuestionDto
        {
            Id = x.Id, Prompt = x.Prompt, CourseName = x.Course?.Name,
            Options = x.Options.OrderBy(o => o.DisplayOrder).Select(o => new MitoQuizOptionDto { Id = o.Id, Text = o.Text }).ToList(),
        }).ToList();
        return Ok(selected);
    }

    /// <summary>Grades one approved-bank answer on the server, revealing the answer only after submission.</summary>
    [HttpPost("quiz/answer")]
    [RequiresAi]
    [EnableRateLimiting("mito-chat")]
    public async Task<ActionResult<MitoQuizAnswerResponse>> AnswerQuiz(MitoQuizAnswerRequest request, CancellationToken cancellationToken)
    {
        RequireEnabled(await GetConfigurationAsync(cancellationToken), quiz: true);
        var userId = Guid.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier)!);
        await RequireChildAsync(userId, request.ChildId, cancellationToken);
        var scopes = await _unitOfWork.Repository<BatchEnrollment>().Query()
            .Where(x => x.ChildId == request.ChildId && x.Status == EnrollmentStatus.Active)
            .Select(x => new { x.Batch.CourseId, x.Batch.Course.DepartmentId }).ToListAsync(cancellationToken);
        var courseIds = scopes.Select(x => x.CourseId).Distinct().ToList();
        var departmentIds = scopes.Select(x => x.DepartmentId).Distinct().ToList();
        var question = await _unitOfWork.Repository<QuizQuestion>().Query().Include(x => x.Options)
            .FirstOrDefaultAsync(x => x.Id == request.QuestionId
                && ((x.CourseId != null && courseIds.Contains(x.CourseId.Value))
                    || (x.CourseId == null && departmentIds.Contains(x.DepartmentId))), cancellationToken)
            ?? throw new NotFoundException("Quiz question not found.");
        if (!question.Options.Any(x => x.Id == request.OptionId))
            throw new DomainValidationException("That answer option does not belong to this question.");
        var correct = question.Options.Single(x => x.IsCorrect);
        var isCorrect = correct.Id == request.OptionId;
        return Ok(new MitoQuizAnswerResponse
        {
            Correct = isCorrect, CorrectOptionId = correct.Id, CorrectAnswer = correct.Text,
            Feedback = isCorrect ? "Correct — well done!" : $"Not quite. The correct answer is {correct.Text}. Ask Mito to explain the concept if you want help.",
        });
    }

    private async Task RequireChildAsync(Guid userId, Guid childId, CancellationToken cancellationToken)
    {
        var dashboard = await _portal.GetDashboardAsync(userId, cancellationToken);
        if (dashboard.Children.All(x => x.ChildId != childId)) throw new NotFoundException("Student not found.");
    }

    private async Task<MitoConfigurationResponse> GetConfigurationAsync(CancellationToken cancellationToken)
    {
        var values = (await _settings.GetAllAsync(cancellationToken)).ToDictionary(x => x.Key, x => x.Value, StringComparer.Ordinal);
        string? Value(string key) => values.TryGetValue(key, out var value) && !string.IsNullOrWhiteSpace(value) ? value.Trim() : null;
        bool Enabled(string key) => !string.Equals(Value(key), "false", StringComparison.OrdinalIgnoreCase);
        return new MitoConfigurationResponse
        {
            // The platform's AI switch wins over the academy's own Mito setting.
            Enabled = Enabled("app.features.mito") && HttpContext?.RequestServices.GetService<TenantContext>()?.AiEnabled != false,
            ChatEnabled = Enabled("app.mito.chatEnabled"),
            QuizEnabled = Enabled("app.mito.quizEnabled"),
            VoiceEnabled = Enabled("app.mito.voiceEnabled"),
            DoubtModeEnabled = Enabled("app.mito.modes.doubt"),
            PlanModeEnabled = Enabled("app.mito.modes.plan"),
            ReviewModeEnabled = Enabled("app.mito.modes.review"),
            DisplayName = Value("app.mito.displayName") is { Length: <= 40 } name ? name : "Mito",
            WelcomeMessage = Value("app.mito.welcomeMessage") is { Length: <= 240 } message ? message : null,
            DailyLimit = DailyLimit(Value("app.mito.dailyLimit")),
        };
    }

    /// <summary>Questions per student per day; 0 means unlimited. Unset or invalid falls back to the default.</summary>
    public static int DailyLimit(string? value) =>
        int.TryParse(value, out var limit) && limit is >= 0 and <= 1000 ? limit : MitoUsageService.DefaultDailyLimit;

    private static void RequireEnabled(MitoConfigurationResponse configuration, bool chat = false, bool quiz = false, string? mode = null)
    {
        if (!configuration.Enabled) throw new ForbiddenException("The AI learning companion is not enabled for this academy.");
        if (chat && !configuration.ChatEnabled) throw new ForbiddenException("AI chat is not enabled for this academy.");
        if (quiz && !configuration.QuizEnabled) throw new ForbiddenException("AI practice quizzes are not enabled for this academy.");
        if (mode == "doubt" && !configuration.DoubtModeEnabled) throw new ForbiddenException("Doubt support is not enabled for this academy.");
        if (mode == "plan" && !configuration.PlanModeEnabled) throw new ForbiddenException("Study planning is not enabled for this academy.");
        if (mode == "review" && !configuration.ReviewModeEnabled) throw new ForbiddenException("Mistake review is not enabled for this academy.");
    }
}
