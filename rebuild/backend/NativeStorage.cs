using AgentBoard.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage;

namespace AgentBoard.Rebuild;

internal static class NativeStorage
{
    private const int ApplicationId = 0x41425244;
    // Increment this when the persisted EF model changes after release.
    private const int Version = 2;

    internal static string SchemaScript()
    {
        var options = new DbContextOptionsBuilder<AppDbContext>().UseSqlite("Data Source=:memory:")
            .ReplaceService<IModelCustomizer, RebuildModelCustomizer>().Options;
        using var db = new AppDbContext(options);
        return db.Database.GenerateCreateScript() + $"\nPRAGMA application_id={ApplicationId};\nPRAGMA user_version={Version};\n";
    }

    internal static async Task InitializeAsync(AppDbContext db, CancellationToken ct = default)
    {
        await db.Database.OpenConnectionAsync(ct);
        try
        {
            await using (var tx = await db.Database.BeginTransactionAsync(ct))
            {
                async Task<long> Number(string sql)
                {
                    using var command = db.Database.GetDbConnection().CreateCommand();
                    command.Transaction = tx.GetDbTransaction();
                    command.CommandText = sql;
                    return Convert.ToInt64(await command.ExecuteScalarAsync(ct));
                }
                var tables = await Number("SELECT count(*) FROM sqlite_schema WHERE type='table' AND name NOT LIKE 'sqlite_%'");
                if (tables == 0)
                {
                    using var create = db.Database.GetDbConnection().CreateCommand();
                    create.Transaction = tx.GetDbTransaction();
                    create.CommandText = SchemaScript();
                    await create.ExecuteNonQueryAsync(ct);
                }
                else
                {
                    var applicationId = await Number("PRAGMA application_id");
                    var version = await Number("PRAGMA user_version");
                    if (applicationId == ApplicationId && version == 1)
                    {
                        // SQLite cannot relax a column constraint in place. Working in the
                        // same transaction preserves ids, indexes and the autoincrement sequence.
                        await db.Database.ExecuteSqlRawAsync("""
                            ALTER TABLE document_revisions RENAME COLUMN author TO previous_author;
                            ALTER TABLE document_revisions ADD COLUMN author TEXT NULL;
                            UPDATE document_revisions SET author = previous_author;
                            ALTER TABLE document_revisions DROP COLUMN previous_author;
                            PRAGMA user_version=2;
                            """, ct);
                    }
                    else if (applicationId != ApplicationId || version != Version)
                        throw new InvalidOperationException("Existing database uses another schema. Run the offline migrate_sqlite.py command with a fresh target file; see backend/STORAGE.md.");
                }
                await tx.CommitAsync(ct);
            }
            await db.Database.ExecuteSqlRawAsync("PRAGMA journal_mode=WAL", ct);
        }
        finally { await db.Database.CloseConnectionAsync(); }
    }
}
