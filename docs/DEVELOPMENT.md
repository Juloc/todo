# Working on Todo

One container plus PostgreSQL, built on the shared base (version 0.4.12, a copy in `base/`).

- Rules: [CLAUDE.md](../CLAUDE.md) and [base/RULES.md](../base/RULES.md).
- The app's own code is in `src/Todo/`; `base/` is a copy of the base and is not edited here.
- The parts of the interface with their code: `http://localhost:8080/base/catalog.html`.
- Run without Docker: a PostgreSQL, then `BASE_DB="Host=...;Database=...;Username=...;Password=..." dotnet run --project src/Todo`.
- The README is the product page (DOC-01 to DOC-04): when the app changes what it does or how it looks, the README and its screenshots in `docs/screenshots/` change with it.
