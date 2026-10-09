# Claude Code Workflow for TS4MM

## Suggested order

1. **First session:** ask Claude to inspect the checkout and validate this configuration without edits.
2. **Audit:** invoke `/project-audit` and request findings only before approving broad fixes.
3. **Prioritize:** invoke `/impact-implementation` to compare roadmap and feature-plan items with actual implementation.
4. **Research:** invoke `/product-research` when considering new functionality.
5. **Implement:** select a clearly scoped item, define acceptance criteria, and ask for tests.
6. **Review:** inspect `git diff`, test output, changelog, and documentation before accepting changes.

## Prompt examples

```text
/project-audit Review the repository and report findings only. Do not edit files.
```

```text
/impact-implementation Compare docs/ROADMAP.md and any existing feature plan with the current code. Recommend the single highest-impact next task; do not implement yet.
```

```text
/product-research Research evidence-backed opportunities for TS4MM. Include dated source links and distinguish facts from hypotheses. Do not implement features.
```

## Safety gates

Require explicit approval before:
- destructive operations on real Mods, Tray, or saves folders;
- irreversible cleanup or replacement without recoverable backups;
- changing release/version/publishing workflows;
- pushing, tagging, publishing, or releasing;
- adding major dependencies or performing broad architecture rewrites.

## Quality gate

Before accepting a meaningful code change:
- relevant tests pass;
- full test/build commands are run when feasible;
- failures and skipped checks are disclosed;
- diff is reviewed;
- docs and changelog match actual behavior;
- no unrelated changes or secrets are included.
