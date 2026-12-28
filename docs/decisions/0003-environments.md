# 3. Sample data is allowed by name, and refused everywhere else

2026-12-28

**Decision.** The environment is .NET's own, from `DOTNET_ENVIRONMENT`: `Development`, `Demo` or
`Production`. The Migrator adds and resets sample data, and does so only in the first two. Any other
name, a misspelled one, or none at all counts as production. There, a request for sample data stops the
Migrator before it opens the database, and the API does not start.

**Reason.** A reset deletes data. A list of places where it is refused would miss the one nobody
thought of. The Migrator does it because the API's login may not delete events, and should not gain that
for a demo.

**Limits.** The name is the only guard. A production database started as `Demo` could be reset. Adding
sample data without a reset is milder: it happens only when there are no events at all.

**What would change it.** An app that holds other people's data. Its database should then record what it
is, so that a wrong setting is not enough.
