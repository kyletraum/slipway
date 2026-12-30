# Nothing builds this. It is here for Dependabot, which reads a version from a Dockerfile and not from C#, and so
# opens a pull request when PostgreSQL has a newer release. The version in use is in src/AppHost/PostgresImage.cs,
# with a copy of its digest in deploy/azure/demo.bicep. A test fails until all three agree.
FROM postgres:18.7@sha256:6ffe8a1f493d046f17c6ba72238347d9b9c63bf90d1dd385ecee394942eaf8bc
