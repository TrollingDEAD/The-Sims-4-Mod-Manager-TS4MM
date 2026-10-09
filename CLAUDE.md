# TS4MM – Project Instructions for Claude Code

## Project mission

TS4MM is a Windows desktop application for managing The Sims 4 content. Its documented scope includes mod enable/disable and organization, DBPF/package inspection, resource conflict analysis, Tray library management, diagnostics, saves and backups, reversible history, downloads, and related utilities.

The repository describes a .NET 8 C# solution with a WPF UI, MVVM using CommunityToolkit.Mvvm, WPF-UI, a UI-independent Core project, and xUnit tests. **Verify the current checkout before relying on these details.**

## Read first

Before non-trivial work, inspect:
1. `README.md`
2. `CONTRIBUTING.md`
3. `SECURITY.md`
4. `CHANGELOG.md`
5. `docs/ROADMAP.md` and any existing feature plan such as `FEATUREPLAN.md`
6. `docs/` architecture/release documentation
7. the relevant source and test projects

Do not assume a file exists because it is mentioned here. Discover actual paths and report discrepancies.

## Core engineering principles

- Preserve user data above all else. Mods, Tray entries, saves, settings, profiles, and backups can be irreplaceable.
- Prefer reversible, transactional, idempotent operations. Never silently delete or overwrite user content.
- Keep domain logic in Core and UI concerns in App. Avoid adding WPF dependencies to Core.
- Follow the existing architecture and conventions before proposing broad refactors.
- Prefer small, cohesive changes with tests over unrelated rewrites.
- Treat external archives, downloaded mods, package contents, logs, and metadata as untrusted input.
- Never execute downloaded content or embedded executables as part of scanning or installation.
- Do not claim that a build, test, benchmark, security check, or research task passed unless it was actually run and its result observed.
- Do not fabricate user research, competitor behavior, source citations, API behavior, or performance numbers.

## Required workflow

For a meaningful task:
1. Inspect the current code, docs, git status, and relevant tests.
2. State the problem, constraints, expected behavior, and risks.
3. Make a short implementation plan. Use subagents for independent read-only reviews or research when useful.
4. Implement the smallest robust change.
5. Add or update tests for changed behavior, including failure paths and data-safety invariants.
6. Run the most relevant tests, then `dotnet test` and `dotnet build` when feasible.
7. Inspect the final diff for accidental changes, secrets, generated files, unrelated formatting, and data-loss risks.
8. Update `CHANGELOG.md` and relevant docs when behavior, architecture, user workflows, security, or release behavior changes.
9. Report files changed, checks run, results, limitations, and any follow-up work.

## Safety rules for filesystem and game data

- Do not run destructive cleanup, move/rename operations against a real Sims 4 user directory, modify saves, or change the user's live Mods/Tray folders during development or tests unless explicitly requested.
- Use temporary directories and synthetic fixtures for tests.
- Preserve the original bytes of files unless a feature explicitly transforms them.
- For overwrite/replace flows, ensure a recoverable backup exists before mutation.
- For multi-file operations, consider partial failure, rollback, cancellation, process interruption, locked files, disk-full errors, and path collisions.
- Normalize and validate paths. Guard against path traversal, unexpected reparse points/symlinks where relevant, invalid archive entries, and writes escaping the intended destination.
- Do not log API keys, credentials, private paths unnecessarily, or sensitive file contents.
- For conflict resolution or package rewriting, test that unaffected resources remain intact and that failure does not corrupt the original package.

## C# / .NET expectations

- Match the repository's target framework, nullable settings, language version, analyzers, naming, and formatting.
- Use async APIs for genuinely asynchronous I/O and avoid blocking the UI thread.
- Keep UI state and commands in the established MVVM pattern; avoid code-behind business logic.
- Use cancellation tokens for long-running scans or operations where appropriate.
- Dispose streams, archives, and other resources deterministically.
- Handle exceptions at meaningful boundaries; do not hide errors with empty catch blocks.
- Avoid speculative abstractions and unnecessary dependencies.
- Consider large mod folders and package files when designing memory use. Prefer streaming or bounded processing when practical, and measure before asserting performance improvements.

## Tests and verification

- Find the actual test project(s) before invoking commands.
- Tests must not depend on a real game installation, a specific user's Documents folder, network access, or machine-specific state.
- Include malformed, empty, oversized, duplicate, locked, and partially readable input cases where relevant.
- Include rollback and no-data-loss assertions for filesystem mutation features.
- Run commands that exist in the current environment. If a check cannot run, state why rather than implying success.

## Documentation and changelog

- Keep `README.md`, `docs/`, `CONTRIBUTING.md`, `SECURITY.md`, and release instructions consistent with actual behavior.
- Update `CHANGELOG.md` for user-visible changes, bug fixes, security fixes, and meaningful internal changes.
- Do not mark roadmap items complete until the implementation and verification are confirmed.
- Keep user-facing instructions understandable for non-developers and distinguish verified behavior from limitations.

## Git and release discipline

- Never discard pre-existing user changes.
- Do not run `git reset --hard`, destructive clean commands, force-push, tag, publish, or release without explicit authorization.
- Do not amend or rewrite commits unless explicitly requested.
- Keep changes scoped. Review `git diff` and `git status` before finishing.
- Do not commit automatically unless asked.

## Communication

Be precise and evidence-based. Separate:
- verified facts,
- assumptions,
- risks,
- proposed changes,
- completed changes,
- checks actually executed.

For larger tasks, report a concise summary first, then technical detail and remaining risks.
