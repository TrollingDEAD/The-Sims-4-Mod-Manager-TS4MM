# TS4MM Architecture Baseline (Verify Against Checkout)

This file records a starting point based on the public repository description. It is not a substitute for inspecting the checked-out source.

## Publicly documented structure

- `src/Sims4ModManager.Core`: domain/core behavior such as Mods/Tray scanning, DBPF parsing, enable/disable, conflict detection, and profiles.
- `src/Sims4ModManager.App`: WPF desktop UI, MVVM, CommunityToolkit.Mvvm, and WPF-UI.
- `tests/Sims4ModManager.Core.Tests`: xUnit tests for core logic.
- `docs/`: design notes and release documentation.
- `.github/workflows/`: CI and release automation.

## Design constraints to preserve

1. Core must not depend on the WPF application layer.
2. UI-bound operations should remain responsive and cancellable where appropriate.
3. Mutations to user files must be recoverable and must not silently overwrite content.
4. File-format parsers must treat inputs as untrusted and handle malformed data safely.
5. The application should remain testable without a real Sims 4 installation or access to personal game folders.

## Verify during first use

- actual target frameworks and C# language version;
- nullable/analyzer settings and build configuration;
- current dependency graph and MVVM conventions;
- how journaling, backups, undo, and atomic persistence are implemented;
- archive extraction and package rewrite safeguards;
- actual test projects and CI commands;
- current paths and status of roadmap/feature-plan documents.

Record meaningful architectural decisions in `DECISIONS.md` or the repository's existing ADR system.
