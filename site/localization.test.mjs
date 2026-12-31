import test from 'node:test';
import assert from 'node:assert/strict';
import fs from 'node:fs/promises';
import path from 'node:path';
import { fileURLToPath } from 'node:url';
import { languages, validateLocale } from './localization.mjs';

const siteDir = path.dirname(fileURLToPath(import.meta.url));
const distDir = path.resolve(siteDir, '..', 'site-dist');

test('all 15 Octelyo languages are present and unique', () => {
  assert.equal(languages.length, 15);
  assert.equal(new Set(languages.map((l) => l.code)).size, 15);
  assert.equal(new Set(languages.map((l) => l.htmlLang)).size, 15);
});

test('all 15 locale JSON files match schema, are non-empty, NFC normalized, and have no unresolved tokens', async () => {
  const master = JSON.parse(await fs.readFile(path.join(siteDir, 'locales', 'fr.json'), 'utf8'));
  for (const langObj of languages) {
    const raw = await fs.readFile(path.join(siteDir, 'locales', `${langObj.code}.json`), 'utf8');
    const data = JSON.parse(raw);
    assert.doesNotThrow(() => validateLocale(data, langObj, master), `Locale ${langObj.code} validation`);
  }
});

test('centralized config matches safe pre-release state', async () => {
  const cfg = JSON.parse(await fs.readFile(path.join(siteDir, 'site.config.json'), 'utf8'));
  assert.equal(cfg.license, 'GPL-3.0');
  assert.equal(cfg.engine.license, 'MIT');
  assert.equal(cfg.stablePublished, false);
  assert.equal(cfg.downloadsEnabled, false);
  assert.equal(cfg.githubPublic, false);
});

test('built site-dist has all localized pages, SEO tags, sitemap, robots, headers, and zero fake download URLs', async () => {
  const exists = await fs.stat(path.join(distDir, 'sitemap.xml'));
  assert.ok(exists.isFile());

  const robots = await fs.readFile(path.join(distDir, 'robots.txt'), 'utf8');
  assert.match(robots, /Sitemap:\s+https:\/\/octelyo\.pages\.dev\/sitemap\.xml/);

  const sitemapXml = await fs.readFile(path.join(distDir, 'sitemap.xml'), 'utf8');
  assert.match(sitemapXml, /hreflang="x-default"/);
  for (const langObj of languages) {
    assert.match(sitemapXml, new RegExp(`/${langObj.code}/`));
    const home = await fs.readFile(path.join(distDir, langObj.code, 'index.html'), 'utf8');
    assert.match(home, /<link rel="canonical"/);
    assert.match(home, /application\/ld\+json/);
    assert.doesNotMatch(home, /aggregateRating|ratingValue|reviewCount/i);
    assert.doesNotMatch(home, /__OCTELYO_|\{\{/);

    const dl = await fs.readFile(path.join(distDir, langObj.code, 'download.html'), 'utf8');
    assert.doesNotMatch(dl, /releases\/download\//);
  }
});
