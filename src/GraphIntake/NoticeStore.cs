using Npgsql;

namespace GraphIntake;

public sealed record FiledNotice(string Digest, PriceNotice Notice, string DriveId, string ItemId, Uri Source);

public sealed class NoticeStore(NpgsqlDataSource database)
{
    public async Task InitializeAsync(string driveId, CancellationToken cancellationToken)
    {
        const string schema = """
            CREATE TABLE IF NOT EXISTS notices (
                sha256 text PRIMARY KEY,
                product_code text NOT NULL,
                amount numeric(11,2) NOT NULL CHECK (amount > 0),
                effective_on date NOT NULL,
                page integer NOT NULL CHECK (page > 0),
                drive_id text NOT NULL,
                item_id text NOT NULL,
                web_url text NOT NULL
            );
            CREATE TABLE IF NOT EXISTS library_grants (
                user_id text NOT NULL,
                drive_id text NOT NULL,
                PRIMARY KEY (user_id, drive_id)
            );
            """;
        await using var command = database.CreateCommand(schema);
        await command.ExecuteNonQueryAsync(cancellationToken);
        await using var grant = database.CreateCommand("""
            INSERT INTO library_grants (user_id, drive_id) VALUES ('reader', $1) ON CONFLICT DO NOTHING
            """);
        grant.Parameters.AddWithValue(driveId);
        await grant.ExecuteNonQueryAsync(cancellationToken);
    }

    public async Task<bool> ContainsAsync(string digest, CancellationToken cancellationToken)
    {
        await using var command = database.CreateCommand("SELECT EXISTS (SELECT 1 FROM notices WHERE sha256 = $1)");
        command.Parameters.AddWithValue(digest);
        return (bool)(await command.ExecuteScalarAsync(cancellationToken))!;
    }

    public async Task SaveAsync(FiledNotice entry, CancellationToken cancellationToken)
    {
        await using var command = database.CreateCommand("""
            INSERT INTO notices (sha256, product_code, amount, effective_on, page, drive_id, item_id, web_url)
            VALUES ($1, $2, $3, $4, $5, $6, $7, $8)
            ON CONFLICT (sha256) DO NOTHING
            """);
        command.Parameters.AddWithValue(entry.Digest);
        command.Parameters.AddWithValue(entry.Notice.ProductCode);
        command.Parameters.AddWithValue(entry.Notice.Amount);
        command.Parameters.AddWithValue(entry.Notice.EffectiveDate);
        command.Parameters.AddWithValue(entry.Notice.Page);
        command.Parameters.AddWithValue(entry.DriveId);
        command.Parameters.AddWithValue(entry.ItemId);
        command.Parameters.AddWithValue(entry.Source.AbsoluteUri);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    public async Task<FiledNotice?> FindVisibleAsync(string user, string productCode, CancellationToken cancellationToken)
    {
        await using var command = database.CreateCommand("""
            SELECT n.sha256, n.product_code, n.amount, n.effective_on, n.page, n.drive_id, n.item_id, n.web_url
            FROM notices n
            INNER JOIN library_grants g ON g.drive_id = n.drive_id
            WHERE g.user_id = $1 AND n.product_code = $2
            ORDER BY n.effective_on DESC, n.sha256
            LIMIT 1
            """);
        command.Parameters.AddWithValue(user);
        command.Parameters.AddWithValue(productCode);
        await using var rows = await command.ExecuteReaderAsync(cancellationToken);
        if (!await rows.ReadAsync(cancellationToken))
            return null;

        var notice = new PriceNotice(rows.GetString(1), rows.GetDecimal(2), rows.GetFieldValue<DateOnly>(3), rows.GetInt32(4));
        return new FiledNotice(rows.GetString(0), notice, rows.GetString(5), rows.GetString(6), new Uri(rows.GetString(7)));
    }
}
