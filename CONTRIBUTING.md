# Contributing to TimeNotch

Thanks for helping make skip-intro timelines better for everyone! 中文贡献者同样欢迎，Issue / PR 用中文或英文均可。

## Ways to Contribute

| You have… | Best channel |
| :--- | :--- |
| A wrong / missing intro, credits, recap or preview on some episodes | **"Detection accuracy" issue** — attach a sanitized benchmark export (see below). This is the most valuable contribution right now. |
| A crash, error toast, or broken UI | **Bug report** issue |
| An idea for a new player connector, storage backend or notification channel | **Feature request** issue — describe the real setup you need it for |
| Verified timestamps for a series | Central registry contributions (workflow coming with F-025; until then open an accuracy issue) |
| A security problem | **Do not open an issue** — see [SECURITY.md](./SECURITY.md) |

### Sanitized accuracy reports

On `/settings` → *Accuracy Benchmark*, use **Export** (or `GET /api/v1/benchmark/export`). The export strips local paths and secrets and contains only durations, candidate segments and your manual corrections. Attach the JSON (or the relevant season) to the issue together with the series name, season and source type (BD / WEB / TV).

## Development Setup

Prerequisites: **.NET SDK 10**, **Node.js 22 + pnpm 11**, **FFmpeg** with `fpcalc` (Chromaprint) on `PATH`.

```bash
# Web console (static export is copied into src/TimeNotch.Server/wwwroot)
pnpm --dir web install
pnpm --dir web build

# Backend
dotnet build TimeNotch.sln
dotnet run --project src/TimeNotch.Server   # http://localhost:5180

# Frontend hot reload against the backend (CORS for :3000 is allowed in Development)
ASPNETCORE_ENVIRONMENT=Development dotnet run --project src/TimeNotch.Server
pnpm --dir web dev                            # http://localhost:3000
```

## Before Opening a Pull Request

All of these run in CI and must pass:

```bash
dotnet test TimeNotch.sln -c Release
pnpm --dir web typecheck
pnpm --dir web test
pnpm --dir web build
```

Guidelines:

- **Keep the kernel pure.** `TimeNotch.Core` may only depend on `TimeNotch.Contracts`. New integrations belong in a plugin under `src/Plugins/` implementing one of the 7 SPI axes.
- **Detection / arbitration changes need evidence.** Any change to analyzers, thresholds or `ProvenanceArbiter` guardrails must add or update a regression test, and should state the benchmark before/after (F1, boundary MAE) in the PR description.
- **Never regress `ManualUser` precedence.** User edits and tombstones must survive every automated path.
- **No secrets or private topology** in code, tests, fixtures or screenshots (NAS IPs, hostnames, tokens, real library paths).
- **License headers.** New source files start with:
  ```
  // SPDX-License-Identifier: AGPL-3.0-or-later
  // SPDX-FileCopyrightText: Copyright (C) 2026 InoriHimea and contributors
  ```
  Code adapted from GPL-3.0 projects (e.g. intro-skipper) must keep its original notices and be listed in [THIRD_PARTY_NOTICES.md](./THIRD_PARTY_NOTICES.md).
- **Commits** follow a light Conventional Commits style (`feat:`, `fix:`, `docs:`, `chore:`); user-visible changes get a `CHANGELOG.md` entry under an *Unreleased* heading.

## Licensing of Contributions

TimeNotch is licensed under **AGPL-3.0-or-later**. By submitting a contribution you agree that it is licensed under the same terms (inbound = outbound). No CLA is required.

## Code of Conduct

Participation is governed by our [Code of Conduct](./CODE_OF_CONDUCT.md).
