# Search: what To-Do declares (plan, 13 Dec 2026)

To-Do is base's first proof app for one search across every app (`base/docs/PLAN-SEARCH.md`, slices B1 and B2). This page says exactly what To-Do declares, so the switch takes a short slice once base tags B1 and B2. Nothing here is built yet. To-Do builds nothing of its own for search: it waits for base's declaration types, the generated services and the migration helper.

## Kinds

One live kind. Lines of a checklist and steps of a project are items with a parent, so they are found as items too. Their hit says which item holds them.

### `todo.item`

- `nameKey`: `search.kind.item` (de: "Aufgabe", en: "To-do").
- `href`: `https://<app>/items/{id}`, the item's own page.
- `permission`: the read of items every signed-in person of the household has (no extra permission; `items.write` is not needed to find).
- `transient`: no. Titles and notes are short and the person's own.
- Feed: **live**. The search reads To-Do's `item` table at search time.

| field | type | flags | source |
|---|---|---|---|
| `title` | text | | `item.title` |
| `note` | text | | `item.note` |
| `kind` | enum `task`, `chore`, `list`, `project`, `line`, `step` | filter | `rule_kind`, `holds`, `parent_id` (the same mapping the pages use) |
| `state` | enum `open`, `done`, `dropped` | filter | `item.state` |
| `due` | date | filter, sort | the next due day: `due_on`, or for a rule the next day by `Logic/Recurrence` |
| `priority` | number (1 to 3) | filter, sort | `item.priority` |
| `area` | text | filter | `area.name`, only of an area the person may see (`Visible.Area`) |
| `labels` | text | filter (`contains`) | the names of the item's labels the person may see (`Visible.Label`) |
| `for` | text | filter | the assignee's display name, or "household" |
| `private` | bool | filter | `owner_id is not null` |
| `parent` | text | | the title of the item that holds a line or step |
| `updated` | date | sort | `item.updated_at` |

No field is secret. Fields of another person (their private labels, areas) never appear, because they come from the same visibility conditions.

### Hit

- `title`: the item's title.
- `line`: up to 160 characters: due text, area, the parent's title for a line or step, and the start of the note.
- `updated`: `updated_at`.
- `shared`: `true` for a private item another person shares with the caller (`item_share`). Household items are the app's own place rule, not a share, so they are `false`.

## Who finds what

- The SQL of the search names the caller through **`Visible.Item`** (`src/Todo/Logic/Visible.cs`), the one rule every read uses: household items, the caller's own private items, items shared with them; a line or step by its parent. Deleted items (`deleted_at`) are never found. Nothing is filtered afterwards (DATA-03).
- Until base lands the CONTRACT §4 exception for shared rows, items found only through `item_share` are left out of the answer (PLAN-SEARCH 2.5). The condition is then `Visible.Item` without the `item_share` part, as a named fragment in `Visible.cs`, never a second copy of the rule.
- The AI searches as that person through base's tool door, with the same SQL.

## The database

One migration, written with base's helper from B2 (no hand-made copy):

```sql
alter table item add column search tsvector generated always as (
  setweight(to_tsvector('simple', title), 'A') || setweight(to_tsvector('simple', note), 'B')) stored;
create index item_search on item using gin (search);
```

The language part (`german`, `english`) comes from base's B2 rule for a person's language. If B2 says the configuration must be fixed in a generated column, To-Do uses `simple` for the title and the household's language for the note.

## Tests (when it is built)

- A person finds a household item and their own private item by a word of the title and of the note.
- A person never finds another person's private item, nor a line of it, by title, note, label or area (also through `query` with filters).
- A deleted item is not found; after restore it is found again.
- `query` with `state eq open` and `due between` this week answers the open items of the week, sorted by `due`.
- An unknown field or op is a validation error.

## Order

Base B1 (declaration and generated services) and B2 (generated column helper) first. Then one To-Do slice: the declaration, the provider for `todo.item`, the migration, the tests above.
