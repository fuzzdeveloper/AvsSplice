# Project reference

AvsSplice is a Windows x64 video editor using AviSynth+ and .NET/WPF.

## Start here

- [DESIGN.md](DESIGN.md): stable product/UI contracts and architecture.
- [IMPLEMENTATION.md](IMPLEMENTATION.md): build/test commands, file/class map and
  cross-cutting change paths. Use it to locate source, then read relevant code/tests.
- [DECISIONS.md](DECISIONS.md): current key choices and brief rationale.
- [UI-TESTING.md](UI-TESTING.md): real-app automation recipes and limitations;
  read before manual UI checks. The no-drag rule below takes precedence.

## Maintaining these guides

- Keep them concise and proportionate to the whole app. Update existing sections;
  do not append a feature report for each change.
- DESIGN changes only when stable behaviour/architecture changes. IMPLEMENTATION
  changes when ownership, entry points or cross-cutting workflows change. DECISIONS
  records consequential choices in one short bullet, with rationale only when useful.
- Document where to look and contracts spanning files. Do not duplicate details
  obvious from the code the reader will inspect, exhaustive field/test inventories,
  milestones, session progress, test counts or historical bug-fix narratives.
- Verify descriptions against current source; correct stale information rather than
  layering updates over it. Use repository-relative paths and exact filename casing.
- Reference repository content only (avisynthdocs is allowed); no machine-specific
  paths, checkout names, external reference projects or unavailable documentation.

## AviSynth work

Before writing scripts or integration code, read [avisynthdocs/README.md](avisynthdocs/README.md),
then only relevant topics. Use [avisynthdocs/filter-index.md](avisynthdocs/filter-index.md)
for filters and [avisynthdocs/13-recipes-and-checklist.md](avisynthdocs/13-recipes-and-checklist.md)
for generation review. Verify signatures/defaults against the target runtime/plugins;
examples are not proof of Windows runtime behaviour.

## Working rules

- Treat git repo as read only, no `git commit` or `git add` and definately no `git push`
  the user controls when changes go into git.
- No touching .gitignore or .gitattributes (unless user instructs you to).
- OK to force-close all running AvsSplice App/Host instances before build/test.
- When finalising changes, build the whole solution (`dotnet build AvsSplice.slnx`,
  as `make.bat` does), not a single project. Only the solution build selects the x64
  platform and writes the output that is actually run (`bin/x64/Debug/...`); a bare
  `dotnet build <project>.csproj` goes to `bin/Debug/...` and leaves the app stale.
  Also close any running instance first so the old DLL is not kept loaded.
- Never simulate mouse drags. Leave drag checks and other difficult UI checks to
  the user; ask before taking over keyboard/mouse and stop if asked.
- Do not scan outside the repository without asking. Do not read private todo
  files in project root.
- Prefer read/write/edit tools over MCP/codemode for file access.


## Line endings and encoding
- Prefer `edit` for existing files; it preserves their line-ending style.
- For new files created with `write`, use CRLF line endings.
- When using Python or other scripts to modify files, preserve line endings
  explicitly; text-mode reads/writes can change them.
- Before finishing, check for whole-file diffs caused by line-ending or
  encoding changes and fix them without changing the code.
