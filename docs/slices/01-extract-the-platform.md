# Slice 01: extract the platform

**Status:** in progress

The sample feature is a club's shared equipment list: members add, edit and check out items.

Pull requests, in order:

1. Skeleton: build files, names, checks and CI
2. Database: app model, Migrator, database logins and audit log
3. Sign-in, security headers and cross-site protection
4. Sample feature: API and page
5. Backup and restore, then both apps side by side, and the README

## Outcome

The platform from the original app runs here under its own name, with a small sample feature
in place of the finance domain.

## Demo

Start the app, create a passkey, then add and edit an item in the sample feature. Do it while
the original app is also running, and stay signed in to both.

## Scope

- **Bring across:** the Aspire app model, Migrator, sign-in, security headers and cross-site
  protection, audit log, database logins, backup and restore, CI, the hygiene scan, and the tests
  for each.
- **Leave behind:** accounts, balances, file import, SQL reports, the old migrations, and the old
  repository's git history.
- **Separate platform from app:** the database context, grants, endpoints and page are mixed
  together today. A new feature should not require edits throughout the platform.
- **Put every app-specific name in one place:** namespaces, database, logins, volumes, cookies,
  key ring and passkey display name.
- **Rewrite comments** that cite the original app's rulings, keeping the reason and dropping the
  reference.
- **Add** a pinned .NET SDK, shared build and package version files, and a `CLAUDE.md`.

## Done when

- [ ] All platform tests pass, using the sample feature as their data.
- [ ] A backup restores into an empty stack.
- [ ] None of the original app's names or finance terms remain, and CI checks for them.
- [ ] Both apps run together with separate volumes, and signing in to one does not affect the other.
- [ ] The README takes a new reader from clone to running app.

## Risks

- **Shared volumes.** The old volume names are hard-coded. A missed rename could attach this app to
  the other one's database, so names change before the first run.
- **Shared cookies.** Browsers share `localhost` cookies across ports, so cookie names must differ.
- **Lost coverage.** Many platform tests use finance data. Each one must be converted, or its
  removal explained in the pull request.
