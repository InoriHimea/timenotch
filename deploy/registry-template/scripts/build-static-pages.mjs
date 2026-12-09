#!/usr/bin/env node
// SPDX-License-Identifier: AGPL-3.0-or-later
// Compiles sharded data/series/{ns}/{bucket}/{id}/{meta.json,sXX.json} into _site/v1/...
// with static cross-platform lookup pointers (/v1/lookup/{tmdb,tvdb,imdb,mal,anilist,anidb,bangumi}/{id}.json)
// and _site/v1/catalog.json for zero-cost GitHub Pages / Cloudflare Pages hosting.

import fs from "node:fs";
import path from "node:path";

const rootDir = process.cwd();
const dataDir = path.join(rootDir, "data", "series");
const siteOut = path.join(rootDir, "_site");
const siteTemplate = path.join(rootDir, "site", "index.html");

fs.rmSync(siteOut, { recursive: true, force: true });
fs.mkdirSync(path.join(siteOut, "v1"), { recursive: true });

const catalog = [];

if (fs.existsSync(dataDir)) {
  for (const ns of fs.readdirSync(dataDir)) {
    const nsDir = path.join(dataDir, ns);
    if (!fs.statSync(nsDir).isDirectory()) continue;

    for (const bucket of fs.readdirSync(nsDir)) {
      const bucketDir = path.join(nsDir, bucket);
      if (!fs.statSync(bucketDir).isDirectory()) continue;

      for (const id of fs.readdirSync(bucketDir)) {
        const seriesDir = path.join(bucketDir, id);
        const metaPath = path.join(seriesDir, "meta.json");
        if (!fs.existsSync(metaPath)) continue;

        const meta = JSON.parse(fs.readFileSync(metaPath, "utf8"));
        const targetSeriesRel = `v1/series/${ns}/${id}`;
        const targetSeriesAbs = path.join(siteOut, targetSeriesRel);
        fs.mkdirSync(targetSeriesAbs, { recursive: true });
        fs.copyFileSync(metaPath, path.join(targetSeriesAbs, "meta.json"));

        const seasons = [];
        let segmentTotal = 0;
        let verifiedTotal = 0;

        for (const file of fs.readdirSync(seriesDir)) {
          if (!/^s\d+\.json$/i.test(file)) continue;
          const packPath = path.join(seriesDir, file);
          const pack = JSON.parse(fs.readFileSync(packPath, "utf8"));
          fs.copyFileSync(packPath, path.join(targetSeriesAbs, file));
          seasons.push(pack.season);
          for (const ep of pack.episodes ?? []) {
            for (const v of ep.variants ?? []) {
              for (const seg of v.segments ?? []) {
                segmentTotal++;
                if (seg.verified || seg.origin === "ManualUser") {
                  verifiedTotal++;
                }
              }
            }
          }
        }

        const ids = meta.ids ?? {};
        for (const [provider, extId] of Object.entries(ids)) {
          if (!extId) continue;
          const ptrDir = path.join(siteOut, "v1", "lookup", provider.toLowerCase());
          fs.mkdirSync(ptrDir, { recursive: true });
          fs.writeFileSync(
            path.join(ptrDir, `${extId}.json`),
            JSON.stringify({
              namespace: ns,
              primary_id: id,
              series_base: targetSeriesRel,
              seasons: seasons.sort((a, b) => a - b)
            }, null, 2) + "\n"
          );
        }

        catalog.push({
          title: meta.title,
          original_title: meta.original_title ?? null,
          year: meta.year ?? null,
          namespace: ns,
          primary_id: id,
          ids,
          seasons: seasons.sort((a, b) => a - b),
          segment_count: segmentTotal,
          verified_segment_count: verifiedTotal,
          trust_tier:
            segmentTotal > 0 && verifiedTotal === segmentTotal
              ? "verified"
              : verifiedTotal > 0
                ? "mixed"
                : "automated",
          series_base: targetSeriesRel
        });
      }
    }
  }
}

catalog.sort((a, b) => a.title.localeCompare(b.title, "zh-CN"));
fs.writeFileSync(
  path.join(siteOut, "v1", "catalog.json"),
  JSON.stringify({ generated_at: new Date().toISOString(), count: catalog.length, series: catalog }, null, 2) + "\n"
);

if (fs.existsSync(siteTemplate)) {
  fs.copyFileSync(siteTemplate, path.join(siteOut, "index.html"));
}
const schemaDir = path.join(rootDir, "schema");
if (fs.existsSync(schemaDir)) {
  fs.cpSync(schemaDir, path.join(siteOut, "schema"), { recursive: true });
}
fs.writeFileSync(path.join(siteOut, ".nojekyll"), "");
console.log(`Built static TimeNotch registry: ${catalog.length} series.`);
