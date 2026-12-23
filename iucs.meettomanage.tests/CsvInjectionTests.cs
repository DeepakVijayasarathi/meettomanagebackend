using iucs.meettomanage.api.Controllers;
using iucs.meettomanage.application.Common;
using Xunit;

namespace iucs.meettomanage.tests
{
    /// <summary>CSV injection and quoting for every export path (academy data ZIP, report CSVs, bulk exports).</summary>
    public class CsvInjectionTests
    {
        [Theory]
        [InlineData("=SUM(A1)", "'=SUM(A1)")]
        [InlineData("@cmd", "'@cmd")]
        [InlineData("-2+3", "'-2+3")]
        [InlineData("\tcmd", "'\tcmd")]
        public void Academy_data_export_neutralises_formula_leads(string input, string expected)
        {
            Assert.Equal(expected, AcademyDataController.Cell(input));
        }

        [Fact]
        public void Academy_data_export_leaves_plain_numbers_and_phone_numbers_alone()
        {
            Assert.Equal("-5", AcademyDataController.Cell("-5"));
            Assert.Equal("+919876543210", AcademyDataController.Cell("+919876543210"));
            Assert.Equal("1500.50", AcademyDataController.Cell("1500.50"));
        }

        [Fact]
        public void Academy_data_export_quotes_commas_quotes_and_newlines()
        {
            Assert.Equal("\"Rao, Ravi\"", AcademyDataController.Cell("Rao, Ravi"));
            Assert.Equal("\"say \"\"hi\"\"\"", AcademyDataController.Cell("say \"hi\""));
            Assert.Equal("\"a\nb\"", AcademyDataController.Cell("a\nb"));
        }

        [Theory]
        [InlineData("=1+1", "'=1+1")]
        [InlineData("+49 30", "'+49 30")]
        [InlineData("@user", "'@user")]
        [InlineData("\tx", "'\tx")]
        public void Shared_csv_writer_neutralises_formula_leads(string input, string expected)
        {
            Assert.Equal(expected, CsvWriter.Escape(input));
        }

        [Fact]
        public void Shared_csv_writer_handles_null_empty_and_plain_values()
        {
            Assert.Equal("", CsvWriter.Escape(null));
            Assert.Equal("", CsvWriter.Escape(""));
            Assert.Equal("Physics", CsvWriter.Escape("Physics"));
            Assert.Equal("\"Dept, North\"", CsvWriter.Escape("Dept, North"));
        }

        [Fact]
        public void BuildCsv_keeps_column_count_when_a_department_name_has_a_comma()
        {
            var csv = CsvWriter.BuildCsv(["Invoice", "Department"], [["INV-1", "Science, Senior"], ["INV-2", "=cmd"]]);
            var lines = csv.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => l.TrimEnd('\r')).ToArray();
            Assert.Equal("INV-1,\"Science, Senior\"", lines[1]);
            Assert.Equal("INV-2,'=cmd", lines[2]);
        }
    }
}
