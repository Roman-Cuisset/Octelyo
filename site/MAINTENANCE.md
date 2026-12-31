# Octelyo Website — Maintenance & Deployment Guide

The official Octelyo website lives under `site/` and compiles to `site-dist/` using pure Node.js (zero npm dependencies, strict CSP with `connect-src 'none'`).

## Local Commands

```sh
node site/build.mjs
node --test site/localization.test.mjs
node site/preview.mjs
```

Preview opens at `http://127.0.0.1:8788/fr/` (root `/` detects the browser language with English fallback).

## Centralized Configuration (`site/site.config.json`)

Everything needed to update or publish the site is centralized in a single file — no manual edits across the 15 translation catalogs are required:

- `version` / `stableVersion` — current RC/beta version and upcoming stable version.
- `stablePublished` — switch to `true` once Octelyo 1.0.0 is officially published.
- `downloadsEnabled` — switch to `true` once release packages exist with real `sizeBytes` and `sha256` digests in `platforms.windows.packages`.
- `githubPublic` — switch to `true` once `Roman-Cuisset/Octelyo` is made public (automatically activates GitHub navigation, hero CTA, and footer links in all 15 languages).
- `releases[]` — chronological release entries rendered on `/{lang}/releases`.
- `contact.email` & `ecosystem` — developer site, MicCamWatch, and OctetLedger links.

## Publishing Octelyo 1.0.0

1. Fill `publishedDate`, `platforms.windows.packages[].sizeBytes`, and `platforms.windows.packages[].sha256` from the signed release `SHA256SUMS`.
2. Add the `1.0.0` release entry at the top of `releases[]` and add its localized title/summary in all 15 `site/locales/*.json` files.
3. Flip `stablePublished: true`, `downloadsEnabled: true`, and `githubPublic: true` (when public).
4. Run `node site/build.mjs && node --test site/localization.test.mjs`.

## Cloudflare Pages Deployment

- **Framework preset**: None (static)
- **Build command**: `node site/build.mjs`
- **Build output directory**: `site-dist`
- **Headers & Redirects**: automatically served from `site-dist/_headers` and `site-dist/_redirects`.
- **No paid services, analytics, cookies, or trackers** are used.
