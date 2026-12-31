// Build-time localization for all 15 Octelyo languages (aligned with Moneta).
export const languages = Object.freeze([
  { code: 'fr', shortLabel: 'FR', name: 'Français', htmlLang: 'fr', ogLocale: 'fr_FR' },
  { code: 'en', shortLabel: 'EN', name: 'English', htmlLang: 'en', ogLocale: 'en_US' },
  { code: 'ru', shortLabel: 'RU', name: 'Русский', htmlLang: 'ru', ogLocale: 'ru_RU' },
  { code: 'de', shortLabel: 'DE', name: 'Deutsch', htmlLang: 'de', ogLocale: 'de_DE' },
  { code: 'es', shortLabel: 'ES', name: 'Español', htmlLang: 'es', ogLocale: 'es_ES' },
  { code: 'it', shortLabel: 'IT', name: 'Italiano', htmlLang: 'it', ogLocale: 'it_IT' },
  { code: 'pt', shortLabel: 'PT', name: 'Português', htmlLang: 'pt', ogLocale: 'pt_PT' },
  { code: 'pl', shortLabel: 'PL', name: 'Polski', htmlLang: 'pl', ogLocale: 'pl_PL' },
  { code: 'be', shortLabel: 'BE', name: 'Беларуская', htmlLang: 'be', ogLocale: 'be_BY' },
  { code: 'uk', shortLabel: 'UK', name: 'Українська', htmlLang: 'uk', ogLocale: 'uk_UA' },
  { code: 'nl', shortLabel: 'NL', name: 'Nederlands', htmlLang: 'nl', ogLocale: 'nl_NL' },
  { code: 'cs', shortLabel: 'CS', name: 'Čeština', htmlLang: 'cs', ogLocale: 'cs_CZ' },
  { code: 'zh-Hans', shortLabel: '中文', name: '简体中文', htmlLang: 'zh-Hans', ogLocale: 'zh_CN' },
  { code: 'ja', shortLabel: 'JA', name: '日本語', htmlLang: 'ja', ogLocale: 'ja_JP' },
  { code: 'tr', shortLabel: 'TR', name: 'Türkçe', htmlLang: 'tr', ogLocale: 'tr_TR' },
]);

export const defaultLanguage = 'en';

export function escapeMarkup(value) {
  return String(value).replace(/[&<>"']/g, (character) => (
    { '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;' }[character]
  ));
}

export function normalizeNfc(value) {
  return typeof value === 'string' ? value.normalize('NFC') : value;
}

export function pageSuffix(filename) {
  return filename === 'index.html' ? '' : filename.slice(0, -5);
}

export function localizedPath(code, suffix = '') {
  return `/${code}/${suffix}`;
}

export function languageLinks(code, filename) {
  return languages.map((lang) => {
    const current = lang.code === code ? ' aria-current="page"' : '';
    const target = filename === '404.html'
      ? `/${lang.code}/404.html`
      : localizedPath(lang.code, pageSuffix(filename));
    return `<a href="${target}" lang="${lang.htmlLang}" hreflang="${lang.htmlLang}" data-language="${lang.code}"${current}>${escapeMarkup(lang.name)}</a>`;
  }).join('');
}

export function pageMetadata(config, langObj, filename, description) {
  const origin = config.productionOrigin;
  if (!origin) return '';
  const suffix = pageSuffix(filename);
  const canonical = `${origin}${localizedPath(langObj.code, suffix)}`;
  const image = `${origin}/assets/share-octelyo.png`;
  const alternates = languages.map((l) =>
    `<link rel="alternate" hreflang="${l.htmlLang}" href="${origin}${localizedPath(l.code, suffix)}">`,
  );
  const meta = [
    `<link rel="canonical" href="${escapeMarkup(canonical)}">`,
    ...alternates,
    `<link rel="alternate" hreflang="x-default" href="${escapeMarkup(`${origin}${localizedPath(defaultLanguage, suffix)}`)}">`,
    `<meta property="og:url" content="${escapeMarkup(canonical)}">`,
    `<meta property="og:image" content="${escapeMarkup(image)}">`,
    `<meta property="og:image:width" content="1200">`,
    `<meta property="og:image:height" content="630">`,
    `<meta name="twitter:image" content="${escapeMarkup(image)}">`,
  ];
  if (filename === 'index.html') {
    meta.push(`<script type="application/ld+json">${JSON.stringify({
      '@context': 'https://schema.org',
      '@type': 'WebSite',
      name: config.productName,
      url: canonical,
      inLanguage: langObj.htmlLang,
    })}</script>`);
    // Honest SoftwareApplication schema: NO fabricated ratings, reviews, or download counts.
    meta.push(`<script type="application/ld+json">${JSON.stringify({
      '@context': 'https://schema.org',
      '@type': 'SoftwareApplication',
      name: config.productName,
      description,
      applicationCategory: 'UtilitiesApplication',
      operatingSystem: 'Windows 10, Windows 11',
      softwareVersion: config.stablePublished ? config.stableVersion : config.version,
      offers: { '@type': 'Offer', price: '0', priceCurrency: 'EUR' },
      license: config.licenseUrl,
      author: {
        '@type': 'Person',
        name: config.ecosystem.developerName,
        url: config.ecosystem.developerSite,
      },
      url: canonical,
    })}</script>`);
  }
  return meta.join('\n  ');
}

export function sitemap(config, indexablePages) {
  const origin = config.productionOrigin;
  const groups = indexablePages.map(pageSuffix).flatMap((suffix) => {
    const alternates = [
      `    <xhtml:link rel="alternate" hreflang="x-default" href="${escapeMarkup(`${origin}${localizedPath(defaultLanguage, suffix)}`)}" />`,
      ...languages.map((l) =>
        `    <xhtml:link rel="alternate" hreflang="${l.htmlLang}" href="${escapeMarkup(`${origin}${localizedPath(l.code, suffix)}`)}" />`,
      ),
    ].join('\n');
    return languages.map((l) => [
      '  <url>',
      `    <loc>${escapeMarkup(`${origin}${localizedPath(l.code, suffix)}`)}</loc>`,
      alternates,
      '  </url>',
    ].join('\n'));
  });
  return `<?xml version="1.0" encoding="UTF-8"?>\n<urlset xmlns="http://www.sitemaps.org/schemas/sitemap/0.9" xmlns:xhtml="http://www.w3.org/1999/xhtml">\n${groups.join('\n')}\n</urlset>\n`;
}

function sameShape(master, target, pathLabel, errors) {
  if (Array.isArray(master)) {
    if (!Array.isArray(target) || target.length !== master.length) {
      errors.push(`${pathLabel}: expected array of length ${master.length}`);
      return;
    }
    master.forEach((item, i) => sameShape(item, target[i], `${pathLabel}[${i}]`, errors));
    return;
  }
  if (master && typeof master === 'object') {
    if (!target || typeof target !== 'object' || Array.isArray(target)) {
      errors.push(`${pathLabel}: expected object`);
      return;
    }
    const mk = Object.keys(master).sort();
    const tk = Object.keys(target).sort();
    if (mk.length !== tk.length || mk.some((k, i) => k !== tk[i])) {
      const missing = mk.filter((k) => !tk.includes(k));
      const extra = tk.filter((k) => !mk.includes(k));
      errors.push(`${pathLabel}: key mismatch (missing: ${missing.join(',') || 'none'}; extra: ${extra.join(',') || 'none'})`);
      return;
    }
    for (const k of mk) sameShape(master[k], target[k], `${pathLabel}.${k}`, errors);
    return;
  }
  if (typeof master === 'string') {
    if (typeof target !== 'string' || !target.trim()) {
      errors.push(`${pathLabel}: empty or non-string translation`);
      return;
    }
    if (target !== target.normalize('NFC')) {
      errors.push(`${pathLabel}: string is not Unicode NFC normalized`);
    }
    if (/\{\{/.test(target) || /__OCTELYO_/.test(target)) {
      errors.push(`${pathLabel}: unresolved placeholder token`);
    }
  }
}

export function validateLocale(localeData, langObj, masterData) {
  const errors = [];
  sameShape(masterData, localeData, langObj.code, errors);
  if (errors.length) {
    throw new Error(`Locale validation failed for ${langObj.code}:\n  - ${errors.slice(0, 20).join('\n  - ')}`);
  }
  return localeData;
}
