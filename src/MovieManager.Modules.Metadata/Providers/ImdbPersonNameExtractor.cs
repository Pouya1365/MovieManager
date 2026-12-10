namespace MovieManager.Modules.Metadata.Providers;

internal static class ImdbPersonNameExtractor
{
    internal const string Script = """
    (expectedId) => {
        const id = value => (String(value || '').match(/(?:^|\/)(nm\d+)(?:\/|$|[?#])/i) || [])[1]?.toLowerCase();
        expectedId = expectedId.toLowerCase();
        if (id(location.pathname) !== expectedId) return '';
        const canonical = document.querySelector('link[rel="canonical"]');
        if (canonical && id(canonical.href) !== expectedId) return '';
        const text = value => typeof value === 'string' ? value.trim() : '';
        for (const script of document.querySelectorAll('script#__NEXT_DATA__')) {
            try {
                const props=JSON.parse(script.textContent || '{}')?.props?.pageProps;
                const entity=props?.contentData?.entityMetadata;
                for (const person of [props?.aboveTheFoldData, props?.mainColumnData, entity, entity?.data?.name]) {
                    if (!person) continue;
                    const personId=id(person.id || person.nameId || person.url);
                    if (personId && personId !== expectedId) continue;
                    const name=text(person.nameText?.text) || text(person.name);
                    if (name) return name;
                }
            } catch { }
        }
        const read = value => {
            if (!value) return '';
            if (Array.isArray(value)) { for (const item of value) { const found=read(item); if(found) return found; } return ''; }
            const types=Array.isArray(value['@type']) ? value['@type'] : [value['@type']];
            if (types.includes('Person') && id(value.url || value['@id']) === expectedId) return text(value.name);
            return value['@graph'] ? read(value['@graph']) : '';
        };
        for (const script of document.querySelectorAll('script[type="application/ld+json"]')) {
            try { const name=read(JSON.parse(script.textContent || '{}')); if(name) return name; } catch { }
        }
        return '';
    }
    """;
}
