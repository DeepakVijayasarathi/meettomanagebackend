using iucs.meettomanage.application.Common;
using iucs.meettomanage.application.Common.Exceptions;
using iucs.meettomanage.application.Dto.Enrollment;
using iucs.meettomanage.application.Services;
using iucs.meettomanage.domain.Entities.Settings;
using iucs.meettomanage.domain.Entities.Users;
using iucs.meettomanage.domain.Enums;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace iucs.meettomanage.tests
{
    public class EnrollmentFieldsTests : IDisposable
    {
        private readonly TestDatabase _db = new();

        public void Dispose() => _db.Dispose();

        private static List<EnrollmentFieldDto> With(Action<Dictionary<string, EnrollmentFieldDto>> change)
        {
            var fields = EnrollmentFields.NewTenantDefaults();
            change(fields.ToDictionary(f => f.Key));
            return fields;
        }

        private static EnrollmentFieldDto Custom(string key, string label = "Bus route", string type = "text", List<string>? options = null) =>
            new() { Key = key, Label = label, Type = type, Section = "student", Enabled = true, Required = true, Options = options };

        [Fact]
        public void NewTenantDefaults_AskTheRequestedDetails()
        {
            var shown = EnrollmentFields.NewTenantDefaults().Where(f => f.Enabled).Select(f => f.Key).ToList();
            foreach (var key in new[] { "parentName", "childName", "dob", "city", "parentPhone", "parentEmail", "grade", "gender", "alternatePhone" })
                Assert.Contains(key, shown);
        }

        [Fact]
        public void TenantWithNothingStored_KeepsTheOriginalForm()
        {
            var fields = EnrollmentFields.Parse(null);
            Assert.False(fields.Single(f => f.Key == "city").Enabled);
            Assert.True(fields.Single(f => f.Key == "schoolName").Required);
            Assert.Equal("Contact number", fields.Single(f => f.Key == "parentPhone").Label);
        }

        [Fact]
        public void StoredChoices_SurviveARoundTrip()
        {
            var fields = With(f => { f["city"].Required = false; f["grade"].Label = "Class"; });
            fields.Add(Custom("custom_bus", type: "select", options: ["North", "South"]));

            var parsed = EnrollmentFields.Parse(EnrollmentFields.Serialize(fields));

            Assert.False(parsed.Single(f => f.Key == "city").Required);
            Assert.Equal("Class", parsed.Single(f => f.Key == "grade").Label);
            Assert.Equal(["North", "South"], parsed.Single(f => f.Key == "custom_bus").Options);
        }

        [Fact]
        public void LockedFields_CannotBeTurnedOff()
        {
            var fields = With(f => { f["dob"].Enabled = false; f["childName"].Required = false; });
            var normalized = EnrollmentFields.Normalize(fields);
            Assert.True(normalized.Single(f => f.Key == "dob") is { Enabled: true, Required: true });
            Assert.True(normalized.Single(f => f.Key == "childName").Required);
        }

        [Fact]
        public void HiddenField_IsNeverRequired() =>
            Assert.False(EnrollmentFields.Normalize(With(f => f["city"].Enabled = false)).Single(f => f.Key == "city").Required);

        [Theory]
        [InlineData("courseInterest", "text")] // a custom field may not take a reserved key
        [InlineData("custom_x", "file")]
        [InlineData("custom_x", "select")] // no choices
        public void InvalidExtraFields_AreRefused(string key, string type) =>
            Assert.Throws<DomainValidationException>(() => EnrollmentFields.Normalize([Custom(key, type: type)]));

        [Fact]
        public void DuplicateAndOversizedLists_AreRefused()
        {
            Assert.Throws<DomainValidationException>(() => EnrollmentFields.Normalize([Custom("custom_a"), Custom("custom_a")]));
            var tooLong = Enumerable.Range(0, 10)
                .Select(i => Custom($"custom_{i}", new string('x', 60), "select", [.. Enumerable.Range(0, 30).Select(n => $"choice {n}")]))
                .ToList();
            Assert.Throws<DomainValidationException>(() => EnrollmentFields.Serialize(tooLong));
        }

        private EnrollmentService Enrollment()
        {
            var bulk = new FakeBulkFileReader();
            var audit = new AuditLogService(_db.UnitOfWork, _db.CurrentUser);
            var templates = new EmailTemplateService(_db.UnitOfWork, audit, new MemoryCache(new MemoryCacheOptions()));
            var notifications = new NotificationService(_db.UnitOfWork, new FakeEmailSender(), templates, new FakePushSender(), NullLogger<NotificationService>.Instance);
            return new(_db.UnitOfWork, audit,
                new BillingService(_db.UnitOfWork, audit, new FakePaymentGateway(), notifications, _db.CurrentUser, bulk, new FakeInvoicePdfGenerator()),
                new BatchService(_db.UnitOfWork, audit, notifications), bulk, notifications);
        }

        private async Task<Guid> SeedParentAsync()
        {
            var user = await _db.SeedUserAsync($"qa-{Guid.NewGuid():N}@example.com", "x", UserRole.Parent);
            _db.Context.ParentProfiles.Add(new ParentProfile { UserId = user.Id });
            await _db.Context.SaveChangesAsync();
            return user.Id;
        }

        private async Task StoreAsync(List<EnrollmentFieldDto> fields)
        {
            _db.Context.Set<AppSetting>().Add(new AppSetting
            {
                Key = EnrollmentFields.SettingKey, Value = EnrollmentFields.Serialize(fields), Category = SettingCategory.General,
            });
            await _db.Context.SaveChangesAsync();
        }

        private static SubmitEnrollmentFormRequest Answers(string extra = "") => new()
        {
            FormDataJson = "{\"childName\":\"QA-TEST Asha\",\"dob\":\"2019-05-01\",\"grade\":\"2\",\"courseInterest\":\"Phonics\"" + extra + "}",
        };

        [Fact]
        public async Task Submit_WithNothingStored_RequiresOnlyTheOriginalFour()
        {
            var parent = await SeedParentAsync();
            await Enrollment().SubmitAsync(parent, Answers());
        }

        [Fact]
        public async Task Submit_RequiresWhatThePlatformAdminMarked()
        {
            var parent = await SeedParentAsync();
            var fields = EnrollmentFields.NewTenantDefaults();
            fields.Add(Custom("custom_bus"));
            await StoreAsync(fields);
            const string filled = ",\"gender\":\"female\",\"parentName\":\"QA\",\"parentPhone\":\"9876543210\",\"custom_bus\":\"12\"";

            var error = await Assert.ThrowsAsync<DomainValidationException>(() => Enrollment().SubmitAsync(parent, Answers(filled)));
            Assert.Contains("city", error.Message);

            await Enrollment().SubmitAsync(parent, Answers(filled + ",\"city\":\"Pune\""));
        }
    }
}
