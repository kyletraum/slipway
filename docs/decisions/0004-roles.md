# 4. One role per person, and admin only unless an endpoint says otherwise

2026-12-28

**Decision.** A person is a visitor, a member or an admin, held in one column of the user table. Every
endpoint names the roles it accepts, and one that names none is for the admin alone. Whoever enrolls with
the setup code is the admin, and so is an owner enrolled before roles existed.

**Reason.** Identity's own role tables allow several roles per person, or none, and nothing here needs
that. Forgetting to name an endpoint's roles then shows up as a refusal, not as a leak.

**Limits.**

- The role travels in the session cookie and is read again from the database at least once a minute, so a
  changed role takes up to that long.
- Members [join by invitation](0011-joining-by-invitation.md), and visitors come in to a [demo](0005-demo-visitors.md). A demo has a
  fourth role too, the [guest](0012-demo-guests.md), who may do to the app's data what a member may.
- `reset-owner` removes admins only. A backup's check for an owner still counts any user.

**What would change it.** A person who needs two roles at once, or permissions that differ from one record
to the next.
