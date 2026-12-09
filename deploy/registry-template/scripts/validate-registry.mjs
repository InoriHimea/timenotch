#!/usr/bin/env node
// SPDX-License-Identifier: AGPL-3.0-or-later
// SPDX-FileCopyrightText: Copyright (C) 2026 InoriHimea and contributors
//
// Validates TimeNotch Central Registry data packs on Pull Requests and before Pages publish:
//   1. Directory layout & strict v1.season-pack.schema.json conformance
//   2. Privacy / secret leak checks (no local paths, SMB/NFS URLs, or tokens)
//   3. Physical & domain guardrails (bounds, position, max span, cross-kind overlaps)
//   4. Duration-variant bucket collision detection (±1500 ms within the same episode)
//   5. Trust summary reporting (verified / high-confidence / single-source)

import fs from "node:fs";
import path from "node:path";
import { fileURLToPath } from "node:url";

const VALID_NAMESPACES = new Set(["tmdb", "bangumi", "tvdb"]);
const VALID_KINDS = new Set(["intro", "credits", "recap", "preview", "commercial"]);
const VALID_ORIGINS = new Set([
  "ManualUser",
  "CentralRegistry",
  "ExternalSeed",
  "LocalAnalysis",
  "ThirdPartyPlatform"
]);

const DURATION_BUCKET_TOLERANCE_MS = 1500;
const LEAK_PATTERNS = [
  /(?:^|[\s"'=])\/(?:mnt|media|volume\d*|Users|home|var|etc)\//i,
  /[A-Za-z]:\\(?:Users|Media|Videos|Anime|TV)/i,
  /\b(?:smb|nfs|cifs):\/\//i,
  /\b(?:ghp|gho|ghu|ghs)_[A-Za-z0-9]{20,}\b/,
  /\bgithub_pat_[A-Za-z0-9_]{20,}\b/
];

const MAX_SPAN_BY_KIND = {
  intro: 240,
  credits: 600,
  recap: 360,
  preview: 240,
  commercial: 300
};

function hasExtraKeys(obj, allowed) {
  return Object.keys(obj).filter((k) => !allowed.has(k));
}

function checkLeaks(rawText, fileLabel, errors) {
  for (const rx of LEAK_PATTERNS) {
    if (rx.test(rawText)) {
      errors.push(`${fileLabel}: potential local path or secret matched pattern ${rx}`);
    }
  }
}

export function validateMeta(meta, expectedNs, expectedId, fileLabel, errors) {
  if (!meta || typeof meta !== "object" || Array.isArray(meta)) {
    errors.push(`${fileLabel}: root must be a JSON object`);
    return;
  }
  if (typeof meta.title !== "string" || meta.title.trim().length === 0) {
    errors.push(`${fileLabel}: missing non-empty string 'title'`);
  }
  if (meta.namespace && meta.namespace !== expectedNs) {
    errors.push(`${fileLabel}: namespace '${meta.namespace}' does not match directory '${expectedNs}'`);
  }
  if (meta.primary_id && String(meta.primary_id) !== String(expectedId)) {
    errors.push(`${fileLabel}: primary_id '${meta.primary_id}' does not match directory '${expectedId}'`);
  }
  if (meta.ids !== undefined && (typeof meta.ids !== "object" || meta.ids === null || Array.isArray(meta.ids))) {
    errors.push(`${fileLabel}: 'ids' must be an object when present`);
  }
}

export function validateSeasonPack(pack, expectedNs, expectedId, expectedSeason, fileLabel, errors, warnings, stats) {
  if (!pack || typeof pack !== "object" || Array.isArray(pack)) {
    errors.push(`${fileLabel}: root must be a JSON object`);
    return;
  }

  const rootAllowed = new Set(["schema_version", "namespace", "primary_id", "season", "episodes"]);
  const rootExtra = hasExtraKeys(pack, rootAllowed);
  if (rootExtra.length > 0) {
    errors.push(`${fileLabel}: unexpected root properties: ${rootExtra.join(", ")}`);
  }

  if (pack.schema_version !== 1) {
    errors.push(`${fileLabel}: schema_version must be 1 (got ${pack.schema_version})`);
  }
  if (!VALID_NAMESPACES.has(pack.namespace)) {
    errors.push(`${fileLabel}: invalid namespace '${pack.namespace}'`);
  } else if (pack.namespace !== expectedNs) {
    errors.push(`${fileLabel}: namespace '${pack.namespace}' does not match directory '${expectedNs}'`);
  }
  if (typeof pack.primary_id !== "string" || pack.primary_id.length === 0) {
    errors.push(`${fileLabel}: primary_id must be a non-empty string`);
  } else if (pack.primary_id !== expectedId) {
    errors.push(`${fileLabel}: primary_id '${pack.primary_id}' does not match directory '${expectedId}'`);
  }
  if (!Number.isInteger(pack.season) || pack.season < 0) {
    errors.push(`${fileLabel}: season must be an integer >= 0`);
  } else if (expectedSeason !== null && pack.season !== expectedSeason) {
    errors.push(`${fileLabel}: season ${pack.season} does not match filename s${String(expectedSeason).padStart(2, "0")}.json`);
  }
  if (!Array.isArray(pack.episodes)) {
    errors.push(`${fileLabel}: episodes must be an array`);
    return;
  }

  const seenEpisodes = new Set();
  const epAllowed = new Set(["episode", "variants"]);
  const varAllowed = new Set(["duration_ms", "segments"]);
  const segAllowed = new Set(["kind", "start_sec", "end_sec", "origin", "provider", "confidence", "verified"]);

  for (let ei = 0; ei < pack.episodes.length; ei++) {
    const ep = pack.episodes[ei];
    const epLabel = `${fileLabel}[ep#${ei}]`;
    if (!ep || typeof ep !== "object" || Array.isArray(ep)) {
      errors.push(`${epLabel}: episode entry must be an object`);
      continue;
    }
    const epExtra = hasExtraKeys(ep, epAllowed);
    if (epExtra.length > 0) {
      errors.push(`${epLabel}: unexpected properties: ${epExtra.join(", ")}`);
    }
    if (!Number.isInteger(ep.episode) || ep.episode < 0) {
      errors.push(`${epLabel}: episode must be an integer >= 0`);
      continue;
    }
    if (seenEpisodes.has(ep.episode)) {
      errors.push(`${epLabel}: duplicate episode number ${ep.episode}`);
    }
    seenEpisodes.add(ep.episode);

    if (!Array.isArray(ep.variants) || ep.variants.length === 0) {
      errors.push(`${epLabel} (E${ep.episode}): variants must be a non-empty array`);
      continue;
    }

    const seenDurations = [];

    for (let vi = 0; vi < ep.variants.length; vi++) {
      const v = ep.variants[vi];
      const vLabel = `${fileLabel}[E${ep.episode} v#${vi}]`;
      if (!v || typeof v !== "object" || Array.isArray(v)) {
        errors.push(`${vLabel}: variant must be an object`);
        continue;
      }
      const vExtra = hasExtraKeys(v, varAllowed);
      if (vExtra.length > 0) {
        errors.push(`${vLabel}: unexpected properties: ${vExtra.join(", ")}`);
      }
      if (!Number.isInteger(v.duration_ms) || v.duration_ms <= 0) {
        errors.push(`${vLabel}: duration_ms must be a positive integer (got ${v.duration_ms})`);
        continue;
      }

      // Check duration bucket collision (±1500 ms) within the same episode
      for (const prevDur of seenDurations) {
        if (Math.abs(prevDur - v.duration_ms) <= DURATION_BUCKET_TOLERANCE_MS) {
          errors.push(
            `${vLabel}: duration_ms ${v.duration_ms} collides with existing variant ${prevDur} (within ±${DURATION_BUCKET_TOLERANCE_MS}ms tolerance — merge variants instead)`
          );
        }
      }
      seenDurations.push(v.duration_ms);

      if (!Array.isArray(v.segments)) {
        errors.push(`${vLabel}: segments must be an array`);
        continue;
      }

      const durSec = v.duration_ms / 1000.0;
      const seenKinds = new Set();
      const validSegs = [];

      for (let si = 0; si < v.segments.length; si++) {
        const seg = v.segments[si];
        const sLabel = `${vLabel}[seg#${si}]`;
        if (!seg || typeof seg !== "object" || Array.isArray(seg)) {
          errors.push(`${sLabel}: segment must be an object`);
          continue;
        }
        const sExtra = hasExtraKeys(seg, segAllowed);
        if (sExtra.length > 0) {
          errors.push(`${sLabel}: unexpected properties: ${sExtra.join(", ")}`);
        }

        if (!VALID_KINDS.has(seg.kind)) {
          errors.push(`${sLabel}: invalid kind '${seg.kind}'`);
          continue;
        }
        if (seenKinds.has(seg.kind)) {
          errors.push(`${sLabel}: duplicate kind '${seg.kind}' within the same variant`);
        }
        seenKinds.add(seg.kind);

        if (typeof seg.start_sec !== "number" || !Number.isFinite(seg.start_sec) || seg.start_sec < 0) {
          errors.push(`${sLabel}: start_sec must be a finite number >= 0`);
          continue;
        }
        if (typeof seg.end_sec !== "number" || !Number.isFinite(seg.end_sec) || seg.end_sec <= seg.start_sec) {
          errors.push(`${sLabel}: end_sec (${seg.end_sec}) must be > start_sec (${seg.start_sec})`);
          continue;
        }
        if (seg.end_sec > durSec + 2.0) {
          errors.push(`${sLabel}: end_sec (${seg.end_sec}s) exceeds variant duration (${durSec.toFixed(2)}s + 2s tolerance)`);
        }
        if (!VALID_ORIGINS.has(seg.origin)) {
          errors.push(`${sLabel}: invalid origin '${seg.origin}'`);
        }
        if (typeof seg.provider !== "string" || seg.provider.trim().length === 0) {
          errors.push(`${sLabel}: provider must be a non-empty string`);
        }
        if (typeof seg.confidence !== "number" || !Number.isFinite(seg.confidence) || seg.confidence < 0 || seg.confidence > 1) {
          errors.push(`${sLabel}: confidence must be between 0 and 1`);
        }
        if (typeof seg.verified !== "boolean") {
          errors.push(`${sLabel}: verified must be a boolean`);
        }

        const span = seg.end_sec - seg.start_sec;
        if (span < 2.0) {
          errors.push(`${sLabel}: segment span ${span.toFixed(2)}s is too short (< 2s)`);
        }
        if (span > MAX_SPAN_BY_KIND[seg.kind]) {
          errors.push(`${sLabel}: ${seg.kind} span ${span.toFixed(2)}s exceeds max ${MAX_SPAN_BY_KIND[seg.kind]}s`);
        }

        // Positional guardrails on full-length files (>= 5 min)
        if (durSec >= 300) {
          if (seg.kind === "intro" && (seg.start_sec > durSec * 0.5 || seg.end_sec > durSec * 0.58)) {
            errors.push(`${sLabel}: intro (${seg.start_sec}–${seg.end_sec}s) sits in the second half of ${durSec.toFixed(1)}s file`);
          }
          if (seg.kind === "credits" && seg.start_sec < durSec * 0.55) {
            errors.push(`${sLabel}: credits (${seg.start_sec}–${seg.end_sec}s) starts in the first half of ${durSec.toFixed(1)}s file`);
          }
          if (seg.kind === "recap" && seg.start_sec > durSec * 0.45) {
            errors.push(`${sLabel}: recap (${seg.start_sec}–${seg.end_sec}s) starts too late in ${durSec.toFixed(1)}s file`);
          }
          if (seg.kind === "preview" && seg.start_sec < durSec * 0.55) {
            errors.push(`${sLabel}: preview (${seg.start_sec}–${seg.end_sec}s) starts too early in ${durSec.toFixed(1)}s file`);
          }
        }

        // Trust accounting
        stats.totalSegments++;
        if (seg.verified || seg.origin === "ManualUser") {
          stats.verifiedSegments++;
        } else if (seg.origin === "ThirdPartyPlatform") {
          stats.thirdPartySegments++;
          warnings.push(`${sLabel}: unverified third-party segment (${seg.provider}); human verification recommended before merge`);
        } else {
          stats.automatedSegments++;
        }

        validSegs.push(seg);
      }

      // Cross-kind heavy overlap check (>= 50% overlap between Commercial and primary kinds, or Intro vs Credits)
      for (let i = 0; i < validSegs.length; i++) {
        for (let j = i + 1; j < validSegs.length; j++) {
          const a = validSegs[i];
          const b = validSegs[j];
          const overlap = Math.min(a.end_sec, b.end_sec) - Math.max(a.start_sec, b.start_sec);
          if (overlap <= 0) continue;
          const minSpan = Math.max(1e-6, Math.min(a.end_sec - a.start_sec, b.end_sec - b.start_sec));
          const ratio = overlap / minSpan;
          if (ratio >= 0.5) {
            errors.push(
              `${vLabel}: heavy cross-kind overlap (${(ratio * 100).toFixed(0)}%) between ${a.kind} (${a.start_sec}–${a.end_sec}s) and ${b.kind} (${b.start_sec}–${b.end_sec}s)`
            );
          }
        }
      }
    }
  }
}

export function validateRegistryRoot(rootDir) {
  const dataDir = path.join(rootDir, "data", "series");
  const errors = [];
  const warnings = [];
  const stats = {
    seriesCount: 0,
    seasonPackCount: 0,
    totalSegments: 0,
    verifiedSegments: 0,
    automatedSegments: 0,
    thirdPartySegments: 0
  };

  if (!fs.existsSync(dataDir)) {
    return { ok: true, errors, warnings, stats };
  }

  for (const ns of fs.readdirSync(dataDir)) {
    const nsDir = path.join(dataDir, ns);
    if (!fs.statSync(nsDir).isDirectory()) continue;
    if (!VALID_NAMESPACES.has(ns)) {
      errors.push(`data/series/${ns}: invalid namespace directory (expected tmdb, bangumi, or tvdb)`);
      continue;
    }

    for (const bucket of fs.readdirSync(nsDir)) {
      const bucketDir = path.join(nsDir, bucket);
      if (!fs.statSync(bucketDir).isDirectory()) continue;

      for (const id of fs.readdirSync(bucketDir)) {
        const seriesDir = path.join(bucketDir, id);
        if (!fs.statSync(seriesDir).isDirectory()) continue;

        const relSeries = `data/series/${ns}/${bucket}/${id}`;
        const metaPath = path.join(seriesDir, "meta.json");
        if (!fs.existsSync(metaPath)) {
          errors.push(`${relSeries}: missing required meta.json`);
        } else {
          const raw = fs.readFileSync(metaPath, "utf8");
          checkLeaks(raw, `${relSeries}/meta.json`, errors);
          try {
            const meta = JSON.parse(raw);
            validateMeta(meta, ns, id, `${relSeries}/meta.json`, errors);
            stats.seriesCount++;
          } catch (e) {
            errors.push(`${relSeries}/meta.json: invalid JSON (${e.message})`);
          }
        }

        for (const file of fs.readdirSync(seriesDir)) {
          if (file === "meta.json") continue;
          const m = /^s(\d+)\.json$/i.exec(file);
          if (!m) {
            errors.push(`${relSeries}/${file}: unexpected filename (expected meta.json or sXX.json)`);
            continue;
          }
          const expectedSeason = Number.parseInt(m[1], 10);
          const packPath = path.join(seriesDir, file);
          const raw = fs.readFileSync(packPath, "utf8");
          checkLeaks(raw, `${relSeries}/${file}`, errors);
          try {
            const pack = JSON.parse(raw);
            validateSeasonPack(pack, ns, id, expectedSeason, `${relSeries}/${file}`, errors, warnings, stats);
            stats.seasonPackCount++;
          } catch (e) {
            errors.push(`${relSeries}/${file}: invalid JSON (${e.message})`);
          }
        }
      }
    }
  }

  return { ok: errors.length === 0, errors, warnings, stats };
}

export function formatMarkdownSummary(result) {
  const lines = [
    `## TimeNotch Central Registry Validation: ${result.ok ? "PASSED" : "FAILED"}`,
    "",
    "| Metric | Count |",
    "| :--- | ---: |",
    `| Series | ${result.stats.seriesCount} |`,
    `| Season Packs | ${result.stats.seasonPackCount} |`,
    `| Total Segments | ${result.stats.totalSegments} |`,
    `| User-Verified Segments | ${result.stats.verifiedSegments} |`,
    `| Automated Local Segments | ${result.stats.automatedSegments} |`,
    `| Unverified Third-Party Segments | ${result.stats.thirdPartySegments} |`,
    `| Errors | ${result.errors.length} |`,
    `| Warnings | ${result.warnings.length} |`
  ];

  if (result.errors.length > 0) {
    lines.push("", "### Errors", ...result.errors.slice(0, 50).map((e) => `- ❌ ${e}`));
  }
  if (result.warnings.length > 0) {
    lines.push("", "### Warnings", ...result.warnings.slice(0, 30).map((w) => `- ⚠️ ${w}`));
  }
  return lines.join("\n") + "\n";
}

// CLI entry point when invoked directly
const isMain = process.argv[1] && path.resolve(process.argv[1]) === fileURLToPath(import.meta.url);
if (isMain) {
  const args = process.argv.slice(2);
  let rootDir = process.cwd();
  let summaryFile = null;
  for (let i = 0; i < args.length; i++) {
    if (args[i] === "--root" && args[i + 1]) rootDir = path.resolve(args[++i]);
    else if (args[i] === "--summary-file" && args[i + 1]) summaryFile = args[++i];
  }

  const result = validateRegistryRoot(rootDir);
  const summary = formatMarkdownSummary(result);
  if (summaryFile) {
    fs.appendFileSync(summaryFile, summary, "utf8");
  }

  console.log(
    `Registry validation ${result.ok ? "PASSED" : "FAILED"}: ${result.stats.seriesCount} series, ${result.stats.seasonPackCount} packs, ${result.stats.totalSegments} segments (${result.stats.verifiedSegments} verified), ${result.errors.length} error(s), ${result.warnings.length} warning(s).`
  );
  for (const w of result.warnings) console.warn(`  WARN: ${w}`);
  for (const e of result.errors) console.error(`  ERR:  ${e}`);

  if (!result.ok) {
    process.exit(1);
  }
}
