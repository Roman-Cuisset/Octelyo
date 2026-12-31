import { escapeMarkup as e } from './localization.mjs';
import { docGroups, docRoute, docSlugs } from './docs-manifest.mjs';

const searchIcon = '<svg class="icon" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.8" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true"><circle cx="11" cy="11" r="7"/><path d="m20 20-3.5-3.5"/></svg>';
const chevIcon = '<svg class="icon" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.8" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true"><path d="m7 10 5 5 5-5"/></svg>';

function renderSidebarNav(doc, lang, activeSlug) {
  return docGroups.map((group) => `<div class="docs-nav-group">
    <h2>${e(doc.groups[group.id])}</h2>
    <ul>${group.pages.map((slug) =>
      `<li><a href="${docRoute(lang, slug)}"${slug === activeSlug ? ' aria-current="page"' : ''}>${e(doc.pages[slug].nav)}</a></li>`,
    ).join('')}</ul>
  </div>`).join('');
}

export function renderSearchModal(doc) {
  return `<div class="search-backdrop" id="octelyo-search-modal" role="dialog" aria-modal="true" aria-label="${e(doc.ui.searchLabel)}" hidden>
    <div class="search-dialog">
      <div class="search-input-row">
        ${searchIcon}
        <input type="search" placeholder="${e(doc.ui.searchPlaceholder)}" aria-label="${e(doc.ui.searchLabel)}" autocomplete="off" spellcheck="false">
        <button type="button" class="search-close" data-search-close>Esc</button>
      </div>
      <ul class="search-results" role="listbox" data-search-results></ul>
      <p class="search-empty" data-search-empty hidden>${e(doc.ui.searchEmpty)}</p>
    </div>
  </div>`;
}

function renderMobileNav(doc, lang, activeSlug) {
  return `<details class="docs-mobile-nav">
    <summary><span>${e(doc.ui.menuLabel)}</span>${chevIcon}</summary>
    <div class="docs-mobile-body">
      <button type="button" class="docs-search-btn" data-search-open><span class="left">${searchIcon}<span>${e(doc.ui.searchPlaceholder)}</span></span><kbd>/</kbd></button>
      <div class="docs-nav-group"><ul><li><a href="${docRoute(lang)}"${!activeSlug ? ' aria-current="page"' : ''}>${e(doc.hubNav)}</a></li></ul></div>
      ${renderSidebarNav(doc, lang, activeSlug)}
    </div>
  </details>`;
}

export function renderDocsHub({ doc, lang, config }) {
  const sidebar = `<aside class="docs-sidebar" aria-label="${e(doc.ui.menuLabel)}">
    <button type="button" class="docs-search-btn" data-search-open><span class="left">${searchIcon}<span>${e(doc.ui.searchPlaceholder)}</span></span><kbd>Ctrl+K</kbd></button>
    <div class="docs-nav-group"><ul><li><a href="${docRoute(lang)}" aria-current="page">${e(doc.hubNav)}</a></li></ul></div>
    ${renderSidebarNav(doc, lang, '')}
  </aside>`;

  const groupCards = docGroups.map((group) => `<section class="docs-section">
    <h2>${e(doc.groups[group.id])}</h2>
    <div class="grid docs-grid">${group.pages.map((slug) => {
      const page = doc.pages[slug];
      return `<a class="card card-link" href="${docRoute(lang, slug)}">
        <h3>${e(page.title)}</h3>
        <p>${e(page.desc)}</p>
        <span class="card-foot">${e(doc.ui.readGuide)} →</span>
      </a>`;
    }).join('')}</div>
  </section>`).join('');

  return `<main id="contenu">
    <section class="page-intro"><div class="wrap">
      <p class="kicker">${e(doc.kicker)} · v${e(config.version)}</p>
      <h1>${e(doc.title)}</h1>
      <p class="lead">${e(doc.lead)}</p>
      <div class="actions actions-start mt-lg">
        <button type="button" class="action action-secondary" data-search-open>${searchIcon}${e(doc.ui.searchPlaceholder)}</button>
        <a class="action action-primary" href="${docRoute(lang, 'getting-started')}">${e(doc.ui.startHere)} →</a>
      </div>
    </div></section>
    <div class="docs-shell docs-shell-hub">
      ${renderMobileNav(doc, lang, '')}
      ${sidebar}
      <div class="docs-hub-content">${groupCards}</div>
    </div>
    ${renderSearchModal(doc)}
  </main>`;
}

export function renderDocPage({ doc, lang, slug, config }) {
  const page = doc.pages[slug];
  const idx = docSlugs.indexOf(slug);
  const prevSlug = idx > 0 ? docSlugs[idx - 1] : null;
  const nextSlug = idx < docSlugs.length - 1 ? docSlugs[idx + 1] : null;
  const group = docGroups.find((g) => g.pages.includes(slug));

  const sidebar = `<aside class="docs-sidebar" aria-label="${e(doc.ui.menuLabel)}">
    <button type="button" class="docs-search-btn" data-search-open><span class="left">${searchIcon}<span>${e(doc.ui.searchPlaceholder)}</span></span><kbd>Ctrl+K</kbd></button>
    <div class="docs-nav-group"><ul><li><a href="${docRoute(lang)}">${e(doc.hubNav)}</a></li></ul></div>
    ${renderSidebarNav(doc, lang, slug)}
  </aside>`;

  const toc = `<aside class="docs-toc" aria-label="${e(doc.ui.onThisPage)}">
    <h2>${e(doc.ui.onThisPage)}</h2>
    <ul>${page.sections.map((s) => `<li><a href="#${e(s.id)}">${e(s.title)}</a></li>`).join('')}</ul>
  </aside>`;

  const sections = page.sections.map((s) => {
    const body = s.items && s.items.length
      ? `<ul>${s.items.map((item) => `<li>${e(item)}</li>`).join('')}</ul>`
      : '';
    const extra = s.code
      ? `<div class="code-block"><pre><code>${e(s.code)}</code></pre></div>`
      : '';
    const faq = s.faq
      ? `<div class="faq-list">${s.faq.map(([q, a]) => `<details><summary>${e(q)}</summary><p>${e(a)}</p></details>`).join('')}</div>`
      : '';
    const contact = s.id === 'contact'
      ? `<div class="text-links"><a href="mailto:${encodeURIComponent(config.contact.email).replaceAll('%40', '@')}">${e(config.contact.email)}</a><a href="${e(config.ecosystem.developerSite)}" rel="noopener noreferrer">${e(config.ecosystem.developerName)}</a></div>`
      : '';
    return `<section class="docs-section" id="${e(s.id)}">
      <h2>${e(s.title)}</h2>
      ${s.p ? `<p>${e(s.p)}</p>` : ''}
      ${body}
      ${extra}
      ${faq}
      ${contact}
    </section>`;
  }).join('');

  const pager = `<nav class="docs-pager" aria-label="${e(doc.ui.pagination)}">
    ${prevSlug ? `<a class="pager-card" href="${docRoute(lang, prevSlug)}"><span>← ${e(doc.ui.previous)}</span><strong>${e(doc.pages[prevSlug].nav)}</strong></a>` : '<div></div>'}
    ${nextSlug ? `<a class="pager-card pager-next" href="${docRoute(lang, nextSlug)}"><span>${e(doc.ui.next)} →</span><strong>${e(doc.pages[nextSlug].nav)}</strong></a>` : ''}
  </nav>`;

  return `<main id="contenu">
    <div class="docs-shell">
      ${renderMobileNav(doc, lang, slug)}
      ${sidebar}
      <article class="docs-article">
        <nav class="docs-breadcrumb" aria-label="Breadcrumb">
          <a href="${docRoute(lang)}">${e(doc.hubNav)}</a>
          <span aria-hidden="true">/</span>
          <span>${e(doc.groups[group.id])}</span>
        </nav>
        <header>
          <h1>${e(page.title)}</h1>
          <p class="lead">${e(page.desc)}</p>
        </header>
        ${sections}
        ${pager}
      </article>
      ${toc}
    </div>
    ${renderSearchModal(doc)}
  </main>`;
}

export function buildSearchIndex(doc, lang) {
  const entries = [];
  for (const group of docGroups) {
    const groupLabel = doc.groups[group.id];
    for (const slug of group.pages) {
      const page = doc.pages[slug];
      entries.push({
        kind: 'page',
        group: groupLabel,
        title: page.title,
        section: '',
        url: docRoute(lang, slug),
        text: page.desc,
      });
      for (const s of page.sections) {
        const parts = [s.p || ''];
        if (s.items) parts.push(...s.items);
        if (s.faq) parts.push(...s.faq.flat());
        if (s.code) parts.push(s.code);
        entries.push({
          kind: 'section',
          group: groupLabel,
          title: page.title,
          section: s.title,
          url: `${docRoute(lang, slug)}#${s.id}`,
          text: parts.filter(Boolean).join(' ').slice(0, 900),
        });
      }
    }
  }
  const safeJson = JSON.stringify(entries).replace(/</g, '\\u003c');
  return `window.octelyoSearchIndex=${safeJson};\n`;
}
