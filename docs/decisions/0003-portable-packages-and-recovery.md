# 0003: Project packages are plain ZIP files; unsaved scripts are autosaved as drafts

- **Status:** accepted (2026-12-18)

## Decision
- A `.frankpack` is a ZIP of the project folder without `.tessera`, hidden folders and build output. There is no extra
  manifest: the `.gameproj` inside is the only description of the project.
- Packages are untrusted input. Import refuses entries that would leave the target folder, limits size and file count, never
  overwrites a folder, and never marks the project as trusted, so its C# scripts stay off until the user allows them.
- Samples open through the same export and import path, so the originals stay unchanged.
- Unsaved block and C# scripts are autosaved to `.tessera/autosave/files/`. Recovery puts them back as unsaved edits; the saved
  file changes only when the user saves. Recovered C# is not compiled in or run.

## Consequences
One code path (`ProjectPackage`, `DraftStore`) serves the editor, the CLI and the tests. Asset-only packages and a package
format version can be added later without breaking these files.
