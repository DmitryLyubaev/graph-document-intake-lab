# Claude answer implementation plan

**Goal** Add a single optional model answer over the existing authorized price lookup.

**Architecture** The CLI opts in to a short-lived Messages API adapter. `PriceQuery` runs the grant-filtered lookup first, restricts model evidence to the synthetic fixture, and owns the source link and fallback. `ClaudePriceClient` sends a typed evidence record and checks the returned ID and facts.

**Stack** .NET 10, HttpClient, System.Text.Json, PostgreSQL, Docker Compose and xUnit.

**Design** See [Optional Claude answer](../specs/2026-12-07-claude-answer-design.md).

1. Add scripted HTTP tests for the evidence projection, exact matching, unexpected response blocks, and unavailable service.
2. Add PostgreSQL-backed query tests for the default path, authorized and forbidden results, fallback, and synthetic fixture boundary.
3. Implement the adapter and explicit CLI flag. Document local configuration and run the full offline workflow.
