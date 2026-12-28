# 2. Each copy of an app has its own cookies

2026-12-27

**Decision.** The AppHost tells the API which copy it is, `run` or `deployed`, in `App__Instance`.
The cookie names carry it, as the volume names already did. The names still come only from
`src/Naming/AppNames.cs`. An API started alone takes the deployed copy's names.

**Reason.** Both copies answer on `localhost`, and browsers share its cookies across ports. With one
set of names, signing in to one copy signed the person out of the other.

**Limits.** This adds to [decision 1](0001-one-place-for-names.md), which expected names to need
configuration once one machine held two copies. Only the cookies do. Two copies deployed from two
checkouts would still share names, and the published port.

**What would change it.** Needing more than one deployed copy on a machine.
