using System.Text.RegularExpressions;
using iucs.meettomanage.domain.Entities.Marketing;
using iucs.meettomanage.domain.Migrations;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Migrations.Operations;
using Xunit;

namespace iucs.meettomanage.tests
{
    /// <summary>
    /// Guards against hand-written migrations that drift from the model. The first AddReviews used PascalCase columns and
    /// unquoted PascalCase names in index filters: Postgres folded the filter to lower case, the CREATE INDEX failed with
    /// 'column "isdeleted" does not exist', and every tenant's startup migration aborted there, which in turn left later
    /// migrations (invoice recovery columns) unapplied and every invoice query returning 500 in production.
    /// </summary>
    public class MigrationSchemaTests : IDisposable
    {
        private readonly TestDatabase _db = new();

        public void Dispose() => _db.Dispose();

        [Theory]
        [InlineData(typeof(Review), "reviews")]
        [InlineData(typeof(ReviewRequest), "review_requests")]
        public void AddReviews_creates_exactly_the_columns_the_model_maps(Type entity, string table)
        {
            var create = new AddReviews().UpOperations.OfType<CreateTableOperation>().Single(o => o.Name == table);
            var modelColumns = _db.Context.Model.FindEntityType(entity)!
                .GetProperties().Select(p => p.GetColumnName(StoreObjectIdentifier.Table(table))).OrderBy(x => x).ToArray();

            Assert.Equal(modelColumns, create.Columns.Select(c => c.Name).OrderBy(x => x).ToArray());
        }

        [Fact]
        public void No_migration_index_filter_uses_an_unquoted_mixed_case_identifier()
        {
            var migrationTypes = typeof(AddReviews).Assembly.GetTypes()
                .Where(t => typeof(Migration).IsAssignableFrom(t) && !t.IsAbstract && t.GetConstructor(Type.EmptyTypes) != null);
            var offenders = new List<string>();
            foreach (var type in migrationTypes)
            {
                var migration = (Migration)Activator.CreateInstance(type)!;
                foreach (var index in migration.UpOperations.OfType<CreateIndexOperation>().Where(i => i.Filter != null))
                {
                    var unquoted = Regex.Replace(index.Filter!, "\"[^\"]*\"|'[^']*'", " ");
                    if (Regex.IsMatch(unquoted, @"\b[a-z]+[A-Z]\w*|\b[A-Z][a-z]+[A-Z]\w*"))
                        offenders.Add($"{type.Name}.{index.Name}: {index.Filter}");
                }
            }

            Assert.True(offenders.Count == 0, "Postgres folds unquoted identifiers to lower case:\n" + string.Join("\n", offenders));
        }
    }
}
