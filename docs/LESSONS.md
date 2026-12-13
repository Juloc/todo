# Lessons

What went wrong in this app, so it happens once (DOC-06). Three lines each: what happened, why, what prevents it now. Read this and `base/LESSONS.md` before work. Nothing private (SEC-06).

- **Windows checkout turned every file into CRLF (2026-12-04).** What: on the new PC the file rules reported every base file as MISSING and a path test failed. Why: git's global `core.autocrlf=true` with no `.gitattributes`, so `base/MANIFEST` names ended in CR; and a test checked paths with `/`. Now: `.gitattributes` says `* text=auto eol=lf`, and path checks in tests normalise `\` to `/` first.
- **Builder commits had the wrong author (2026-12-13).** What: 33 commits since 0.6.1 name the model's noreply address as author instead of the owner's GitHub noreply address. Why: build agents committed with their default identity; the brief named the author only in passing. What prevents it now: every builder brief says to commit with `git -c user.name=… -c user.email=<owner's GitHub noreply>` and the chief checks `git log --format='%an <%ae>' dev..<branch>` before each merge.
