# 1. App-specific names come from one file

2026-12-26

**Decision.** The database, logins, volumes, cookies and key ring take their names from
`src/Naming/AppNames.cs`, and all of them start with one short slug. A test fails if another source
file writes the slug in a string.

**Reason.** Two apps from this platform must run on one machine. A shared volume name would attach
one to the other's database, and browsers share `localhost` cookies across ports.

**Limits.** Namespaces, the solution's file name and `Directory.Build.props` still repeat the name,
because the compiler needs it there. `dotnet new` will replace those as text.

**What would change it.** Needing two copies of the same app on one machine. The names would then
have to come from configuration.
