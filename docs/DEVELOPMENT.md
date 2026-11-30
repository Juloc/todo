# Working on Todo

One container plus PostgreSQL, built on the shared base (version 0.4.12, a copy in `base/`).

- Rules: [CLAUDE.md](../CLAUDE.md) and [base/RULES.md](../base/RULES.md).
- The app's own code is in `src/Todo/`; `base/` is a copy of the base and is not edited here.
- The parts of the interface with their code: `/base/catalog.html` of a running app.
- Design: [ARCHITECTURE.md](ARCHITECTURE.md) (tables, the recurring rule, the statistics, the API, the calendar interface).
- Tests: `devq nice -n 10 scripts/test.sh` (TEST-01): the recurring rule and the statistics as pure logic, and the owner checks against a throwaway PostgreSQL that the script starts and removes (or the one in `BASE_TEST_DB`).
- A local look next to other stacks: give the app another port with a Compose override that is not committed (`ports: !override ["127.0.0.1:8095:8080"]`) and its own project name (`docker compose -p todo-dev -f docker-compose.yml -f <override> up -d --build`); remove it with `down -v` afterwards.
- Run without Docker: a PostgreSQL, then `BASE_DB="Host=...;Database=...;Username=...;Password=..." dotnet run --project src/Todo`.
- The README is the product page (DOC-01 to DOC-04): when the app changes what it does or how it looks, the README and its screenshots in `docs/screenshots/` change with it: `devq nice -n 10 dev/screenshots.sh` makes them again ([how](screenshots/README.md)).
