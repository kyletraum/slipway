# Slipway

A starter kit for small web apps: .NET Aspire, PostgreSQL and React, with sign-in, backups,
tests and deployment already in place. A slipway is the ramp a ship is launched from.

It comes with one small feature, a list of events, so there is something to run and something to
copy. The platform was extracted from an existing app, where it was built and tested.

**Status:** it runs on one machine, for one owner, or as an online demo. A public demo and a `dotnet new`
template are planned; the [brief](docs/brief.md) says what and in which order.

## Quick start

1. Install the [.NET 10 SDK](https://dotnet.microsoft.com/download) (10.0.116 or later),
   [Docker](https://docs.docker.com/get-docker/), Node 24, Python 3, and the Aspire CLI:

   ```sh
   dotnet tool install -g Aspire.Cli --version 17.0.2
   ```

2. Clone the repository, and in its folder run:

   ```sh
   ./scripts/install-hooks.sh     # checks every commit for secrets and personal data
   aspire run
   ```

3. Open the dashboard link it prints. On the dashboard, copy the value of the `setup-code`
   parameter, then open the `web` link.
4. Enter the code, choose a user name and create a passkey. Then add an event.

Ctrl+C stops it. The events are still there next time.

## What is where

| Path | What it holds |
|---|---|
| [`src/Naming/AppNames.cs`](src/Naming/AppNames.cs) | Every name that must differ between two apps on one machine |
| `src/*/App/` | **The app's own code**, as against the platform's: its tables, grants and endpoints |
| [`src/AppHost`](src/AppHost) | What runs, and how it is deployed |
| [`src/Api`](src/Api) | The API: sign-in, protections, and the page once deployed |
| [`src/Migrator`](src/Migrator) | Runs once before the API: migrations and the API's database login |
| [`src/Infrastructure`](src/Infrastructure) | The database context, migrations and grants |
| [`web`](web) | The page: React, with an API client generated from the API's own description |
| [`deploy/backup`](deploy/backup) | The backup and restore commands |
| [`deploy/azure`](deploy/azure) | The templates for a hosted demo, which the [runbook](docs/runbook.md) uses |
| [`docs`](docs) | The [brief](docs/brief.md), the [runbook](docs/runbook.md) for the hosted demo, the [process](docs/process.md), the security [reviews](docs/reviews), the slices and the [decisions](docs/decisions) |

## Adding a feature

The events feature touches these files, and a new one follows the same path:

1. An entity in `src/Domain`, its mapping and set in `src/Infrastructure/App`, and the least the API
   needs on its table in `AppGrants`.
2. A migration: `dotnet ef migrations add <Name> --project src/Infrastructure`.
3. Endpoints and contracts in `src/Api/App`. Name the roles each accepts with `AllowRoles`: without it,
   only the admin may call it. A request may carry 64 KB. An upload needs more, and raises that for its own
   endpoint, as `src/Api/RequestSize.cs` shows.
4. `dotnet build src/Api`, then `npm run gen:api` in `web`. Commit both generated files.
5. A component in `web/src/components`, and its place in `web/src/App.tsx`.
6. Sample rows in `src/Infrastructure/App/AppSampleData.cs`.
7. Tests. Some lists are exact on purpose, and fail until the new table or endpoint is added to
   them: the API's privileges, the endpoint allow-list, each endpoint's roles and the rows the backup
   drill seeds.

**The page's words about Slipway** show under `aspire run` and in a demo, and never in a deployed app of
your own. To remove them, delete `StarterKit.tsx` and `StarterKit.css` in `web/src/components`. Then
`npm run build` in `web` names each file that still uses them.

## Running it

Needs the .NET 10 SDK, Docker, Node 24, and the Aspire CLI **at the version of the `Aspire.*`
packages**, 17.0.2 (`dotnet tool install -g Aspire.Cli --version 17.0.2`, or `dotnet tool update`
with the same arguments). The CLI supplies DCP and the dashboard to the AppHost and the E2E tests,
so a different version runs a different orchestrator.

```sh
aspire run                     # the whole stack; the dashboard link is printed
dotnet test --solution Slipway.slnx   # every layer, including the browser tests
```

`aspire run` keeps its data in the Docker volume `slipway-dev-run-pgdata`. Tests never mount
it: the integration tests and the E2E each start a throwaway Postgres.

**Sample data.** Start the run copy with the `SampleData` setting:

```sh
SampleData=seed aspire run     # adds sample events, if there are none yet
SampleData=reset aspire run    # DELETES every event, yours included, and adds the sample ones
```

In PowerShell, set `$env:SampleData = "seed"` first, and remove it afterward. A reset keeps the owner,
the passkeys and the audit log. Only the `Development` and `Demo` environments may hold sample data.
Anywhere else, the Migrator refuses and the API does not start
([decision 3](docs/decisions/0003-environments.md)). A demo is seeded without being asked.

**Trying it as a demo.** This starts the app as a public visitor meets it, with sample events and an
"Explore the demo" button instead of set-up:

```sh
Demo=true aspire run
```

In PowerShell, set `$env:Demo = "true"` first, and remove it afterward. It uses a throwaway database, never
the run copy's, and everything in it goes when it stops. It shares the run copy's cookies, so you will have
to sign in to that one again. A visitor only looks, until they [confirm an email
address](docs/decisions/0012-demo-guests.md). The link for that arrives in the local mailbox.

**From an editor.** Both ways of running are in the run menu, with the debugger attached:

| | Development | Demo |
|---|---|---|
| VS Code, with the Aspire extension | "Aspire: run in development mode" | "Aspire: run in demo mode" |
| Visual Studio, with `AppHost` as the startup project | `https` | `demo` |

**Deploying locally with Docker Compose.** One command builds the images, writes the compose
file, and starts it:

```sh
aspire deploy -o aspire-output
```

**Building the images only.** This builds the same images and starts nothing. The second command runs them
together as a hosted demo would, visits it, and cleans up. CI does both for every pull request:

```sh
aspire do build
python3 scripts/check_images.py
```

**Whose container is it?** Docker Desktop shows every container under a heading that names the app:

| Heading | What it is |
|---|---|
| `aspire-slipway-…` | The deployed copy. The code at the end stands for the folder it was deployed from |
| `slipway-run` | The database and the mailbox of `aspire run` |
| `slipway-demo` | The database and the mailbox of a demo run |
| `slipway-check-…`, `slipway-test…` | Tests, which remove their own. A few use random names |

**Deploy one app at a time.** Aspire names the images `api` and `migrator` in every app built this
way. Each deploy tags its own copy, so deployed apps do not affect each other, but two deploys
running at once could pick up each other's image.

The API is then at <http://localhost:8090>, on **loopback only**. Postgres is not published
at all. To stop the stack and start it again later from the same generated files, use plain
Compose:

```sh
docker compose -p <project> -f aspire-output/docker-compose.yaml --env-file aspire-output/.env.Production down
docker compose -p <project> -f aspire-output/docker-compose.yaml --env-file aspire-output/.env.Production up -d
```

`<project>` is the `aspire-slipway-…` name shown by `docker ps`. The terminal and VS Code's
"Aspire: deploy to local Docker Compose" both deploy as `Production`. **Keep to that one
environment.** Aspire generates separate passwords for each, and the database accepts only the ones
it was created with. After a deploy as another, the Migrator is refused and the API does not start.
The data is safe: the `up -d` above, with `.env.Production`, brings the stack back.

Every override the deployment needs is in the app model
([`src/AppHost/AppHost.cs`](src/AppHost/AppHost.cs)), not in a separate file:

- loopback binding;
- a Postgres healthcheck;
- the Migrator waiting for the healthcheck;
- no dashboard;
- restart policies;
- memory limits: 512M for the API and 256M for Postgres;
- read-only containers that can gain no privileges. A service that must write somewhere, or needs a privilege,
  names it in its `Restrict` call.

So the generated file is complete on its own. `aspire-output/` is git-ignored as a
directory, because the `.env.Production` file there holds the generated database password. Never commit
it. [`deploy/.env.example`](deploy/.env.example) lists the keys.

**Signing in.** Every page and endpoint but the health check needs a session.

- **The first run asks for a setup code.** Open the app as **`http://localhost`**, not
  `127.0.0.1`: passkeys only work at `localhost`.
  - Deployed, the code is `SETUP_CODE` in `aspire-output/.env.Production`.
  - Under `aspire run`, it is the `setup-code` parameter on the dashboard.

  Enter the code, then a user name, then create a passkey. A code works for **one**
  enrollment, ever.
- **Whoever enrolls is the admin**, who also sees recent sign-ins and how many
  requests were refused ([decision 8](docs/decisions/0008-learning-of-an-attack.md)). A visitor to
  a demo only looks, and a guest who confirmed an address may change events. Everybody else is a member ([decision 4](docs/decisions/0004-roles.md)).
- **To let somebody in**, invite their email address under **Invite people**. They join from the link, which works once, for 7 days
  ([decision 11](docs/decisions/0011-joining-by-invitation.md)). This needs a copy that sends email.
- **Your email addresses** are on the page once the app can send email. Adding or removing one asks for your passkey, and one
  counts only after you open its link and press the button. They are the way back in when a passkey is lost.
- **Your passkeys** are on the page too. Add one for each device that does not share them, and name it. Removing one asks for a
  passkey, and signs you out in every other browser.
- **Lost every passkey?** Choose **I lost my passkey** on the sign-in page, and make a new one from the link that arrives. This needs
  a confirmed address and a copy that sends email. Without them, use `reset-owner`, below. An app can turn this off for its
  admins ([decision 10](docs/decisions/0010-way-back-in.md)).
- **The two copies are separate.** Each has its own owner, passkey and cookies, so you can be
  signed in to both. A browser may offer every `localhost` passkey at once, so name each after
  its copy: `slipway-dev-run` or `slipway-dev-deployed`.
- **Sessions last 7 days after you last use the app, and 30 days at most.** They survive a redeploy and
  `docker compose … restart api`, because the key ring that signs them is on its own volume,
  `slipway-dev-deployed-keys`.
- **`docker compose … down -v` destroys both volumes.** You lose the data, the key ring and
  the owner. Every session ends, and enrollment opens again, for a code not used before.
  [Back up](#backup-and-restore) first.
- **The compose project's name** comes from `aspire deploy`: `aspire-slipway-` and a hash of
  the AppHost's path. Move the repository and the next deploy is a new project, with new
  volumes and an empty database. A `docker compose -p <name>` run by hand uses the name you
  give it.

**Sending email.** Under `aspire run`, every email goes to a local mailbox and none leaves your machine. Open `mailbox`
on the dashboard to read them.

A deployed copy sends no email until you name a mail server. Nearly any provider will do, because the app speaks plain
SMTP. The settings live in the AppHost's user secrets, outside the repository:

```sh
cd src/AppHost
dotnet user-secrets set Email:Host smtp.example.com
dotnet user-secrets set Email:From app@example.com       # an address the provider lets you send from
dotnet user-secrets set Email:UserName the-user-name
dotnet user-secrets set Email:Password the-password
```

- The port is 587, with encryption that the app insists on (STARTTLS). For a provider that uses port 465, also set
  `Email:Port` to `465` and `Email:Security` to `Tls`.
- Deploy again, then send yourself a test. It says whether the server took the email:

```sh
docker compose -p <project> -f aspire-output/docker-compose.yaml --env-file aspire-output/.env.Production run --rm api test-email you@example.com
```

[Decision 9](docs/decisions/0009-sending-email.md) says why it works this way.

**Recovering, from the host.** Both commands run in a throwaway container, need no browser,
and are written to the audit log:

```sh
# A session you do not trust (a copied cookie): every browser must sign in again.
docker compose -p <project> -f aspire-output/docker-compose.yaml --env-file aspire-output/.env.Production run --rm api revoke-sessions
# No other way back in: removes every admin and their passkeys, and opens enrollment again.
docker compose -p <project> -f aspire-output/docker-compose.yaml --env-file aspire-output/.env.Production run --rm api reset-owner
```

After `reset-owner`, enrollment needs a setup code that has never been used. **A redeploy does
not give you one.** `aspire deploy` keeps the code it generated in its deployment state,
`~/.aspire/deployments/<hash>/`, and writes the same one every time. An explicit
`Parameters__setup-code` does not override it either. Instead, put a new value in `SETUP_CODE`
in `aspire-output/.env.Production`: 29 lower-case letters, without `i`, `l` or `o`. Then
recreate the API:

```sh
docker compose -p <project> -f aspire-output/docker-compose.yaml --env-file aspire-output/.env.Production up -d api
```

The next `aspire deploy` writes the old, spent code back. That is harmless, since a spent code
cannot enroll anyone, but enroll before you redeploy. **Never use `aspire deploy --clear-cache`
on a stack with data.** It regenerates every parameter, the database password among them, and
the existing volume only accepts the password it was created with.

**Database logins.** The database has two logins, each holding only what it
uses:

| Login | Used by | Its password, in `aspire-output/.env.Production` |
|---|---|---|
| `postgres` | the Migrator, and the backup and restore commands. It owns every table, view and function | `POSTGRES_PASSWORD` |
| `slipway_api` | the API and the two host commands. It owns nothing, and holds the grants listed in `DatabaseLogins.cs` and `App/AppModel.cs` | `API_DB_PASSWORD` |

- **The Migrator makes and repairs the API's login on every run**, whether or not a
  migration is pending. It creates it if missing, resets its attributes and grants,
  and sets its password from the `.env` file. So a changed password takes effect on the Migrator's next run.
- **Its password is generated once and kept** in the deployment state, as `postgres`'s is. Every `aspire deploy` writes the same values.
- **If the API cannot connect** (its log says `28P01`, password authentication failed),
  run the Migrator again, then restart the API. The Migrator sets the password to the
  value in the `.env` file:

  ```sh
  docker compose -p <project> -f aspire-output/docker-compose.yaml --env-file aspire-output/.env.Production up -d --force-recreate migrator api
  ```

- **A backup carries no logins.** After a [restore](#backup-and-restore), the Migrator makes the
  API's again, on top of the restored data.

**Logs** are in `docker logs <api container>`. They are kept by Docker's `local` log driver
(about 100 MB per container), and are lost when the container is recreated. The request lines
that would carry a URL's query string are switched off in code, so a secret pasted into a URL
is not written down.

## Backup and restore

One command writes one encrypted file, holding the database and the key ring. Restoring it
takes two: `restore`, then the start. The commands are services of the deployed stack that
neither `up` nor `aspire deploy` ever starts.

**The backup file is a credential.** Once decrypted it holds the keys that sign sessions, so
whoever opens it can sign in as the owner. A stolen file can be attacked offline for ever, and
only the passphrase protects it.

- Use **six or more words picked at random** (diceware), not a phrase you made up.
- Keep them in a password manager, away from the file. **Lose the passphrase and the backup is
  lost.**
- Keep the files **outside the repository**, in a directory of their own, and copy them off this
  machine: a backup on the same disk goes with the disk.

### Back up

With the stack running. `<dir>` is the full path of an existing directory:

```sh
docker compose -p <project> -f aspire-output/docker-compose.yaml --env-file aspire-output/.env.Production run --rm -e BACKUP_OWNER="$(id -u):$(id -g)" -v "<dir>:/backups" backup
```

It asks for the passphrase twice, and ends with `backup: wrote <file>`. No file is left if it
fails.

- **PowerShell:** leave out `-e BACKUP_OWNER=…`. On Docker Desktop, the permissions of the
  folder are what protect the file.
- **Git Bash:** run `export MSYS_NO_PATHCONV=1` first. Otherwise it rewrites `/backups`, and the
  command refuses, saying `/backups is not a mount`.
- **Without a terminal:** put the passphrase on one line of a plain-text file and add
  `-v "<passphrase file>:/run/passphrase:ro"`. Both commands take it. Windows line endings are
  accepted.
- The four warnings that a config's `mode is not supported` are harmless.

**When:**

- before a deploy that applies a migration, but **never during a deploy**: each can block the
  other, and the backup then fails;
- before `down -v`. It is the one routine command that destroys data.

### Restore, on the same machine

`<file>` is a name in `<dir>`, not a path. A restore refuses a stack that already holds data.
**Back up first if there is anything to keep**, then:

```sh
docker compose -p <project> -f aspire-output/docker-compose.yaml --env-file aspire-output/.env.Production down -v
docker compose -p <project> -f aspire-output/docker-compose.yaml --env-file aspire-output/.env.Production run --rm -v "<dir>:/backups" restore <file>
docker compose -p <project> -f aspire-output/docker-compose.yaml --env-file aspire-output/.env.Production up -d
```

### Restore, on a new machine

The repository and the backup are enough. You do not need the old passwords or a setup code.

1. Write the deployment's files and build the images, **starting nothing**. A full deploy would
   make an empty database, which the restore refuses:

   ```sh
   aspire do prepare-slipway -o aspire-output
   ```

2. Find `<project>`: `aspire-slipway-` and the first eight characters, in lower case, of the
   newest folder in `~/.aspire/deployments/`.
3. Restore, then deploy. Here it is `aspire deploy` and not `up -d`, because only the deploy gives
   the images the names the `.env` file uses:

   ```sh
   docker compose -p <project> -f aspire-output/docker-compose.yaml --env-file aspire-output/.env.Production run --rm -v "<dir>:/backups" restore <file>
   aspire deploy -o aspire-output
   ```

### After a restore

The Migrator puts back the API's login and its grants, with this machine's password, and applies
any migration newer than the backup. Sessions and passkeys are as they were **when the backup was
taken**, so:

- run [`revoke-sessions`](#running-it) if you signed out or revoked sessions since;
- run `reset-owner` if you lost a passkey since, because it works again.

### If a restore fails

**Do not start the stack.** That would create a new, empty application. The message names the
step and the reason. Then:

- run the restore again with a good file or the right passphrase. Nothing needs removing;
- if it says key files are there, or that the database exists, run `down -v` first, provided
  nothing in that stack is worth keeping;
- if the **Migrator** refuses a migration it does not know, the backup is from newer code: check
  out the matching commit, and deploy;
- if it says the work directory is too small, raise `WorkSize` in
  [`src/AppHost/BackupSettings.cs`](src/AppHost/BackupSettings.cs) and deploy. It is 64 MB of
  memory, and must be at least twice the backup file.

## Before you commit anything

```sh
./scripts/install-hooks.sh
```

This sets `core.hooksPath` so the hygiene scanner runs before every commit.
**It is local, untracked config — `git clone` does not set it, so run it after
every fresh clone.** The same scanner runs in CI on every push and every branch,
but that is *detection*: once a commit reaches a public repository, rewriting
history does not remove it. GitHub keeps the objects reachable by SHA, in clones
and forks, and through any pull request that references them. The hook is the last
point at which prevention is still possible.

To audit the whole tree rather than a diff:

```sh
python3 scripts/hygiene.py --all
```

False positives are expected. Add the path to `ALLOWLIST` in `scripts/hygiene.py`
with a reason. Never wildcard it.

## Security checks

[SECURITY.md](SECURITY.md) says how to report a problem, and [the threat model](docs/threat-model.md) what is defended
and how each defense is proved. These run on every pull request, and anybody with Docker can run
them:

```sh
python3 scripts/security.py    # leaked secrets, packages with known flaws, unsafe workflows
```

A package with a serious known flaw blocks merging once it has a fix. To let one through for a while, give a reason and
an end date in [`osv-scanner.toml`](osv-scanner.toml). .NET's own security rules are errors in the build.

**A new project starts without GitHub's protections**, because they are settings and not files. With the
[GitHub CLI](https://cli.github.com/) signed in, and after the workflows have run once:

```sh
python3 scripts/github_protections.py            # says what is missing
python3 scripts/github_protections.py --apply    # turns it on
```

**A private repository has fewer of them.** GitHub does not scan it for secrets or with CodeQL. The free plan does not
stop a merge while a check fails, so somebody has to look, and no personal plan can hold a deployment for an approval.
The checks above still run. An app that holds other people's data should have a paid plan, or public code.

## License

[MIT](LICENSE)
