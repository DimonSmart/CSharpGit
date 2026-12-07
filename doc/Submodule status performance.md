# Submodule status performance

## Local Git command microbenchmark (2026-12-07)

A temporary local repository was created with 1, 10 and 50 initialized clean
submodules, all pointing to a local repository. Three repetitions per case;
median elapsed wall-clock time. No external network or .NET application was
used. Counts are top-level Git invocations, not internal Git child processes.

| Modules | Baseline commands | Batched commands | Baseline ms | Batched ms |
| ---: | ---: | ---: | ---: | ---: |
| 1 | 5 | 7 | 38.6 | 38.1 |
| 10 | 23 | 16 | 318.7 | 121.9 |
| 50 | 103 | 56 | 1335.3 | 498.0 |

Baseline: index, .gitmodules, porcelain status, per-path submodule status and
symbolic-ref. Batched: same information plus local URL configuration and parent
HEAD gitlinks, one submodule status command, then per-child symbolic-ref. The
single-module case uses a targeted status in production (same command count).
Production also reuses parent porcelain changes from the refresh flight, so
the separate status invocation in the batched microbenchmark is not needed
when refreshing the UI.

50 modules: 62.7% less elapsed time in this microbenchmark, 45.6% fewer top-level
invocations even with additional information. Opening a menu now reads the
in-memory refresh snapshot rather than launching Git status queries.

## Remaining verification

These are Git command-sequence measurements, not timings of the compiled
CSharpGit application. Full repository opening, Refresh, context menu latency
and historical commit switching must still be measured in a desktop
environment with the .NET SDK, before/after builds and the same test data.
Do not interpret the table as end-to-end UI timings.
