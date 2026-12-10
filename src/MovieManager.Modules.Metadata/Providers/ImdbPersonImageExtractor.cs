namespace MovieManager.Modules.Metadata.Providers;

internal static class ImdbPersonImageExtractor
{
    internal const string Script = """
    (expectedId) => {
        const personId = value => (String(value || '').match(/(?:^|\/)(nm\d+)(?:\/|$|[?#])/i) || [])[1]?.toLowerCase();
        expectedId = expectedId.toLowerCase();
        if (personId(location.pathname) !== expectedId) return '';
        const canonical = document.querySelector('link[rel="canonical"]');
        if (canonical && personId(canonical.href) !== expectedId) return '';
        const photo = value => {
            const raw = typeof value === 'string' ? value : (value?.url || value?.imageUrl || value?.src || value?.image?.url);
            try {
                const url = new URL(raw);
                if (url.protocol !== 'https:' || url.hostname !== 'm.media-amazon.com') return '';
                if (!/^\/images\/M\/MV5[^/]+\.(?:jpe?g|png|webp)$/i.test(url.pathname)) return ''; // Accept IMDb's ._V1_ image transforms
                return url.href;
            } catch { return ''; }
        };
        for (const script of document.querySelectorAll('script#__NEXT_DATA__')) {
            try {
                const props = JSON.parse(script.textContent || '{}')?.props?.pageProps;
                // The name-page scraper also uses contentData.entityMetadata (often without id).
                const entity = props?.contentData?.entityMetadata;
                for (const person of [props?.aboveTheFoldData, props?.mainColumnData, entity, entity?.data?.name]) {
                    if (!person) continue;
                    const id = personId(person.id || person.nameId || person.url);
                    if (id && id !== expectedId) continue;
                    // Only these page-root person objects may inherit the verified route identity.
                    const result = photo(person.primaryImage) || photo(person.primaryImage?.image) || photo(person.primaryImage?.url) || photo(person.image) || photo(person.images?.primaryImage);
                    if (result) return result;
                }
            } catch { }
        }
        const readPerson = value => {
            if (!value) return '';
            if (Array.isArray(value)) { for (const item of value) { const found=readPerson(item); if(found) return found; } return ''; }
            const types = Array.isArray(value['@type']) ? value['@type'] : [value['@type']];
            if (types.includes('Person') && personId(value.url || value['@id']) === expectedId) {
                const result=photo(value.image); if(result) return result;
            }
            return value['@graph'] ? readPerson(value['@graph']) : '';
        };
        for (const script of document.querySelectorAll('script[type="application/ld+json"]')) {
            try { const result=readPerson(JSON.parse(script.textContent || '{}')); if(result) return result; } catch { }
        }
        // Use only a portrait linked to this person's own media viewer in the hero.
        for (const anchor of document.querySelectorAll('[data-testid="hero-media__poster"] a[href]')) {
            if (personId(anchor.getAttribute('href')) !== expectedId || !anchor.getAttribute('href').includes('/mediaviewer/')) continue;
            const img=anchor.querySelector('img');
            const result=photo(img?.currentSrc) || photo(img?.src) || photo(img?.getAttribute('data-src')); if(result) return result;
        }
        // A person profile's hero portrait may be an img without an enclosing media-viewer link.
        // This is confined to IMDb's person hero after route/canonical identity checks.
        for (const img of document.querySelectorAll('[data-testid="hero-media__poster"] img, [data-testid="hero-media__portrait"] img, [data-testid="nm-hero-media__poster"] img')) {
            const result = photo(img.currentSrc) || photo(img.src) || photo(img.getAttribute('data-src'));
            if (result) return result;
        }
        // IMDb name pages may publish only the profile portrait in OpenGraph metadata.
        // Require verified nm identity and IMDb MV5 image URL (reject IMDb logos).
        for (const selector of ['meta[property="og:image"]', 'meta[name="twitter:image"]']) {
            const img = document.querySelector(selector);
            const found = photo(img?.content);
            if (found) return found;
        }
        return '';
    }
    """;
}
