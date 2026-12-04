# Lessons

What went wrong in this app, so it happens once (DOC-06). Three lines each: what happened, why, what prevents it now. Read this and `base/LESSONS.md` before work. Nothing private (SEC-06).

- **Windows checkout turned every file into CRLF (2026-12-04).** What: on the new PC the file rules reported every base file as MISSING and a path test failed. Why: git's global `core.autocrlf=true` with no `.gitattributes`, so `base/MANIFEST` names ended in CR; and a test checked paths with `/`. Now: `.gitattributes` says `* text=auto eol=lf`, and path checks in tests normalise `\` to `/` first.
