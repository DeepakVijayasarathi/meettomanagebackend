using System.Text.Json;
using System.Text.RegularExpressions;
using iucs.meettomanage.application.Common.Exceptions;

namespace iucs.meettomanage.application.Common
{
    public sealed class EnrollmentFieldDto
    {
        /// <summary>The answer's key in the enrollment form's JSON document.</summary>
        public string Key { get; set; } = "";
        public string Label { get; set; } = "";
        /// <summary>text, phone, email, date, select or textarea.</summary>
        public string Type { get; set; } = "text";
        /// <summary>student, parent or other: which step of the form shows it.</summary>
        public string Section { get; set; } = "student";
        public bool Enabled { get; set; }
        public bool Required { get; set; }
        /// <summary>Always on and required: approval cannot create the student without it.</summary>
        public bool Locked { get; set; }
        /// <summary>Choices of a select field.</summary>
        public List<string>? Options { get; set; }
    }

    /// <summary>
    /// The enrollment form's configurable fields. The platform admin chooses them per tenant; they
    /// are stored in that tenant's settings. Course, class schedule and consent are not listed here:
    /// billing and scheduling depend on them, so every form asks for them.
    /// </summary>
    public static partial class EnrollmentFields
    {
        public const string SettingKey = "enrollment.formFields";
        /// <summary>AppSetting.Value's column length.</summary>
        private const int MaxStoredLength = 2000;
        private const int MaxCustomFields = 10;

        private static readonly string[] Types = ["text", "phone", "email", "date", "select", "textarea"];
        private static readonly string[] Sections = ["student", "parent", "other"];

        private sealed record Known(string Key, string Label, string Type, string Section, string[]? Options = null, bool Locked = false);

        private static readonly Known[] Catalog =
        [
            new("childName", "Student name", "text", "student", Locked: true),
            new("dob", "Birth date", "date", "student", Locked: true),
            new("gender", "Gender", "select", "student", ["female", "male", "other"]),
            new("grade", "Standard", "text", "student"),
            new("schoolName", "Current school", "text", "student"),
            new("priorExperience", "Prior experience", "select", "student", ["none", "some", "confident"]),
            new("parentName", "Parent name", "text", "parent"),
            new("relationship", "Relationship to student", "select", "parent", ["mother", "father", "guardian", "other"]),
            new("parentPhone", "Phone number", "phone", "parent"),
            new("alternatePhone", "Alternative number", "phone", "parent"),
            new("parentEmail", "Email", "email", "parent"),
            new("city", "City", "text", "parent"),
            new("emergencyContactName", "Emergency contact name", "text", "parent"),
            new("emergencyContactPhone", "Emergency contact number", "phone", "parent"),
            new("address", "Home address", "textarea", "parent"),
            new("allergies", "Allergies or medical notes", "textarea", "other"),
            new("notes", "Anything else we should know?", "textarea", "other"),
        ];

        /// <summary>What a newly created tenant asks unless the platform admin chooses otherwise.</summary>
        public static List<EnrollmentFieldDto> NewTenantDefaults() => Build(
            enabled: ["childName", "dob", "gender", "grade", "parentName", "parentPhone", "alternatePhone", "parentEmail", "city"],
            // Email stays optional: parents who only use WhatsApp have none.
            required: ["childName", "dob", "gender", "grade", "parentName", "parentPhone", "city"]);

        /// <summary>The form as it was before it became configurable; used by tenants with nothing stored.</summary>
        public static List<EnrollmentFieldDto> ExistingTenantDefaults()
        {
            var fields = Build(
            enabled: ["childName", "dob", "gender", "grade", "schoolName", "priorExperience", "parentName", "relationship", "parentPhone",
                "parentEmail", "address", "emergencyContactName", "emergencyContactPhone", "allergies", "notes"],
            required: ["childName", "dob", "gender", "grade", "schoolName", "parentName", "relationship", "parentPhone",
                "emergencyContactName", "emergencyContactPhone"]);
            // The wording that form used, so these tenants see no change.
            foreach (var field in fields)
                field.Label = ExistingLabels.GetValueOrDefault(field.Key, field.Label);
            return fields;
        }

        private static readonly Dictionary<string, string> ExistingLabels = new()
        {
            ["childName"] = "Student's full name", ["dob"] = "Date of birth", ["grade"] = "Grade / class",
            ["priorExperience"] = "Prior experience in this subject", ["parentName"] = "Parent / guardian name",
            ["parentPhone"] = "Contact number",
        };

        private static List<EnrollmentFieldDto> Build(string[] enabled, string[] required) =>
            [.. Catalog.Select(k => ToDto(k, enabled.Contains(k.Key), required.Contains(k.Key)))];

        private static EnrollmentFieldDto ToDto(Known k, bool enabled, bool required) => new()
        {
            Key = k.Key, Label = k.Label, Type = k.Type, Section = k.Section, Locked = k.Locked,
            Options = k.Options?.ToList(), Enabled = k.Locked || enabled, Required = k.Locked || (enabled && required),
        };

        /// <summary>
        /// Validates a chosen field list and fills in what the caller cannot change: a built-in
        /// field keeps its type and section, and the locked ones stay on and required.
        /// </summary>
        public static List<EnrollmentFieldDto> Normalize(IReadOnlyList<EnrollmentFieldDto> fields)
        {
            if (fields.GroupBy(f => f.Key).Any(g => g.Count() > 1))
                throw new DomainValidationException("The same enrollment field is listed twice.");
            var byKey = fields.ToDictionary(f => f.Key);
            var result = Catalog.Select(k =>
            {
                byKey.TryGetValue(k.Key, out var chosen);
                var dto = ToDto(k, chosen?.Enabled ?? false, chosen?.Required ?? false);
                if (!string.IsNullOrWhiteSpace(chosen?.Label)) dto.Label = Label(chosen.Label);
                return dto;
            }).ToList();

            var custom = fields.Where(f => Catalog.All(k => k.Key != f.Key)).ToList();
            if (custom.Count > MaxCustomFields)
                throw new DomainValidationException($"At most {MaxCustomFields} extra enrollment fields are allowed.");
            foreach (var field in custom)
            {
                if (!CustomKey().IsMatch(field.Key ?? ""))
                    throw new DomainValidationException($"'{field.Key}' is not a valid extra field key.");
                if (!Types.Contains(field.Type)) throw new DomainValidationException($"'{field.Type}' is not a field type.");
                var options = field.Type == "select"
                    ? field.Options?.Select(o => o?.Trim() ?? "").Where(o => o.Length > 0).Distinct().ToList()
                    : null;
                if (field.Type == "select" && options is not { Count: > 0 })
                    throw new DomainValidationException($"Give '{field.Label}' at least one choice.");
                result.Add(new EnrollmentFieldDto
                {
                    Key = field.Key!, Label = Label(field.Label), Type = field.Type, Options = options,
                    Section = Sections.Contains(field.Section) ? field.Section : "student",
                    Enabled = field.Enabled, Required = field.Enabled && field.Required,
                });
            }
            return result;
        }

        private static string Label(string? label)
        {
            var value = label?.Trim() ?? "";
            if (value.Length is 0 or > 60) throw new DomainValidationException("A field label must be 1 to 60 characters.");
            return value;
        }

        [GeneratedRegex("^custom_[a-z0-9_]{1,30}$")]
        private static partial Regex CustomKey();

        // Only the choices are stored (a built-in's type, section and default label come from the
        // catalog), which keeps the list inside the setting's column.
        private sealed record Stored(string K, bool E, bool R, string? L = null, string? T = null, string? S = null, List<string>? O = null);

        private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
        {
            DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull,
            Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        };

        public static string Serialize(IReadOnlyList<EnrollmentFieldDto> fields)
        {
            var stored = Normalize(fields).Select(f =>
            {
                var known = Catalog.FirstOrDefault(k => k.Key == f.Key);
                return known is null
                    ? new Stored(f.Key, f.Enabled, f.Required, f.Label, f.Type, f.Section, f.Options)
                    : new Stored(f.Key, f.Enabled, f.Required, f.Label == known.Label ? null : f.Label);
            });
            var json = JsonSerializer.Serialize(stored, Json);
            return json.Length <= MaxStoredLength
                ? json
                : throw new DomainValidationException("The enrollment form is too long: shorten labels or remove some extra fields.");
        }

        public static List<EnrollmentFieldDto> Parse(string? storedJson)
        {
            if (string.IsNullOrWhiteSpace(storedJson)) return ExistingTenantDefaults();
            var stored = JsonSerializer.Deserialize<List<Stored>>(storedJson, Json) ?? [];
            return Normalize([.. stored.Select(s => new EnrollmentFieldDto
            {
                Key = s.K, Enabled = s.E, Required = s.R, Label = s.L ?? "", Type = s.T ?? "text", Section = s.S ?? "student", Options = s.O,
            })]);
        }
    }
}
