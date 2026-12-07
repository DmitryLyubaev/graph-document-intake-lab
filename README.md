# Graph document intake lab

A .NET 10 CLI reads a synthetic price notice from a mailbox, files the PDF in a simulated SharePoint library and stores the extracted price in PostgreSQL. A lookup returns the amount, effective date and a link to page 1. The Microsoft Graph SDK sends real HTTP requests to the local Graph double.

## One-minute walkthrough

From a fresh checkout with Docker and Docker Compose available, run the following commands.

```sh
docker compose up -d --build --wait db graph
docker compose run --rm cli demo
docker compose run --rm tests
```

On Windows with Docker available only in WSL, run the same commands from the checkout inside WSL. The first build pulls the base images and NuGet packages. The running demo uses the synthetic Compose database and local HTTP services without cloud credentials.

The CLI shows the valid notice recovered from an interrupted upload and the invalid notice rejected for an impossible calendar date. Replay reports that the valid notice was already indexed. Then the same query runs for two fixture identities.

```text
Query | reader | PX-1042
  A$12.40 effective 2027-01-01
  Source (page 1) http://127.0.0.1:8087/documents/notice-<digest>.pdf#page=1
Query | visitor | PX-1042
  No accessible notice.
```

Open the full source URL printed by the CLI to view the original PDF. The page fragment is `#page=1`. To repeat the commands individually, use the following.

```sh
docker compose run --rm cli ingest
docker compose run --rm cli query --as reader --product PX-1042
docker compose run --rm cli query --as visitor --product PX-1042
```

Compose persists the document and index across CLI runs. To see first-run recovery again, stop the current services with `docker compose down`, then add the same new project name, such as `-p graph-intake-fresh`, after `docker compose` in each walkthrough command.

## How it works

- The adapter scans one fixture folder through Microsoft Graph SDK message and attachment requests. It downloads the original attachment bytes and extracts the product code, AUD amount and ISO date from a supported one-page layout.
- The attachment's SHA-256 digest supplies the destination filename and PostgreSQL primary key. The upload requests create-only behavior so a competing write cannot be silently replaced. After an upload timeout, the CLI checks the destination before retrying. If a file exists, it verifies the bytes before indexing its source URL.
- The lookup joins the indexed notices to synthetic library grants before returning a result. The `--as` flag selects a fixture identity. The PDF viewer is loopback-only and models citation navigation. Tenant authentication and SharePoint access checks belong to a future live smoke test.

## Optional Claude answer

The offline lookup is the default. The `--answer claude` flag requests a one-sentence answer only for a caller with access to the bundled synthetic notice. An authorized result for that exact fixture supplies five fields to the Claude Messages API. The product code, currency, amount, effective date and request-local evidence ID are sent as JSON. The PDF, source URL and caller identity stay in the lab.

The CLI checks the returned ID and facts against the PostgreSQL result before rendering the answer and its original page link. An unavailable service, missing configuration or invalid answer falls back to the offline result. A caller with no accessible notice triggers zero model requests.

To opt in to a live request later, set `ANTHROPIC_API_KEY` in the host environment and set `ANTHROPIC_MODEL` to a model that supports structured outputs. Run the normal walkthrough to seed the fixture, then pass those environment variables into the one-off Compose container.

```sh
docker compose run --rm -e ANTHROPIC_API_KEY -e ANTHROPIC_MODEL cli query --as reader --product PX-1042 --answer claude
```

The GitHub Actions suite uses scripted Claude responses and no API key. Live Claude and Microsoft 365 tests are deferred.

## Acceptance coverage

| Check | Evidence from the local test suite |
| --- | --- |
| Valid notice and replay | One document and one PostgreSQL record after both passes |
| Interrupted upload before saving | A destination GET between the two PUT requests |
| Interrupted upload after saving | One PUT, then destination and content GETs to verify and reuse the saved bytes |
| Different bytes before or during upload | Failure with the existing file preserved and no searchable record |
| Invalid notice and exact lookup | Invalid calendar date rejected. Valid amount is A$12.40 effective 2027-01-01 |
| Access and citation | The reader gets page 1 and downloads a byte-for-byte copy. Visitor and missing-product lookups return no rows |

GitHub Actions builds the Compose image, starts PostgreSQL and the HTTP double, runs xUnit, and runs the CLI walkthrough. The offline checks exercise message listing, attachment listing and download, destination lookup, file upload and stored-file download through the SDK. Live Microsoft 365 testing is deferred.
