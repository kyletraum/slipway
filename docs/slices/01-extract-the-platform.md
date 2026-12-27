# Slice 01: extract the platform

**Status:** built, in review

The sample feature is a list of events: add, edit and list them.

It took two pull requests: the build files, names and checks first, then everything else.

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

- [x] All platform tests pass, using the sample feature as their data.
- [x] A backup restores into an empty stack.
- [x] None of the original app's names or finance terms remain, and CI checks for them.
- [x] Both apps run together with separate volumes, and signing in to one does not affect the other.
- [x] The README takes a new reader from clone to running app.

## Risks

- **Shared volumes.** The old volume names are hard-coded. A missed rename could attach this app to
  the other one's database, so names change before the first run.
- **Shared cookies.** Browsers share `localhost` cookies across ports, so cookie names must differ.
- **Lost coverage.** Many platform tests use finance data. Each one must be converted, or its
  removal explained in the pull request.

## Finish

**Shipped:** everything under "Done when". The proof is in the second pull request.

**Surprises:**

- Aspire names its images after its resources, so every app from this kit builds images called `api`
  and `migrator`. The setting that looks like the fix is ignored when a deploy tags the image, and
  made this app run the other one's image. Deploy one app at a time; the README says so.
- Two backup tests had relied on the old name sorting before `postgres`, and on the latest migration
  not being the one that creates the app's own table.
- Two sessions worked on this slice at once, with different sample features. Their work was combined.

**Owed:**

- A new app also needs its own `UserSecretsId` and launch ports, which `AppNames.cs` cannot set. The
  template slice should generate them.
- The browser tests run locally only.

**Next:** continue, change direction, or call it done.
