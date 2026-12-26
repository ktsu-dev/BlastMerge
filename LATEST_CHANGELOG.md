## v1.13.0 (minor)

Changes since v1.12.0:

- Use Path.Join in the search-path tests, as the other tests do (Claude)
- Report missing batch search paths and resolve relative ones against the batch directory (Claude)
- Test the root-listing and link-check failure paths of the directory compare [patch] (Claude)
- Never follow a directory link in a recursive directory compare [patch] (Claude)
- Search OneDrive and ProjFS folders instead of skipping every reparse point [patch] (Claude)
- Honour Skip Empty and Prompt Before Each on the discrete batch path (Claude)
- Stop calling BOM-only differences identical in batches and unified diffs [patch] (Claude)
- Search linked git worktrees instead of skipping them as submodules [patch] (Claude)

