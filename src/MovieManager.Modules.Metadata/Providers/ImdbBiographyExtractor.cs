namespace MovieManager.Modules.Metadata.Providers;

/// <summary>Runs in the loaded page. Only accepts biography fields for the requested person.</summary>
internal static class ImdbBiographyExtractor
{
    internal const string Script = """
    (expectedId) => {
        const clean = s => typeof s === 'string' ? s.replace(/\s+/g, ' ').trim() : '';
        const valid = s => { s = clean(s); return s.length >= 60 && s.length <= 30000 ? s : ''; };
        const personId = value => {
            const match = String(value || '').match(/(?:^|\/)(nm\d+)(?:\/|$|[?#])/i);
            return match ? match[1].toLowerCase() : '';
        };
        expectedId = expectedId.toLowerCase();
        if (personId(location.pathname) !== expectedId) return '';
        const canonical = document.querySelector('link[rel="canonical"]');
        if (canonical && personId(canonical.href) !== expectedId) return '';

        // New IMDb person pages expose the biography under pageProps.aboveTheFold.bio.text.plainText.
        // Support this first, followed by legacy mainColumnData / aboveTheFoldData.
        // Follow only known biography containers, never arbitrary descendants such as
        // film plots, authors, recommendations, or another person's biography.
        const bioText = (v, depth = 0) => {
            if (!v || depth > 12) return '';
            if (typeof v === 'string') return valid(v);
            if (Array.isArray(v)) {
                for (const item of v) { const text = bioText(item, depth + 1); if (text) return text; }
                return '';
            }
            if (typeof v !== 'object') return '';
            const id = personId(v.id || v.url || v['@id']);
            if (id && id !== expectedId) return '';
            for (const key of ['plainText', 'text', 'body', 'edges', 'node']) {
                const text = bioText(v[key], depth + 1);
                if (text) return text;
            }
            return '';
        };
        for (const script of document.querySelectorAll('script#__NEXT_DATA__')) {
            try {
                const props = JSON.parse(script.textContent || '{}')?.props?.pageProps;
                for (const data of [props?.aboveTheFold, props?.mainColumnData, props?.aboveTheFoldData]) {
                    if (!data || personId(data.id) !== expectedId) continue;
                    for (const key of ['miniBios', 'miniBio', 'biography', 'biographies', 'bio']) {
                        const text = bioText(data[key]);
                        if (text) return text;
                    }
                }
            } catch (_) { }
        }

        // Read only the prose within the biography section. Never use whole-page
        // text or SEO descriptions, and do not cut prose at words like "family".
        for (const section of document.querySelectorAll('[data-testid="sub-section-mini_bio"], [data-testid="mini-bio"]')) {
            for (const prose of section.querySelectorAll('.ipc-html-content-inner-div')) {
                const text = valid(prose.innerText);
                if (text) return text;
            }
        }
        return '';
    }
    """;
}
