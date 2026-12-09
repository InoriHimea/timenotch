// SPDX-License-Identifier: AGPL-3.0-or-later
// SPDX-FileCopyrightText: Copyright (C) 2026 InoriHimea and contributors

import test from "node:test";
import assert from "node:assert/strict";
import fs from "node:fs";
import os from "node:os";
import path from "node:path";
import { validateRegistryRoot, formatMarkdownSummary } from "./validate-registry.mjs";

function makeTempRegistry(files) {
  const dir = fs.mkdtempSync(path.join(os.tmpdir(), "tn-reg-test-"));
  for (const [rel, content] of Object.entries(files)) {
    const abs = path.join(dir, rel);
    fs.mkdirSync(path.dirname(abs), { recursive: true });
    fs.writeFileSync(abs, typeof content === "string" ? content : JSON.stringify(content, null, 2));
  }
  return dir;
}

const VALID_META = {
  title: "Sample Anime",
  namespace: "tmdb",
  primary_id: "12345",
  ids: { tmdb: "12345", bangumi: "99999" }
};

function makeValidPack(overrides = {}) {
  return {
    schema_version: 1,
    namespace: "tmdb",
    primary_id: "12345",
    season: 1,
    episodes: [
      {
        episode: 1,
        variants: [
          {
            duration_ms: 1440000,
            segments: [
              {
                kind: "intro",
                start_sec: 60.0,
                end_sec: 150.0,
                origin: "ManualUser",
                provider: "manual.workbench",
                confidence: 1.0,
                verified: true
              },
              {
                kind: "credits",
                start_sec: 1350.0,
                end_sec: 1440.0,
                origin: "LocalAnalysis",
                provider: "analyzer.chromaprint",
                confidence: 0.93,
                verified: false
              }
            ]
          }
        ]
      }
    ],
    ...overrides
  };
}

test("valid registry pack passes with accurate trust stats", () => {
  const dir = makeTempRegistry({
    "data/series/tmdb/12/12345/meta.json": VALID_META,
    "data/series/tmdb/12/12345/s01.json": makeValidPack()
  });
  try {
    const res = validateRegistryRoot(dir);
    assert.equal(res.ok, true, res.errors.join("\n"));
    assert.equal(res.stats.seriesCount, 1);
    assert.equal(res.stats.seasonPackCount, 1);
    assert.equal(res.stats.totalSegments, 2);
    assert.equal(res.stats.verifiedSegments, 1);
    assert.equal(res.stats.automatedSegments, 1);
    assert.match(formatMarkdownSummary(res), /PASSED/);
  } finally {
    fs.rmSync(dir, { recursive: true, force: true });
  }
});

test("rejects out-of-bounds segment, misplaced intro, and heavy cross-kind overlap", () => {
  const badPack = makeValidPack({
    episodes: [
      {
        episode: 1,
        variants: [
          {
            duration_ms: 1440000,
            segments: [
              {
                kind: "intro",
                start_sec: 900.0,
                end_sec: 990.0,
                origin: "LocalAnalysis",
                provider: "analyzer.chromaprint",
                confidence: 0.9,
                verified: false
              },
              {
                kind: "credits",
                start_sec: 1350.0,
                end_sec: 1500.0,
                origin: "LocalAnalysis",
                provider: "analyzer.chromaprint",
                confidence: 0.9,
                verified: false
              },
              {
                kind: "commercial",
                start_sec: 905.0,
                end_sec: 985.0,
                origin: "ExternalSeed",
                provider: "seed.edl",
                confidence: 0.8,
                verified: false
              }
            ]
          }
        ]
      }
    ]
  });

  const dir = makeTempRegistry({
    "data/series/tmdb/12/12345/meta.json": VALID_META,
    "data/series/tmdb/12/12345/s01.json": badPack
  });
  try {
    const res = validateRegistryRoot(dir);
    assert.equal(res.ok, false);
    assert.ok(res.errors.some((e) => e.includes("second half")));
    assert.ok(res.errors.some((e) => e.includes("exceeds variant duration")));
    assert.ok(res.errors.some((e) => e.includes("heavy cross-kind overlap")));
  } finally {
    fs.rmSync(dir, { recursive: true, force: true });
  }
});

test("rejects colliding duration_ms variant buckets within ±1500ms", () => {
  const collidingPack = makeValidPack({
    episodes: [
      {
        episode: 1,
        variants: [
          { duration_ms: 1440000, segments: [] },
          { duration_ms: 1440800, segments: [] }
        ]
      }
    ]
  });

  const dir = makeTempRegistry({
    "data/series/tmdb/12/12345/meta.json": VALID_META,
    "data/series/tmdb/12/12345/s01.json": collidingPack
  });
  try {
    const res = validateRegistryRoot(dir);
    assert.equal(res.ok, false);
    assert.ok(res.errors.some((e) => e.includes("collides with existing variant")));
  } finally {
    fs.rmSync(dir, { recursive: true, force: true });
  }
});

test("rejects leaked local paths, extra schema fields, and missing duration_ms", () => {
  const leakedMeta = { ...VALID_META, note: "/mnt/user/media/anime/secret.mkv" };
  const extraFieldPack = makeValidPack({ unexpected_key: true });
  extraFieldPack.episodes[0].variants[0].duration_ms = 0;

  const dir = makeTempRegistry({
    "data/series/tmdb/12/12345/meta.json": leakedMeta,
    "data/series/tmdb/12/12345/s01.json": extraFieldPack
  });
  try {
    const res = validateRegistryRoot(dir);
    assert.equal(res.ok, false);
    assert.ok(res.errors.some((e) => e.includes("local path or secret")));
    assert.ok(res.errors.some((e) => e.includes("unexpected root properties")));
    assert.ok(res.errors.some((e) => e.includes("positive integer")));
  } finally {
    fs.rmSync(dir, { recursive: true, force: true });
  }
});
