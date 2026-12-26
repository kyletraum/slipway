# Slipway

A starter kit for small web apps: .NET Aspire, PostgreSQL and React, with sign-in, backups,
tests and deployment already in place. A slipway is the ramp a ship is launched from.

**Status: early.** The platform is being extracted from an existing app, where it was built and
tested. So far this repository has the build, the checks and the app's names. There is nothing to
run yet.

| Document | What it covers |
|---|---|
| [Brief](docs/brief.md) | Who this is for, what it must do, and when v1 is finished |
| [Process](docs/process.md) | How work is planned, built and closed |
| [Slice 01](docs/slices/01-extract-the-platform.md) | Extract the platform under its own name |
| [Slice 02](docs/slices/02-azure-spike.md) | Test the on-demand hosting design on Azure |
| [Decisions](docs/decisions) | Choices that outlast the work that made them |

## Building it

You need the .NET 10 SDK (10.0.116 or later) and Python 3.

```bash
sh scripts/install-hooks.sh
```

```bash
dotnet test --solution Slipway.slnx
```

The first command installs a pre-commit hook that refuses secrets and personal data.

## License

[MIT](LICENSE)
