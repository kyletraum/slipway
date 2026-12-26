# Slipway

A starter kit for small web apps, being extracted from an existing app. Read
`docs/brief.md` for the goal, `docs/process.md` for how work is done, and the current slice in
`docs/slices/`.

## Commands

```bash
dotnet build Slipway.slnx
dotnet test --solution Slipway.slnx
python3 -m unittest discover -s scripts   # tests for the scripts
python3 scripts/leftovers.py              # nothing left from the old app
sh scripts/install-hooks.sh               # once per clone
```

## Rules

- **Names:** anything specific to this app comes from `src/Naming/AppNames.cs`. Never write the
  name in another string.
- **Versions:** package versions go in `Directory.Packages.props`, and shared settings in
  `Directory.Build.props`. A project file holds only what is different about it.
- **Platform and app stay separate:** a new feature should not need edits throughout the platform.
- **Bringing code across:** keep the reason in a comment and drop the citation. Convert each test,
  or explain its removal in the pull request.
- **Tests:** see an important test fail before trusting it.
- **Never commit** secrets or personal data. Sample data is invented.
- **This repository is public.** Files, commits and pull requests never name the app the platform
  came from, or link to a Claude session or anything else a reader cannot open.
- **Ask Kyle first** before creating any cloud resource, with an estimated cost.
