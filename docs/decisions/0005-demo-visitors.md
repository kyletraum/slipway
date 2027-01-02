# 5. Each visitor to a demo is a user, and only a demo has the way in

2026-12-28. Since 2027-01-02 a visitor only reads, and [a confirmed address](0012-demo-guests.md) is what lets somebody change
things. Where this speaks of a visitor's changes, read a guest's.

**Decision.** "Explore the demo" makes a new user with the visitor role and signs them in. The route is
mapped only when the environment is `Demo`, and a visitor's session is refused anywhere else. Visitors share the data, within these limits:

- **30 changes in ten minutes** from one address, over the whole of the app's API.
- **300 reads a minute** from one address, with or without a session.
- **100 events in all**, as many as the page lists, after which visitors can change events and not add them.
- **1,000 visitors remembered.** After that each new one replaces the oldest, who is shown the way in again.

**Reason.** Signing out ends every session of a user, so with one shared visitor each would sign out all the
others. Leaving the route out is safer than refusing it, because there is no check to get wrong. The first
limit counts addresses and not users, because a new user is one click away.

**Limits.**

- Without a trusted proxy (`Proxy__Trusted`), all visitors share one window. A hosted demo must set it.
- People behind one address, such as an office, share a window too.
- The Migrator and the API each need `DOTNET_ENVIRONMENT=Demo`: one adds the events, and the other lets
  visitors in.
- The audit log does not record visitors coming in or signing out. Nothing deletes an entry, so a script could add
  them without end.
- Nobody reviews what visitors write. Other visitors see it until the demo restarts.

**What would change it.** A demo that keeps its data, or a wish to give each visitor data of their own.
