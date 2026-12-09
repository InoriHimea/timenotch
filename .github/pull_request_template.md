## Summary

<!-- What does this change and why? Link issues: "Fixes #123". -->

## Type

- [ ] Bug fix
- [ ] Detection / arbitration accuracy
- [ ] New plugin / connector
- [ ] Web console
- [ ] Docs / CI / chore

## Checklist

- [ ] `dotnet test TimeNotch.sln -c Release` passes
- [ ] `pnpm --dir web typecheck && pnpm --dir web test && pnpm --dir web build` pass (if `web/` changed)
- [ ] Tests added/updated for the change
- [ ] `TimeNotch.Core` still depends only on `TimeNotch.Contracts`
- [ ] `ManualUser` edits and tombstones are preserved on every automated path
- [ ] No secrets, private IPs/hostnames or real library paths in code, fixtures or screenshots
- [ ] `CHANGELOG.md` updated under *Unreleased* (user-visible changes)

## Accuracy evidence (detection / arbitration changes only)

<!-- Benchmark before → after: F1, within-tolerance rate, boundary MAE / P95, dataset used. -->
