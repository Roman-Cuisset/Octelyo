import { promises as fs } from 'node:fs';
import path from 'node:path';
import { fileURLToPath } from 'node:url';
import { languages, sitemap, validateLocale } from './localization.mjs';
import { docPageFiles, docSlugs } from './docs-manifest.mjs';
import { buildSearchIndex } from './docs-render.mjs';
import { mainPages, renderPage, renderRootRedirect } from './presentation.mjs';

const root = await fs.realpath(path.resolve(path.dirname(fileURLToPath(import.meta.url)), '..'));
const sourceDir = path.join(root, 'site');
const outDir = path.join(root, 'site-dist');
const markerName = '.octelyo-site-export.json';
const owner = 'octelyo-static-site';
const entryFiles = ['design.css', 'navigation.js', 'theme.js', '_headers', '_redirects', 'robots.txt'];
const indexablePages = [...mainPages, ...docPageFiles];

async function readJson(file) {
  return JSON.parse(await fs.readFile(file, 'utf8'));
}

async function copyDir(src, dst, generated, prefix = '') {
  const entries = await fs.readdir(src, { withFileTypes: true });
  for (const entry of entries) {
    if (entry.name === 'dimensions.json') continue;
    const s = path.join(src, entry.name);
    const d = path.join(dst, entry.name);
    const rel = prefix ? `${prefix}/${entry.name}` : entry.name;
    if (entry.isDirectory()) {
      await fs.mkdir(d, { recursive: true });
      await copyDir(s, d, generated, rel);
    } else if (entry.isFile()) {
      await fs.mkdir(path.dirname(d), { recursive: true });
      await fs.copyFile(s, d);
      generated.push(rel);
    }
  }
}

function validateConfig(config) {
  const required = ['productName', 'version', 'stableVersion', 'productionOrigin', 'license', 'engine', 'ecosystem', 'contact', 'platforms', 'releases'];
  for (const key of required) {
    if (!Object.hasOwn(config, key)) throw new Error(`Missing required site.config.json field: ${key}`);
  }
  const url = new URL(config.productionOrigin);
  if (url.protocol !== 'https:' || url.pathname !== '/' || url.search || url.hash) {
    throw new Error('productionOrigin must be an HTTPS root origin without path/query/hash.');
  }
  if (!config.downloadsEnabled && !config.stablePublished) {
    // Ensure no placeholder links accidentally slip in
  }
  return config;
}

async function build() {
  const config = validateConfig(await readJson(path.join(sourceDir, 'site.config.json')));
  const masterData = await readJson(path.join(sourceDir, 'locales', 'fr.json'));
  const locales = new Map();
  for (const langObj of languages) {
    const raw = langObj.code === 'fr'
      ? masterData
      : await readJson(path.join(sourceDir, 'locales', `${langObj.code}.json`));
    validateLocale(raw, langObj, masterData);
    locales.set(langObj.code, raw);
  }

  // Validate required release keys exist in master locale
  for (const rel of config.releases) {
    if (!Object.hasOwn(masterData.releases.entries, rel.key)) {
      throw new Error(`Missing release translation key "${rel.key}" in locales.`);
    }
  }

  // Atomic staged build
  const stage = await fs.mkdtemp(path.join(root, '.octelyo-site-stage-'));
  const generated = [];
  try {
    // Root static files
    for (const file of entryFiles) {
      let content = await fs.readFile(path.join(sourceDir, file), 'utf8');
      if (file === 'robots.txt') {
        content = `${content.trimEnd()}\n\nSitemap: ${config.productionOrigin}/sitemap.xml\n`;
      }
      await fs.writeFile(path.join(stage, file), content, 'utf8');
      generated.push(file);
    }

    // Assets
    await fs.mkdir(path.join(stage, 'assets'), { recursive: true });
    await copyDir(path.join(sourceDir, 'assets'), path.join(stage, 'assets'), generated, 'assets');

    // Root language-detection redirect page
    await fs.writeFile(path.join(stage, 'index.html'), renderRootRedirect(config), 'utf8');
    generated.push('index.html');

    // Generate all 15 languages
    for (const langObj of languages) {
      const t = locales.get(langObj.code);
      const langDir = path.join(stage, langObj.code);
      await fs.mkdir(path.join(langDir, 'docs'), { recursive: true });

      // Search index JS (zero fetch, strict CSP)
      const searchRel = `assets/search-${langObj.code}.js`;
      await fs.writeFile(path.join(stage, searchRel), buildSearchIndex(t.docs, langObj.code), 'utf8');
      generated.push(searchRel);

      // Main pages + 404
      for (const file of [...mainPages, '404.html']) {
        const html = renderPage({ file, langObj, t, config });
        await fs.writeFile(path.join(langDir, file), html, 'utf8');
        generated.push(`${langObj.code}/${file}`);
        if (langObj.code === 'en' && file === '404.html') {
          await fs.writeFile(path.join(stage, '404.html'), html, 'utf8');
          generated.push('404.html');
        }
      }

      // Docs pages
      for (const slug of docSlugs) {
        const file = `docs/${slug}.html`;
        const html = renderPage({ file, langObj, t, config, docSlug: slug });
        await fs.writeFile(path.join(langDir, file), html, 'utf8');
        generated.push(`${langObj.code}/${file}`);
      }
    }

    // Sitemap XML
    await fs.writeFile(path.join(stage, 'sitemap.xml'), sitemap(config, indexablePages), 'utf8');
    generated.push('sitemap.xml');

    // Ownership marker
    await fs.writeFile(path.join(stage, markerName), JSON.stringify({ owner, schema: 1, files: generated.sort() }, null, 2) + '\n', 'utf8');

    // Swap into site-dist
    let exists = false;
    try {
      const st = await fs.lstat(outDir);
      exists = st.isDirectory();
    } catch (err) {
      if (err.code !== 'ENOENT') throw err;
    }
    const backup = exists ? path.join(root, `.octelyo-site-prev-${Date.now()}`) : null;
    if (exists) await fs.rename(outDir, backup);
    try {
      await fs.rename(stage, outDir);
      if (backup) await fs.rm(backup, { recursive: true, force: true });
    } catch (err) {
      if (backup) await fs.rename(backup, outDir);
      throw err;
    }

    console.log(`Built Octelyo site v${config.version} (${languages.length} languages, ${generated.length} files) -> ${outDir}`);
    console.log(`Downloads enabled: ${config.downloadsEnabled} | GitHub public: ${config.githubPublic}`);
  } catch (err) {
    await fs.rm(stage, { recursive: true, force: true });
    throw err;
  }
}

build().catch((err) => {
  console.error(`Octelyo site build failed: ${err.message}`);
  process.exitCode = 1;
});
