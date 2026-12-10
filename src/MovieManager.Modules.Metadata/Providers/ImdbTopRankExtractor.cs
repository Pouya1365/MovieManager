namespace MovieManager.Modules.Metadata.Providers;

internal static class ImdbTopRankExtractor
{
    internal const string Script = """
    (expectedId) => {
        const id = (location.pathname.match(/^\/title\/(tt\d+)(?:\/|$)/i) || [])[1];
        if (!expectedId || id?.toLowerCase() !== expectedId.toLowerCase()) return 0;
        const rank = value => {
            const number = typeof value === 'number' ? value :
                typeof value === 'string' && /^\d+$/.test(value.trim()) ? Number(value) : 0;
            return Number.isInteger(number) && number >= 1 && number <= 250 ? number : 0;
        };
        for (const script of document.querySelectorAll('script#__NEXT_DATA__')) {
            try {
                const props = JSON.parse(script.textContent || '{}')?.props?.pageProps;
                for (const title of [props?.mainColumnData, props?.aboveTheFoldData, props?.contentData?.data?.title]) {
                    if (!title || (title.id && title.id.toLowerCase() !== expectedId.toLowerCase())) continue;
                    // Top chart rank is distinct from popularity/meter rank and aggregate rating.
                    for (const value of [title.topRank?.rank, title.ratingsSummary?.topRanking?.rank]) {
                        const found = rank(value);
                        if (found) return found;
                    }
                }
            } catch { }
        }
        // Accept only a link to the movie Top 250 chart with an explicit ranked label.
        for (const anchor of document.querySelectorAll('a[href]')) {
            try {
                const url = new URL(anchor.href, location.href);
                if (!['www.imdb.com', 'imdb.com'].includes(url.hostname) || url.pathname.replace(/\/$/, '') !== '/chart/top') continue;
                const text = (anchor.innerText || '').replace(/\s+/g, ' ').trim();
                const match = text.match(/^(?:Top rated movie|Top rated|Top 250 movies?)\s*#\s*(\d+)$/i);
                const found = match ? rank(match[1]) : 0;
                if (found) return found;
            } catch { }
        }
        return 0;
    }
    """;
}
