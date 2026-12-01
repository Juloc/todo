# Decisions

Small decisions, one sentence each with its reason (C-11).

- 2026-12-01: **Household items and DATA-03.** A household item belongs to no person (`owner_id` null); every statement reads and writes items under one visibility condition (the household's, the person's own, or shared with them), and a statement that writes a private item names its owner. Reason: one installation is one household (owner, 2026-12-01), so the household is the owner of its items; to be confirmed in the architecture review.
- 2026-12-01: **Start fresh on base 1.0** instead of migrating 0.2.1 (owner). Only the pure rule and statistics code and their tests are carried over, because they are tested and do not depend on the base.
- 2026-12-01: any member may make a household item private or delete it with its history (owner); only its owner makes a private item the household's.
