# Git commits

Use `$commit-code-changes` for every code change in CoopPlay, including minor fixes.
Unless the user asks otherwise, verify the work and make a local commit containing
only the task's changes before finishing. Report the commit hash. Push only on request.

# Versioning

Skip the version bump when only Markdown (`.md`) files change. For all other
changes, update `<Version>` in `CoopPlay.csproj`. Use the largest applicable
increment when a change includes both fixes and features.

- For bug fixes, fixes to existing features, and other small changes, increment the patch number (`0.12.2` to `0.12.3`).
- For new features, increment the minor number and reset the patch number (`0.12.3` to `0.13.0`).
- Reserve major increments for big features. Reset the minor and patch numbers to zero (`0.13.0` to `1.0.0`).

# Local installation

Whenever you bump `<Version>` in `CoopPlay.csproj`, use `$coopplay-update-local`
after verification and the local commit to update the user's Duskers installation.
Verify the installed plugin and matching EOS helper before reporting success.
If the skill is missing from the session catalog, read
`~/.codex/skills/coopplay-update-local/SKILL.md` directly.
Skip installation for Markdown-only changes.
