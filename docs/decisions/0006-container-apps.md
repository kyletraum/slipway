# 6. Host demos on Azure Container Apps

2026-12-29. **Draft: the points marked open have to be settled first.**

**Decision.** A demo is one Azure Container App. PostgreSQL, the Migrator and the API run side by side in a single
copy on temporary storage, with at most one copy, and none when nobody visits.

**Reason.** Stopping when idle and resetting the data are one behavior, which Azure provides without a schedule or a
cleanup job. At rest a demo costs about $5 a month, for its image registry. A virtual machine, the fallback, would
need both built, and keeps a disk that is billed while it is stopped.

[Slice 02](../slices/02-azure-spike.md) tried it:

- Ten cold starts out of ten worked, in 23 to 51 seconds, and the visitor's request waited for each.
- It returned to zero 8 to 9 minutes after the last request, and the next start had an empty database.
- Left alone for a day at an unpublished address, it never woke.
- The shut-off stops it after six running hours in a day, or on a budget alert, and visits do not wake it again.
- Sign-in with a passkey and the limit on sign-in attempts work behind Azure's proxy.

**Open:**

- The email that says a demo ran too long and was stopped did not arrive the one time it was due.
- Deploying from GitHub without a stored Azure password has not been tried.

**Limits.**

- The first visitor after a quiet spell waits. Nothing explains the wait on the page.
- Everything is lost at each stop, including the owner and their passkey. That suits a demo only.
- The Migrator must keep its container alive after its work, because Container Apps restarts whatever exits.
- Traffic from bots, once the address is public, could keep a demo awake until the shut-off stops it.
  It is then a dead link until somebody starts it.

**What would change it.** An app whose data must persist, which needs its own hosting decision. For demos: a
shut-off that cannot be relied on, or cold starts that often take longer than a minute.
