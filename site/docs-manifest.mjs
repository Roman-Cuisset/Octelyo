// Single source of truth for Octelyo documentation routes and grouping.
export const docGroups = Object.freeze([
  { id: 'start', pages: ['getting-started', 'collector-and-stats'] },
  { id: 'features', pages: ['vpn-interfaces', 'budgets-widget'] },
  { id: 'help', pages: ['backup-restore', 'faq-support'] },
]);

export const docSlugs = Object.freeze(docGroups.flatMap((g) => g.pages));
export const docPageFiles = Object.freeze(docSlugs.map((slug) => `docs/${slug}.html`));

export function docRoute(lang, slug = '') {
  return slug ? `/${lang}/docs/${slug}` : `/${lang}/documentation`;
}
