namespace GraphIntake;

public sealed class PriceQuery(NoticeStore store, TextWriter output)
{
    // The digest binds this opt-in cloud demo to the bundled synthetic PDF.
    private const string FixtureDigest = "0a4fa45c4716dc1bfd148795d6477d804c9e389da1e933bcdd656147f691ebff";
    private static readonly PriceNotice FixtureNotice = new("PX-1042", 12.40m, new DateOnly(2027, 1, 1), 1);

    public async Task WriteAsync(string user, string product, CancellationToken cancellationToken,
        Func<PriceNotice, CancellationToken, Task<bool>>? tryClaude = null)
    {
        var entry = await store.FindVisibleAsync(user, product, cancellationToken);
        await output.WriteLineAsync($"Query | {user} | {product}");
        if (entry is null)
        {
            await output.WriteLineAsync("  No accessible notice.");
            return;
        }

        var notice = entry.Notice;
        var priceAndDate = FormattableString.Invariant($"A${notice.Amount:F2} effective {notice.EffectiveDate:yyyy-MM-dd}");
        var verified = false;
        if (tryClaude is not null)
        {
            if (entry.Digest == FixtureDigest && notice == FixtureNotice)
            {
                verified = await tryClaude(notice, cancellationToken);
                if (!verified)
                    await output.WriteLineAsync("  Claude answer unavailable. Showing offline lookup.");
            }
            else
            {
                await output.WriteLineAsync("  Claude mode is available for the bundled fixture only. Showing offline lookup.");
            }
        }

        var answer = verified ? $"Claude-assisted | {notice.ProductCode} is {priceAndDate}." : priceAndDate;
        await output.WriteLineAsync($"  {answer}");
        await output.WriteLineAsync($"  Source (page {notice.Page}) {entry.Source.AbsoluteUri}");
    }
}
