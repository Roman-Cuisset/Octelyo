import { escapeMarkup as e, languages, languageLinks, pageMetadata } from './localization.mjs';
import { docGroups, docRoute } from './docs-manifest.mjs';
import { renderDocPage, renderDocsHub } from './docs-render.mjs';

export const mainPages = ['index.html', 'features.html', 'download.html', 'documentation.html', 'privacy.html', 'releases.html', 'about.html'];

const iconPaths = {
  download: '<path d="M12 3v12m-5-5 5 5 5-5M4 16v5h16v-5"/>',
  wave: '<path d="M2 12h4l3-7 5 14 3-7h5"/>',
  chart: '<path d="M3 3v18h18"/><path d="m7 14 4-4 4 3 5-6"/>',
  apps: '<rect x="3" y="3" width="7" height="7" rx="1.5"/><rect x="14" y="3" width="7" height="7" rx="1.5"/><rect x="3" y="14" width="7" height="7" rx="1.5"/><rect x="14" y="14" width="7" height="7" rx="1.5"/>',
  gauge: '<path d="M12 14 16 8"/><path d="M5.6 18.4a9 9 0 1 1 12.8 0"/><path d="M4 19h16"/>',
  widget: '<rect x="3" y="5" width="18" height="14" rx="2"/><path d="M7 13h2l2-4 2 6 2-2h2"/>',
  shield: '<path d="M12 22c5-2.5 8-5.8 8-10V5l-8-3-8 3v7c0 4.2 3 7.5 8 10Z"/><path d="m8 12 3 3 5-6"/>',
  clock: '<circle cx="12" cy="12" r="9"/><path d="M12 7v5l3 2"/>',
  database: '<ellipse cx="12" cy="5" rx="8" ry="3"/><path d="M4 5v6c0 1.66 3.58 3 8 3s8-1.34 8-3V5M4 11v6c0 1.66 3.58 3 8 3s8-1.34 8-3v-6"/>',
  settings: '<circle cx="12" cy="12" r="3"/><path d="M12 2v3m0 14v3M4.9 4.9l2.1 2.1m10 10 2.1 2.1M2 12h3m14 0h3M4.9 19.1 7 17m10-10 2.1-2.1"/>',
  window: '<rect x="3" y="4" width="18" height="14" rx="2"/><path d="M8 21h8m-4-3v3"/>',
  terminal: '<rect x="3" y="4" width="18" height="16" rx="2"/><path d="m7 9 3 3-3 3m6 0h4"/>',
  layers: '<path d="m12 3 9 5-9 5-9-5 9-5Zm-9 9 9 5 9-5M3 16l9 5 9-5"/>',
  globe: '<circle cx="12" cy="12" r="9"/><path d="M3 12h18m-9-9a18 18 0 0 1 0 18m0-18a18 18 0 0 0 0 18"/>',
  book: '<path d="M4 19.5A2.5 2.5 0 0 1 6.5 17H20"/><path d="M6.5 2H20v20H6.5A2.5 2.5 0 0 1 4 19.5v-15A2.5 2.5 0 0 1 6.5 2Z"/>',
  ext: '<path d="M7 17 17 7M9 7h8v8"/>',
  chevron: '<path d="m7 10 5 5 5-5"/>',
  menu: '<path d="M4 6h16M4 12h16M4 18h16"/>',
  lock: '<rect x="4" y="11" width="16" height="10" rx="2"/><path d="M8 11V7a4 4 0 0 1 8 0v4"/>',
  cpu: '<rect x="6" y="6" width="12" height="12" rx="2"/><path d="M9 1v3m6-3v3M9 20v3m6-3v3M1 9h3m-3 6h3M20 9h3m-3 6h3"/>',
  backup: '<path d="M21 15v4a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2v-4"/><path d="m17 8-5-5-5 5m5-5v12"/>',
};

const icon = (name, cls = 'icon') =>
  `<svg class="${cls}" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.75" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true">${iconPaths[name]}</svg>`;

const route = (lang, page = '') => `/${lang}/${page}`;

function themeControl(t) {
  const icons = {
    system: '<rect x="3" y="4" width="18" height="13" rx="2"/><path d="M8 21h8m-4-4v4"/>',
    light: '<circle cx="12" cy="12" r="4"/><path d="M12 2v2m0 16v2M2 12h2m16 0h2M5 5l1.4 1.4m11.2 11.2L19 19M5 19l1.4-1.4m11.2-11.2L19 5"/>',
    dark: '<path d="M20.7 15.8A9 9 0 0 1 8.2 3.3 9 9 0 1 0 20.7 15.8Z"/>',
  };
  const states = Object.entries(icons).map(([mode, graphic]) =>
    `<span data-theme-icon="${mode}" data-label="${e(t.theme[mode])}" aria-hidden="true" hidden><svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.75" stroke-linecap="round" stroke-linejoin="round" focusable="false">${graphic}</svg></span>`,
  ).join('');
  return `<button type="button" class="theme-control" data-theme-control hidden>${states}</button>`;
}

function brand(lang) {
  return `<a class="brand" href="${route(lang)}"><img src="/assets/symbol-minimal.svg" width="28" height="28" alt=""><span>octelyo</span></a>`;
}

function statusChipFor(lang, t, config) {
  const label = config.stablePublished
    ? `v${config.stableVersion} · ${t.status.stable}`
    : `v${config.version} · ${t.status.qualifying}`;
  const dotCls = config.stablePublished ? 'status-dot' : 'status-dot status-dot-indigo';
  const chipCls = config.stablePublished ? 'release-chip' : 'release-chip release-chip-indigo';
  return `<a class="${chipCls}" href="${route(lang, 'releases')}"><span class="${dotCls}"></span>${e(label)}</a>`;
}

function sectionIntro(kicker, title, lead) {
  return `<section class="page-intro"><div class="wrap"><p class="kicker">${e(kicker)}</p><h1>${e(title)}</h1><p class="lead">${e(lead)}</p></div></section>`;
}

function heading(title, link = '', subtitle = '') {
  return `<div class="section-head"><div><h2>${e(title)}</h2>${subtitle ? `<p>${e(subtitle)}</p>` : ''}</div>${link}</div>`;
}

function finalCta(t, lang, config) {
  const btnLabel = config.downloadsEnabled ? t.cta.download : t.cta.viewDownloads;
  return `<section class="wrap section"><div class="cta-panel">
    <div>${statusChipFor(lang, t, config)}<h2>${e(t.home.ctaTitle)}</h2><p>${e(t.home.ctaLead)}</p></div>
    <div class="actions">
      <a class="action action-primary" href="${route(lang, 'download')}">${icon('download')}${e(btnLabel)}</a>
      <a class="action action-secondary" href="${route(lang, 'documentation')}">${icon('book')}${e(t.nav.docs)}</a>
    </div>
  </div></section>`;
}

export function shell({ langObj, file, title, description, body, t, config, is404 = false }) {
  const lang = langObj.code;
  const isDocPage = file.startsWith('docs/');
  const currentSection = isDocPage ? 'documentation' : file.slice(0, -5);
  const navEntries = [
    ['', t.nav.home, 'index'],
    ['features', t.nav.features, 'features'],
    ['download', t.nav.download, 'download'],
    ['documentation', t.nav.docs, 'documentation'],
    ['privacy', t.nav.privacy, 'privacy'],
    ['releases', t.nav.releases, 'releases'],
    ['about', t.nav.about, 'about'],
  ];
  const links = navEntries.map(([slug, label, key]) =>
    `<a href="${route(lang, slug)}"${currentSection === key ? ' aria-current="page"' : ''}>${e(label)}</a>`,
  ).join('');
  const ghNav = config.githubPublic
    ? `<a href="${e(config.githubRepo)}" rel="noopener noreferrer">GitHub${icon('ext', 'ext-icon')}</a>`
    : '';
  const ghMobile = config.githubPublic
    ? `<a href="${e(config.githubRepo)}" rel="noopener noreferrer">GitHub</a>`
    : '';

  const titleText = file === 'index.html' ? `Octelyo — ${title}` : `${title} · Octelyo`;
  const originMeta = is404 ? '' : pageMetadata(config, langObj, file, description);
  const docAttrs = ` data-doc-lang="${e(lang)}" data-copy-label="${e(t.docs.ui.copy)}" data-copied-label="${e(t.docs.ui.copied)}"`;

  const footerDocLinks = docGroups.flatMap((g) => g.pages).slice(0, 5).map((slug) =>
    `<li><a href="${docRoute(lang, slug)}">${e(t.docs.pages[slug].nav)}</a></li>`,
  ).join('');

  return `<!doctype html>
<html lang="${langObj.htmlLang}">
<head>
  <meta charset="utf-8">
  <meta name="viewport" content="width=device-width, initial-scale=1">
  <meta name="color-scheme" content="light dark">
  <title>${e(titleText)}</title>
  <meta name="description" content="${e(description)}">
  ${is404 ? '<meta name="robots" content="noindex">' : ''}
  <meta property="og:type" content="${file === 'index.html' ? 'website' : 'article'}">
  <meta property="og:title" content="${e(titleText)}">
  <meta property="og:description" content="${e(description)}">
  <meta property="og:site_name" content="Octelyo">
  <meta property="og:locale" content="${langObj.ogLocale}">
  <meta name="twitter:card" content="summary_large_image">
  <meta property="og:image:alt" content="${e(t.home.heroCaption)}">
  ${originMeta}
  <link rel="icon" href="/assets/favicon.ico" sizes="any">
  <link rel="icon" href="/assets/symbol-minimal.svg" type="image/svg+xml">
  <link rel="icon" href="/assets/favicon-32.png" type="image/png" sizes="32x32">
  <link rel="apple-touch-icon" href="/assets/apple-touch-icon.png">
  <script src="/theme.js"></script>
  <link rel="stylesheet" href="/design.css">
  <script src="/navigation.js" defer></script>
</head>
<body${docAttrs}>
  <a class="skip-link" href="#contenu">${e(t.a11y.skip)}</a>
  <header class="masthead">
    <div class="wrap masthead-inner">
      ${brand(lang)}
      <nav class="desktop-nav" aria-label="${e(t.a11y.mainNav)}">${links}${ghNav}</nav>
      <div class="head-tools">
        <details class="picker language-picker">
          <summary>${icon('globe')}<span class="sr-only">${e(t.a11y.langNav)} </span><span lang="${langObj.htmlLang}">${e(langObj.shortLabel)}</span>${icon('chevron', 'icon chevron')}</summary>
          <nav aria-label="${e(t.a11y.langNav)}">${languageLinks(lang, file)}</nav>
        </details>
        ${themeControl(t)}
        <details class="picker mobile-menu">
          <summary aria-label="${e(t.a11y.mainNav)}">${icon('menu')}</summary>
          <nav aria-label="${e(t.a11y.mainNav)}">${links}${ghMobile}</nav>
        </details>
      </div>
    </div>
  </header>
  ${body}
  <footer class="footer"><div class="wrap">
    <div class="footer-main">
      <div class="footer-brand">${brand(lang)}<p>${e(t.footer.tagline)}</p></div>
      <div class="footer-col"><h2>Octelyo</h2><ul>${navEntries.map(([slug, label]) => `<li><a href="${route(lang, slug)}">${e(label)}</a></li>`).join('')}</ul></div>
      <div class="footer-col"><h2>${e(t.nav.docs)}</h2><ul><li><a href="${route(lang, 'documentation')}">${e(t.docs.hubNav)}</a></li>${footerDocLinks}</ul></div>
      <div class="footer-col"><h2>${e(t.footer.ecosystem)}</h2><ul>
        <li><a href="${e(config.ecosystem.miccamwatchSite)}" rel="noopener noreferrer">MicCamWatch</a></li>
        <li><a href="${e(config.ecosystem.octetLedgerRepo)}" rel="noopener noreferrer">OctetLedger.Core (MIT)</a></li>
        <li><a href="${e(config.ecosystem.developerSite)}" rel="noopener noreferrer">${e(config.ecosystem.developerName)}</a></li>
        <li><a href="mailto:${encodeURIComponent(config.contact.email).replaceAll('%40', '@')}">${e(t.footer.contact)}</a></li>
      </ul></div>
    </div>
    <div class="footer-bottom">
      <span>© ${e(config.copyright)}</span>
      <div>
        <a href="${e(config.licenseUrl)}" rel="noopener noreferrer">GPL-3.0</a>
        <a href="${e(config.ecosystem.octetLedgerRepo)}" rel="noopener noreferrer">OctetLedger.Core · MIT</a>
        ${config.githubPublic ? `<a href="${e(config.githubRepo)}" rel="noopener noreferrer">GitHub</a>` : `<span>${e(t.status.privateRepo)}</span>`}
        <a href="${route(lang, 'privacy')}">${e(t.nav.privacy)}</a>
      </div>
    </div>
  </div></footer>
</body></html>
`;
}

function renderHome(t, lang, config) {
  const benefitIcons = ['wave', 'apps', 'lock', 'cpu'];
  const featureIcons = ['wave', 'chart', 'apps', 'gauge', 'widget', 'shield'];
  const featureIds = ['dashboard', 'statistics', 'applications', 'budgets', 'widget', 'privacy'];

  const benefitsHtml = t.home.benefits.map(([title, desc], i) =>
    `<article>${icon(benefitIcons[i])}<h3>${e(title)}</h3><p>${e(desc)}</p></article>`,
  ).join('');

  const featuresHtml = t.home.keyFeatures.map(([title, desc], i) =>
    `<article class="card"><span class="icon-box${i % 2 === 1 ? ' icon-box-indigo' : ''}">${icon(featureIcons[i])}</span>
      <h3><a href="${route(lang, 'features')}#${featureIds[i]}">${e(title)}</a></h3><p>${e(desc)}</p></article>`,
  ).join('');

  const galleryItems = [
    { file: 'screen-home-dark.webp', w: 1200, h: 760, idx: 0 },
    { file: 'screen-home-light.webp', w: 1200, h: 760, idx: 1 },
    { file: 'screen-statistics-dark.webp', w: 1200, h: 760, idx: 2 },
    { file: 'screen-applications-dark.webp', w: 1200, h: 863, idx: 3 },
    { file: 'screen-budgets-dark.webp', w: 1200, h: 863, idx: 4 },
    { file: 'widget', idx: 5 },
    { file: 'screen-settings-general-dark.webp', w: 1200, h: 863, idx: 6 },
  ];

  const galleryHtml = galleryItems.slice(0, 6).map((item) => {
    const [label, desc] = t.gallery[item.idx];
    if (item.file === 'widget') {
      return `<figure class="gallery-card">
        <a class="gallery-widget-stage" href="${route(lang, 'features')}#widget">
          <img class="theme-media-dark" src="/assets/screen-widget-graph-dark.webp" alt="${e(desc)}" width="296" height="160" loading="eager" decoding="sync">
          <img class="theme-media-light" src="/assets/screen-widget-graph-light.webp" alt="${e(desc)}" width="296" height="160" loading="eager" decoding="sync">
          <img class="theme-media-dark" src="/assets/screen-widget-compact-dark.webp" alt="${e(desc)}" width="256" height="74" loading="eager" decoding="sync">
          <img class="theme-media-light" src="/assets/screen-widget-compact-light.webp" alt="${e(desc)}" width="256" height="74" loading="eager" decoding="sync">
        </a>
        <figcaption><strong>${e(label)}</strong>${e(desc)}</figcaption></figure>`;
    }
    return `<figure class="gallery-card">
      <a class="gallery-thumb" href="/assets/${item.file}">
        <img src="/assets/${item.file}" alt="${e(desc)}" width="${item.w}" height="${item.h}" loading="eager" decoding="sync">
      </a>
      <figcaption><strong>${e(label)}</strong>${e(desc)}</figcaption></figure>`;
  }).join('');

  const platformCards = [
    { id: 'windows', name: 'Windows', iconName: 'window', badge: config.stablePublished ? t.status.available : t.status.qualifying, badgeCls: config.stablePublished ? 'badge-ok' : 'badge-indigo', meta: t.download.winSummary },
    { id: 'linux', name: 'Linux', iconName: 'terminal', badge: t.status.preparing, badgeCls: 'badge-no', meta: t.download.linuxSummary },
    { id: 'macos', name: 'macOS', iconName: 'layers', badge: t.status.preparing, badgeCls: 'badge-no', meta: t.download.macosSummary },
  ].map((p) => `<article class="card">
    <span class="icon-box${p.id === 'windows' ? '' : ' icon-box-indigo'}">${icon(p.iconName)}</span>
    <h3>${p.name} <span class="badge ${p.badgeCls}">${e(p.badge)}</span></h3>
    <p>${e(p.meta)}</p>
    <a class="card-foot" href="${route(lang, 'download')}#${p.id}">${e(t.nav.download)} →</a>
  </article>`).join('');

  const primaryCta = config.downloadsEnabled ? t.cta.download : t.cta.viewDownloads;

  return `<main id="contenu">
    <section class="hero" aria-labelledby="hero-title"><div class="wrap hero-inner">
      <img class="hero-logo" src="/assets/symbol-premium.svg" width="58" height="58" alt="Octelyo">
      ${statusChipFor(lang, t, config)}
      <h1 id="hero-title">${e(t.home.heroA)} <span class="accent-word">${e(t.home.heroB)}</span></h1>
      <p class="lead">${e(t.home.lead)}</p>
      <div class="actions">
        <a class="action action-primary" href="${route(lang, 'download')}">${icon('download')}${e(primaryCta)}</a>
        <a class="action action-secondary" href="${route(lang, 'features')}">${e(t.cta.exploreFeatures)}</a>
        ${config.githubPublic ? `<a class="action action-secondary" href="${e(config.githubRepo)}" rel="noopener noreferrer">${e(t.cta.viewSource)}${icon('ext')}</a>` : ''}
      </div>
      <div class="hero-meta">
        <span>${e(t.home.metaPlatforms)}</span>
        <span aria-hidden="true">·</span>
        <span>${e(t.home.metaLicense)}</span>
        <span aria-hidden="true">·</span>
        <a href="${route(lang, 'releases')}">${e(t.nav.releases)} (v${e(config.version)})</a>
      </div>
      <figure class="hero-showcase">
        <div class="app-frame">
          <img class="theme-media-light" src="/assets/screen-home-light.webp" alt="${e(t.gallery[1][1])}" width="1200" height="760" fetchpriority="high">
          <img class="theme-media-dark" src="/assets/screen-home-dark.webp" alt="${e(t.gallery[0][1])}" width="1200" height="760" fetchpriority="high">
        </div>
        <figcaption>${e(t.home.heroCaption)}</figcaption>
      </figure>
    </div></section>

    <section class="wrap section">${heading(t.home.whyTitle)}<div class="value-strip">${benefitsHtml}</div></section>

    <section class="section band"><div class="wrap">
      ${heading(t.nav.features, `<a href="${route(lang, 'features')}">${e(t.cta.exploreFeatures)} →</a>`)}
      <div class="grid cols-3">${featuresHtml}</div>
    </div></section>

    <section class="wrap section">${heading(t.home.galleryTitle, `<a href="${route(lang, 'features')}">${e(t.cta.seeAll)} →</a>`)}<div class="grid cols-3">${galleryHtml}</div></section>

    <section class="section band"><div class="wrap">
      ${heading(t.home.platformsTitle, `<a href="${route(lang, 'download')}">${e(t.nav.download)} →</a>`)}
      <div class="grid cols-3">${platformCards}</div>
    </div></section>

    <section class="wrap section">
      <div class="privacy-band">
        <div>
          <h2>${e(t.home.privacyTitle)}</h2>
          <p class="mt-md measure-56">${e(t.home.privacyText)}</p>
          <div class="text-links">
            <a href="${route(lang, 'privacy')}">${e(t.nav.privacy)} →</a>
            <a href="${route(lang, 'about')}">${e(t.nav.about)} →</a>
          </div>
        </div>
        <div class="privacy-facts">
          <div class="privacy-fact">${icon('shield')}<div><strong>GPL-3.0 · ${e(t.home.factOpen)}</strong><span>${e(t.home.factNoTelemetry)}</span></div></div>
          <div class="privacy-fact indigo">${icon('database')}<div><strong>OctetLedger.Core v${e(config.engine.version)} · MIT</strong><span>${e(t.home.factEngine)}</span></div></div>
        </div>
      </div>
    </section>

    ${finalCta(t, lang, config)}
  </main>`;
}

function renderFeatures(t, lang, config) {
  const sections = [
    { id: 'dashboard', idx: 0, media: 'dual', light: 'screen-home-light.webp', dark: 'screen-home-dark.webp', w: 1200, h: 760, iconName: 'wave' },
    { id: 'statistics', idx: 1, media: 'single', file: 'screen-statistics-dark.webp', w: 1200, h: 760, iconName: 'chart' },
    { id: 'applications', idx: 2, media: 'single', file: 'screen-applications-dark.webp', w: 1200, h: 863, iconName: 'apps' },
    { id: 'budgets', idx: 3, media: 'dual', light: 'screen-budgets-light.webp', dark: 'screen-budgets-dark.webp', w: 1200, h: 863, iconName: 'gauge' },
    { id: 'widget', idx: 4, media: 'widget', iconName: 'widget' },
    { id: 'settings', idx: 5, media: 'single', file: 'screen-settings-appearance-dark.webp', w: 1200, h: 760, iconName: 'settings' },
    { id: 'privacy', idx: 6, media: 'single', file: 'screen-settings-about-dark.webp', w: 1200, h: 863, iconName: 'shield' },
  ];

  const rowsHtml = sections.map((s, i) => {
    const item = t.features.items[s.idx];
    let mediaHtml;
    if (s.media === 'dual') {
      mediaHtml = `<div class="app-frame">
        <img class="theme-media-light" src="/assets/${s.light}" alt="${e(item.title)}" width="${s.w}" height="${s.h}" loading="lazy">
        <img class="theme-media-dark" src="/assets/${s.dark}" alt="${e(item.title)}" width="${s.w}" height="${s.h}" loading="lazy">
      </div>`;
    } else if (s.media === 'widget') {
      mediaHtml = `<div class="widget-showcase-box">
        <img class="theme-media-dark" src="/assets/screen-widget-graph-dark.webp" alt="${e(item.title)}" width="296" height="160" loading="lazy">
        <img class="theme-media-light" src="/assets/screen-widget-graph-light.webp" alt="${e(item.title)}" width="296" height="160" loading="lazy">
        <img class="theme-media-dark" src="/assets/screen-widget-compact-dark.webp" alt="${e(item.title)}" width="256" height="74" loading="lazy">
        <img class="theme-media-light" src="/assets/screen-widget-compact-light.webp" alt="${e(item.title)}" width="256" height="74" loading="lazy">
      </div>`;
    } else {
      mediaHtml = `<div class="app-frame"><img src="/assets/${s.file}" alt="${e(item.title)}" width="${s.w}" height="${s.h}" loading="lazy"></div>`;
    }
    return `<article class="showcase-row${i % 2 === 1 ? ' reverse' : ''}" id="${s.id}">
      <div class="showcase-copy">
        <span class="icon-box${i % 2 === 1 ? ' icon-box-indigo' : ''}">${icon(s.iconName)}</span>
        <h2>${e(item.title)}</h2>
        <p>${e(item.desc)}</p>
        <ul>${item.bullets.map((b) => `<li>${e(b)}</li>`).join('')}</ul>
      </div>
      <div class="showcase-media">${mediaHtml}</div>
    </article>`;
  }).join('');

  const extraCards = t.features.highlights.map(([title, desc], i) =>
    `<article class="card"><span class="icon-box${i % 2 === 1 ? ' icon-box-indigo' : ''}">${icon(['clock', 'layers', 'backup', 'globe', 'cpu', 'lock'][i % 6])}</span><h3>${e(title)}</h3><p>${e(desc)}</p></article>`,
  ).join('');

  return `<main id="contenu">
    ${sectionIntro('Octelyo', t.nav.features, t.features.lead)}
    <section class="wrap section"><div class="showcase-list">${rowsHtml}</div></section>
    <section class="section band"><div class="wrap">
      ${heading(t.features.highlightsTitle)}
      <div class="grid cols-3">${extraCards}</div>
    </div></section>
    ${finalCta(t, lang, config)}
  </main>`;
}

function renderDownload(t, lang, config) {
  const fmt = new Intl.NumberFormat(lang, { maximumFractionDigits: 1 });
  const noticeHtml = config.downloadsEnabled
    ? ''
    : `<aside class="callout callout-warn">
        <strong>${e(t.download.qualifyingTitle)}</strong>
        <p>${e(t.download.qualifyingText)}</p>
      </aside>`;

  const renderPkgAction = (pkg, platformStatus) => {
    if (config.downloadsEnabled && platformStatus === 'available' && pkg.filename && pkg.sha256) {
      const name = pkg.filename.replaceAll('{version}', config.stableVersion);
      const url = `${config.downloadBaseUrl}/v${config.stableVersion}/${name}`;
      return `<a class="action ${pkg.recommended ? 'action-primary' : 'action-secondary'} action-sm" href="${e(url)}">${icon('download')}${e(t.nav.download)}</a>`;
    }
    const label = platformStatus === 'planned' ? t.status.preparing : t.status.comingSoon;
    return `<span class="action action-disabled action-sm" aria-disabled="true">${e(label)}</span>`;
  };

  const renderPlatformCard = (id, name, iconName, pCfg, setupText, badgeLabel, badgeCls) => {
    const items = pCfg.packages.map((pkg) => {
      const sizeStr = pkg.sizeBytes ? `${fmt.format(pkg.sizeBytes / 1e6)} MB` : t.download.sizePending;
      const formatLabel = pkg.format === 'TBD' ? t.download.formatTbd : pkg.format;
      const checksumBlock = pkg.sha256
        ? `<details class="checksum"><summary>SHA-256</summary><code>${e(pkg.sha256)}</code></details>`
        : '';
      return `<li>
        <div class="asset-row">
          <div>
            <strong>${e(pkg.arch)} · ${e(formatLabel)}</strong>
            <span class="asset-meta tabular">${e(sizeStr)}${pkg.recommended && config.downloadsEnabled ? ` · ${e(t.download.recommended)}` : ''}</span>
          </div>
          ${renderPkgAction(pkg, config.downloadsEnabled && pCfg.status === 'qualifying' ? 'available' : pCfg.status)}
        </div>
        ${checksumBlock}
      </li>`;
    }).join('');
    return `<section class="download-card" id="${id}">
      <div class="platform-heading">
        <div class="platform-title">
          <span class="icon-box${id === 'windows' ? '' : ' icon-box-indigo'}">${icon(iconName)}</span>
          <div><h2>${name}</h2><p class="tabular">${e(id === 'windows' ? `v${config.stablePublished ? config.stableVersion : config.version} · ${pCfg.osRequirement}` : pCfg.osRequirement)}</p></div>
        </div>
        <span class="badge ${badgeCls}">${e(badgeLabel)}</span>
      </div>
      <p class="text-body-sm">${e(setupText)}</p>
      <ul class="asset-list">${items}</ul>
      <div class="text-links"><a href="${docRoute(lang, 'getting-started')}">${e(t.download.installGuide)} →</a></div>
    </section>`;
  };

  return `<main id="contenu">
    ${sectionIntro(`v${config.stablePublished ? config.stableVersion : config.version} · ${config.stablePublished ? t.status.stable : t.status.qualifying}`, t.nav.download, t.download.lead)}
    <div class="wrap section download-layout">
      ${noticeHtml}
      <nav class="jump-links" aria-label="${e(t.home.platformsTitle)}">
        <a href="#windows">Windows</a>
        <a href="#linux">Linux</a>
        <a href="#macos">macOS</a>
        <a href="#integrity">${e(t.download.integrityTitle)}</a>
      </nav>
      ${renderPlatformCard('windows', 'Windows', 'window', config.platforms.windows, t.download.winSetup, config.stablePublished ? t.status.available : t.status.qualifying, config.stablePublished ? 'badge-ok' : 'badge-indigo')}
      ${renderPlatformCard('linux', 'Linux', 'terminal', config.platforms.linux, t.download.linuxSetup, t.status.preparing, 'badge-no')}
      ${renderPlatformCard('macos', 'macOS', 'layers', config.platforms.macos, t.download.macosSetup, t.status.preparing, 'badge-no')}
      <section class="info-panel warning" id="integrity">
        <h2>${icon('shield')} ${e(t.download.integrityTitle)}</h2>
        <p>${e(t.download.integrityText)}</p>
        <p>${e(t.download.smartscreenText)}</p>
      </section>
    </div>
  </main>`;
}

function renderPrivacy(t, lang, config) {
  const sectionsHtml = t.privacy.sections.map((s) => `<section class="article-section">
    <h2>${e(s.title)}</h2>
    ${s.p ? `<p>${e(s.p)}</p>` : ''}
    ${s.items ? `<ul>${s.items.map((item) => `<li>${e(item)}</li>`).join('')}</ul>` : ''}
  </section>`).join('');

  return `<main id="contenu">
    ${sectionIntro(t.privacy.kicker, t.nav.privacy, t.privacy.lead)}
    <div class="article-wrap">
      <p class="text-muted-sm">${e(t.privacy.updated)}: ${e(config.privacyLastUpdated)}</p>
      ${sectionsHtml}
      <section class="article-section">
        <h2>${e(t.privacy.pathsTitle)}</h2>
        <div class="path-list">
          <div class="path-item"><strong>Windows</strong><code>%LOCALAPPDATA%\\Octelyo</code></div>
          <div class="path-item"><strong>Linux</strong><code>$XDG_DATA_HOME/Octelyo</code></div>
          <div class="path-item"><strong>macOS</strong><code>~/Library/Application Support/Octelyo</code></div>
        </div>
      </section>
      <div class="text-links mt-lg">
        <a href="mailto:${encodeURIComponent(config.contact.email).replaceAll('%40', '@')}">${e(config.contact.email)}</a>
        <a href="${route(lang, 'documentation')}">${e(t.nav.docs)} →</a>
      </div>
    </div>
  </main>`;
}

function renderReleases(t, lang, config) {
  const dateFmt = new Intl.DateTimeFormat(lang, { dateStyle: 'long', timeZone: 'UTC' });
  const entries = config.releases.map((rel, i) => {
    const info = t.releases.entries[rel.key];
    const badgeCls = rel.channel === 'stable' ? 'badge-ok' : rel.channel === 'rc' ? 'badge-indigo' : 'badge-no';
    const badgeLabel = rel.channel === 'stable' ? t.status.stable : rel.channel === 'rc' ? t.status.rc : rel.channel === 'beta' ? 'Beta' : 'Alpha';
    return `<article class="release-entry">
      <div class="release-date">
        <time datetime="${e(rel.date)}">${e(dateFmt.format(new Date(rel.date)))}</time>
        <span class="${i === 0 ? 'badge ' + badgeCls : 'past-version'}">v${e(rel.version)}${i === 0 ? ` · ${e(badgeLabel)}` : ''}</span>
      </div>
      <div>
        <h2>${e(info[0])}</h2>
        <p>${e(info[1])}</p>
      </div>
    </article>`;
  }).join('');

  return `<main id="contenu">
    ${sectionIntro('Octelyo', t.nav.releases, t.releases.lead)}
    <div class="wrap section news-list">${entries}</div>
  </main>`;
}

function renderAbout(t, lang, config) {
  const ecoCards = [
    { name: 'MicCamWatch', desc: t.about.ecoMcw, url: config.ecosystem.miccamwatchSite, iconName: 'shield' },
    { name: 'OctetLedger.Core', desc: t.about.ecoEngine, url: config.ecosystem.octetLedgerRepo, iconName: 'database' },
    { name: config.ecosystem.developerName, desc: t.about.ecoDev, url: config.ecosystem.developerSite, iconName: 'globe' },
  ].map((item) => `<a class="card card-link" href="${e(item.url)}" rel="noopener noreferrer">
    <span class="icon-box">${icon(item.iconName)}</span>
    <h3>${e(item.name)}</h3>
    <p>${e(item.desc)}</p>
    <span class="card-foot">${e(t.about.visit)} →</span>
  </a>`).join('');

  return `<main id="contenu">
    ${sectionIntro('Octelyo', t.nav.about, t.about.lead)}
    <div class="wrap section">
      <div class="privacy-band">
        <div>
          <h2>${e(t.about.philosophyTitle)}</h2>
          <p class="mt-md measure-56">${e(t.about.philosophyText)}</p>
          <p class="mt-md measure-56">${e(t.about.engineText)}</p>
          <div class="text-links">
            <a href="${e(config.licenseUrl)}" rel="noopener noreferrer">GPL-3.0</a>
            <a href="${e(config.ecosystem.octetLedgerRepo)}" rel="noopener noreferrer">OctetLedger.Core (MIT)</a>
            ${config.githubPublic ? `<a href="${e(config.githubRepo)}" rel="noopener noreferrer">GitHub</a>` : ''}
          </div>
        </div>
        <div class="app-frame">
          <img src="/assets/screen-settings-about-dark.webp" alt="Octelyo About" width="1200" height="863" loading="lazy">
        </div>
      </div>

      <section class="mt-xl">
        ${heading(t.about.ecosystemTitle)}
        <div class="grid cols-3">${ecoCards}</div>
      </section>

      <section class="info-panel mt-xl">
        <h2>${e(t.about.contactTitle)}</h2>
        <p>${e(t.about.contactText)}</p>
        <div class="text-links">
          <a href="mailto:${encodeURIComponent(config.contact.email).replaceAll('%40', '@')}">${e(config.contact.email)}</a>
          <a href="${route(lang, 'privacy')}">${e(t.nav.privacy)} →</a>
        </div>
      </section>
    </div>
  </main>`;
}

export function renderPage({ file, langObj, t, config, docSlug }) {
  const lang = langObj.code;
  if (file === '404.html') {
    const body = `<main id="contenu" class="center-stage wrap"><div class="center-card">
      <img src="/assets/symbol-premium.svg" width="52" height="52" alt="Octelyo">
      <h1>404</h1>
      <h2>${e(t.notFound.title)}</h2>
      <p>${e(t.notFound.lead)}</p>
      <a class="action action-primary" href="${route(lang)}">${e(t.notFound.backHome)}</a>
    </div></main>`;
    return shell({ langObj, file, title: t.notFound.title, description: t.notFound.lead, body, t, config, is404: true });
  }
  if (file === 'documentation.html') {
    return shell({
      langObj, file, title: t.docs.title, description: t.docs.lead,
      body: renderDocsHub({ doc: t.docs, lang, config }), t, config,
    });
  }
  if (docSlug) {
    const page = t.docs.pages[docSlug];
    return shell({
      langObj, file, title: page.title, description: page.desc,
      body: renderDocPage({ doc: t.docs, lang, slug: docSlug, config }), t, config,
    });
  }
  const builders = {
    'index.html': () => [t.home.metaTitle, t.home.lead, renderHome(t, lang, config)],
    'features.html': () => [t.nav.features, t.features.lead, renderFeatures(t, lang, config)],
    'download.html': () => [t.nav.download, t.download.lead, renderDownload(t, lang, config)],
    'privacy.html': () => [t.nav.privacy, t.privacy.lead, renderPrivacy(t, lang, config)],
    'releases.html': () => [t.nav.releases, t.releases.lead, renderReleases(t, lang, config)],
    'about.html': () => [t.nav.about, t.about.lead, renderAbout(t, lang, config)],
  };
  const [title, description, body] = builders[file]();
  return shell({ langObj, file, title, description, body, t, config });
}

export function renderRootRedirect(config) {
  const links = languages.map((l) =>
    `<a href="/${l.code}/" lang="${l.htmlLang}" hreflang="${l.htmlLang}" data-language="${l.code}">${e(l.name)}</a>`,
  ).join('');
  return `<!doctype html>
<html lang="en">
<head>
  <meta charset="utf-8">
  <meta name="viewport" content="width=device-width, initial-scale=1">
  <meta name="color-scheme" content="light dark">
  <title>Octelyo — Local network consumption monitor</title>
  <meta name="description" content="Free, open-source, 100% local network usage monitor. Zero telemetry, zero cloud, GPL-3.0.">
  <link rel="canonical" href="${e(config.productionOrigin)}/en/">
  ${languages.map((l) => `<link rel="alternate" hreflang="${l.htmlLang}" href="${e(config.productionOrigin)}/${l.code}/">`).join('\n  ')}
  <link rel="alternate" hreflang="x-default" href="${e(config.productionOrigin)}/en/">
  <link rel="icon" href="/assets/favicon.ico" sizes="any">
  <link rel="icon" href="/assets/symbol-minimal.svg" type="image/svg+xml">
  <script src="/theme.js"></script>
  <link rel="stylesheet" href="/design.css">
  <script src="/navigation.js"></script>
</head>
<body>
  <main class="center-stage wrap"><div class="center-card">
    <img src="/assets/symbol-premium.svg" width="58" height="58" alt="Octelyo">
    <h1>octelyo</h1>
    <p>Choose your language to continue.</p>
    <div class="lang-grid-root">${links}</div>
  </div></main>
</body>
</html>
`;
}
