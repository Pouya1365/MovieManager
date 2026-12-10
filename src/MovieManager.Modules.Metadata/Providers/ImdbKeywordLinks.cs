namespace MovieManager.Modules.Metadata.Providers;

internal static class ImdbKeywordLinks
{
    // Read IDs only from real links. A text slug such as keywords=gangster is not an ID.
    internal const string Script = """
    () => JSON.stringify(Array.from(document.querySelectorAll('main a[href]')).flatMap(a => {
        try {
            const url = new URL(a.href, location.href);
            if (url.hostname !== 'www.imdb.com' && url.hostname !== 'imdb.com') return [];
            const pathId = url.pathname.match(/^\/(?:interest|keyword)\/(kw\d+)\/?$/i)?.[1];
            const queryId = url.searchParams.get('keywords') || url.searchParams.get('keyword');
            const id = pathId || (/^kw\d+$/i.test(queryId || '') ? queryId : '');
            const name = (a.innerText || '').replace(/\s+/g, ' ').trim();
            return id && name ? [{ id: id.toLowerCase(), name }] : [];
        } catch { return []; }
    }))
    """;
}
