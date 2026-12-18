using System.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Npgsql;
using Pms.Application.Features.Guests;
using Pms.Contracts.Common;
using Pms.Domain.Guests;
using Pms.Infrastructure.Persistence;

namespace Pms.Infrastructure.Services;

public sealed class DocumentStorageOptions
{
    public const string Section = "Storage";

    /// <summary>Folder for encrypted identity-document scans. Relative paths are under the content root. Never under wwwroot.</summary>
    public string IdDocumentsPath { get; set; } = "App_Data/id-documents";
}

/// <summary>
/// Encrypted scans on the local file system, named by a random id (no personal data in the path). An Azure Blob or S3
/// implementation can replace this behind <see cref="IDocumentBlobStore"/>.
/// </summary>
public sealed class FileSystemDocumentBlobStore(IOptions<DocumentStorageOptions> options, Microsoft.Extensions.Hosting.IHostEnvironment env) : IDocumentBlobStore
{
    private readonly string _root = Path.GetFullPath(Path.Combine(env.ContentRootPath, options.Value.IdDocumentsPath));

    public async Task SaveAsync(string name, byte[] content, CancellationToken cancellationToken)
    {
        var path = PathFor(name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        // Write to a temporary file first so a reader never sees half a file.
        var temp = path + ".tmp";
        await File.WriteAllBytesAsync(temp, content, cancellationToken);
        File.Move(temp, path, overwrite: false);
    }

    public async Task<byte[]?> ReadAsync(string name, CancellationToken cancellationToken)
    {
        var path = PathFor(name);
        return File.Exists(path) ? await File.ReadAllBytesAsync(path, cancellationToken) : null;
    }

    private string PathFor(string name)
    {
        if (name.Length != 32 || !name.All(char.IsAsciiHexDigit)) throw new ArgumentException("Invalid blob name.", nameof(name));
        // Two-level fan-out keeps directories small.
        return Path.Combine(_root, name[..2], name + ".bin");
    }
}

/// <summary>
/// The duplicate queue as one read-only SQL query: a union of self-joins on the indexed matching keys, scored with the
/// points from <see cref="GuestMatching"/>, minus dismissed pairs, paged in the database. Only reads; the property is
/// passed explicitly because raw SQL does not get the EF property filter.
/// </summary>
public sealed class SqlGuestDuplicateFinder(PmsDbContext db) : IGuestDuplicateFinder
{
    private static readonly string Pairs = $"""
        WITH g AS (
            SELECT id, first_name_key, last_name_key, date_of_birth, email_key
            FROM guests WHERE property_id = @p AND is_active),
        ph AS (
            SELECT DISTINCT x.guest_id, x.number_key FROM guest_phones x JOIN g ON g.id = x.guest_id WHERE x.number_key <> ''),
        doc AS (
            SELECT DISTINCT d.guest_id, d.number_hash FROM guest_identity_documents d JOIN g ON g.id = d.guest_id WHERE d.is_active),
        m AS (
            SELECT a.guest_id AS a_id, b.guest_id AS b_id, 'IdDocument' AS rule, {GuestMatching.IdDocumentPoints} AS pts
              FROM doc a JOIN doc b ON a.number_hash = b.number_hash AND a.guest_id < b.guest_id
            UNION ALL
            SELECT a.id, b.id, 'NameAndDateOfBirth', {GuestMatching.NameAndBirthDatePoints}
              FROM g a JOIN g b ON a.last_name_key = b.last_name_key AND a.first_name_key = b.first_name_key
               AND a.date_of_birth = b.date_of_birth AND a.id < b.id AND a.first_name_key <> '' AND a.last_name_key <> ''
            UNION ALL
            SELECT LEAST(a.id, b.id), GREATEST(a.id, b.id), 'SwappedNameAndDateOfBirth', {GuestMatching.SwappedNameAndBirthDatePoints}
              FROM g a JOIN g b ON a.first_name_key = b.last_name_key AND a.last_name_key = b.first_name_key
               AND a.date_of_birth = b.date_of_birth AND a.id < b.id AND a.first_name_key <> a.last_name_key
               AND a.first_name_key <> '' AND a.last_name_key <> ''
            UNION ALL
            SELECT a.id, b.id, 'NameOnly', {GuestMatching.NameOnlyPoints}
              FROM g a JOIN g b ON a.last_name_key = b.last_name_key AND a.first_name_key = b.first_name_key
               AND a.id < b.id AND (a.date_of_birth IS NULL OR b.date_of_birth IS NULL) AND a.first_name_key <> '' AND a.last_name_key <> ''
            UNION ALL
            SELECT a.id, b.id, 'Email', {GuestMatching.EmailPoints}
              FROM g a JOIN g b ON a.email_key = b.email_key AND a.id < b.id AND a.email_key <> ''
            UNION ALL
            SELECT a.guest_id, b.guest_id, 'Phone', {GuestMatching.PhonePoints}
              FROM ph a JOIN ph b ON a.number_key = b.number_key AND a.guest_id < b.guest_id),
        scored AS (
            SELECT a_id, b_id, LEAST(100, SUM(pts))::int AS score, array_agg(rule ORDER BY rule) AS rules
            FROM (SELECT DISTINCT a_id, b_id, rule, pts FROM m) u
            WHERE NOT EXISTS (SELECT 1 FROM guest_duplicate_dismissals x WHERE x.guest_a_id = u.a_id AND x.guest_b_id = u.b_id)
            GROUP BY a_id, b_id)
        """;

    public async Task<PagedResponse<DuplicatePairRow>> FindAsync(Guid propertyId, int minScore, int page, int pageSize, CancellationToken cancellationToken)
    {
        var connection = (NpgsqlConnection)db.Database.GetDbConnection();
        var opened = connection.State != ConnectionState.Open;
        if (opened) await connection.OpenAsync(cancellationToken);
        try
        {
            int total;
            await using (var count = new NpgsqlCommand(Pairs + " SELECT count(*)::int FROM scored WHERE score >= @min", connection))
            {
                count.Parameters.AddWithValue("p", propertyId);
                count.Parameters.AddWithValue("min", minScore);
                total = (int)(await count.ExecuteScalarAsync(cancellationToken))!;
            }

            var rows = new List<DuplicatePairRow>();
            await using (var cmd = new NpgsqlCommand(Pairs + """
                 SELECT a_id, b_id, score, rules FROM scored WHERE score >= @min
                 ORDER BY score DESC, a_id, b_id LIMIT @take OFFSET @skip
                """, connection))
            {
                cmd.Parameters.AddWithValue("p", propertyId);
                cmd.Parameters.AddWithValue("min", minScore);
                cmd.Parameters.AddWithValue("take", pageSize);
                cmd.Parameters.AddWithValue("skip", (page - 1) * pageSize);
                await using var reader = await cmd.ExecuteReaderAsync(cancellationToken);
                while (await reader.ReadAsync(cancellationToken))
                    rows.Add(new DuplicatePairRow(reader.GetGuid(0), reader.GetGuid(1), reader.GetInt32(2), reader.GetFieldValue<string[]>(3)));
            }
            return new PagedResponse<DuplicatePairRow>(rows, total, page, pageSize, (int)Math.Ceiling(total / (double)pageSize));
        }
        finally
        {
            if (opened) await connection.CloseAsync();
        }
    }
}
