# Graph Document Intake Implementation Plan

**Goal** Ship a reproducible synthetic mailbox-to-document-to-citation walkthrough.

**Architecture** A .NET 10 CLI invokes a Graph SDK adapter and a PostgreSQL store. An HTTP double supplies Outlook attachment and SharePoint drive responses. The file path and searchable row use the attachment hash.

- Verify deterministic PDF field extraction and rejection against generated fixtures.
- Exercise Graph SDK requests and PostgreSQL writes through replay and interrupted upload tests.
- Implement the CLI, library-grant query, and the Docker Compose walkthrough.
- Run the fixture tests and demo from a clean checkout and verify private GitHub delivery.
