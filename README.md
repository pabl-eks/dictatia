# Project Codename: Dictatia

> **A CRM that remembers for you.** Open-source, voice-first customer visit management with privacy-conscious AI.

**Status:** MVP-011 Real AI Provider, MVP-012 Editable AI Proposals & Human-Confirmed CRM Writes and MVP-012.1 Customer Resolution & Recording-Aware Activity Dates are `DONE`. MVP-012.2 Natural Language Queries, MVP-012.3 Home and Mobile Dashboard, MVP-012.4 Offline Audio, MVP-013 Shared Calendar and MVP-014 Map and Location Correction are `IN_REVIEW`. MVP-015.1 English/Spanish Localization and MVP-015.2 Demo Data are `DONE`; MVP-015.3 Release Readiness remains `PLANNED`. See the [backlog](docs/planning/BACKLOG.md) for increment status and accepted residual limitations. **Name:** provisional; trademark application pending in Spain. See [TRADEMARKS.md](TRADEMARKS.md) for permitted use.

## Why
Traditional CRMs require manual data entry after every customer interaction. Dictatia aims to capture a visit in seconds: dictate or upload audio, review a structured AI-generated summary, and save reliable follow-ups and customer context in a shared team workspace.

## Core principles
- **Collaborative by design:** each self-hosted instance is one shared CRM workspace with Admin and Member roles.
- **Voice-first, not voice-only:** manual entry always remains possible.
- **Human in control:** AI suggests; users approve before CRM changes.
- **Evidence-backed memory:** retain source references and distinguish facts from inferences.
- **Privacy-first and self-hostable:** explicit provider selection, owner-controlled note deletion and clear disclosure of external AI processing.
- **API-first by contract:** all product capabilities are accessible through a documented, versioned, secure public-facing API; the web UI consumes the same API as external clients.
- **Pragmatic engineering:** modular monolith, Clean Architecture boundaries, SOLID where useful, tests with each change; no premature microservices.

## Roadmap
| Phase | Scope |
| --- | --- |
| **MVP** | Atomic first-user bootstrap, invited team members, shared customers/contacts, visits/calls, manual activity entry, basic foreground dictation and uploaded audio, persistent AI jobs, structured visit extraction and approval, commitments, internal calendar, customer/visit map, Docker Compose deployment. |
| **V1** | In-app recording, robust asynchronous processing, tasks/reminders, calendar export/sync integrations, AI pre-visit briefing, improved audio retention controls. |
| **V2** | Hybrid SQL/vector customer memory with cited answers, change-over-time insights, opportunity suggestions, daily assistant, route optimization, optional offline/mobile improvements. |

See [SPECS.md](SPECS.md) for detailed requirements, acceptance criteria and phase boundaries.

## Intended stack
- **Frontend:** React, TypeScript, Vite, responsive PWA; Leaflet/OpenStreetMap and a calendar UI.
- **Backend:** ASP.NET Core (.NET 10), REST/OpenAPI 3.1, contract-first API design, modular monolith.
- **Data:** PostgreSQL; pgvector only when V2 semantic retrieval is implemented.
- **AI:** one explicitly configured OpenAI transcription/extraction adapter for MVP-011; deterministic fake providers remain the development and test default.
- **Deployment:** Docker Compose, no Kubernetes requirement.

## Example workflow
1. Record a Private Note or upload a supported audio clip.
2. Process it and receive a transcript plus an editable, owner-private proposal.
3. Review and edit the proposal, select an existing Customer and Contacts, and explicitly confirm the records to create.
4. Save the confirmed Activity and selected Commitments to the shared workspace and view them on the customer timeline, calendar and map.

Admins can permanently delete a Commitment, including one already completed or
cancelled. The operation uses the Commitment ETag, preserves its Customer and
Activity records, and is unavailable to Members and Bearer integrations.

MVP-012 keeps extraction results and edits private until the owner confirms them. Confirmation creates one Activity and the selected Commitments in one transaction; it never creates or edits Customers or Contacts. Owners can explicitly reprocess terminal AI Jobs from the same saved clips; each run gets a separate job while prior results and proposals remain available. See the [MVP-012 plan](docs/planning/MVP-012-EDITABLE-AI-PROPOSALS.md) for date interpretation, deletion and privacy constraints.

MVP-012.1 is `DONE`. It extends the private review flow with an editable new-Customer draft and recording-aware Activity dates. Every new proposal receives an editable Activity date from exact audio evidence when possible, otherwise from file/recording/upload timestamps and finally the system date. Relative Commitment dates resolve from the proposed Activity date when their wording is coherent; “como tarde” boundaries and next-weekday phrases are preserved. The owner accepted remaining extraction and temporal-suggestion precision limitations for closure; users continue to review dates and records before confirmation.

MVP-015.1 adds a complete English (`en`) and Castilian Spanish (`es-ES`) interface selector, persistent account and invitation language preferences, localized invitation/verification/recovery email resources, and locale-aware date, number and country-name display. MVP-015.2 adds an Admin-confirmed fictional package to an empty workspace: two Customer groups with three Customers each, four ungrouped Customers, two Contacts and two Commitments per Customer, and 100 Activities with varied customer-specific visit/meeting scenarios and dates spread over several months around the seed day. Loading is one-time, atomic and idempotent. API fields, enum values, UTC timestamps, CRM text, transcripts and AI output remain unchanged. Deployment and release hardening remain planned work.

An approved, unnumbered experience completion package is being prepared before MVP-015.3: Conversational Home keeps visible history and bounded semantic context in authenticated-session memory. The intent provider receives the current question, compatible query context and up to five structured summaries, without earlier messages or CRM records. Login Experience reuses the existing authentication and localization flows. The package does not add chat persistence or a new MVP increment; MVP-015.3 remains Release Readiness.

MVP-012.2 provides bounded text and transient voice questions over authorized CRM data. Responses contain deterministic, typed CRM facts and links; conversations are not persisted, and record instructions never write directly. MVP-012.3 makes Home the authenticated landing page with open Commitments, recent Activities, owner-private draft proposals and the assistant query panel. MVP-012.4 keeps a bounded, owner-associated queue of captured audio in IndexedDB until a user-initiated upload is confirmed. The app must already be loaded to capture after connectivity drops; offline cold-start and background upload are not guaranteed. Browser storage may be evicted and owner-ID partitioning is not encryption from another person with access to the same browser profile. After an ambiguous upload exceeds the server's seven-day idempotency window, local audio is preserved and automatic resend is blocked to prevent duplicates.

The assistant uses `DICTATIA_ASSISTANT_QUERY_MAX_OUTPUT_TOKENS` with Docker Compose (default 2048, valid range 512 to 15000). For direct API hosting, set `AIProcessing__Provider__AssistantQueryMaxOutputTokens`. The budget is independent of transcription, notes and summaries.

## Repository layout
```text
contracts/openapi/           Authoritative versioned API contract
src/backend/Dictatia.Api/    ASP.NET Core composition root
src/frontend/                React + TypeScript + Vite shell
tests/                        Unit, integration and contract tests
deploy/compose.yaml          Local PostgreSQL, API and frontend stack
deploy/postgres/migrations/  Ordered foundation SQL migrations
.agents/skills/               Development agent skills
```

## Getting started
Prerequisites: .NET SDK 10, Node.js 24/npm 11 and Docker Desktop with Compose.

For a local stack, copy `.env.example` to `.env`, replace the development database password, and run. The explicit `--env-file` keeps the persisted PostgreSQL password and the API connection string aligned when the Compose file is under `deploy/`:

```powershell
docker compose --env-file .env -f deploy/compose.yaml up --build
```

The default Compose build trusts the public CA bundle and does not require any
machine-specific certificate. If Docker runs behind a corporate HTTPS proxy
that re-signs outbound TLS, export only the proxy's public root CA as a single
PEM certificate outside the repository and use the optional overlay:

```powershell
$env:DICTATIA_CORPORATE_CA_FILE = 'C:\path\to\corporate-root-ca.crt'
docker compose --env-file .env -f deploy/compose.yaml -f deploy/compose.corporate.yaml up --build
```

The overlay passes the CA as a BuildKit secret to the API and frontend builds;
the base Compose file remains portable for deployments outside the corporate
network. Do not export or commit a private key, `.pfx` file or a server
certificate. Keep the CA as one PEM/Base-64 X.509 certificate and validate it
through the organization's certificate-management process.

The frontend is available at `http://localhost:5173`; API liveness, readiness and the generated development contract are available at `/health/live`, `/health/ready` and `/openapi/v1.json`. On a fresh database the frontend exposes the one-time administrator bootstrap; after initialization it exposes browser login, administrative invitations and public email-OTP registration from the normal sign-in page. State-changing browser requests obtain a token from `/api/v1/auth/csrf` and send it in `X-CSRF-TOKEN`. Bootstrap is permanently closed after the singleton instance is initialized.

Invitations and password recovery require SMTP configuration in the deployment environment. The default Compose values keep email delivery disabled; set `DICTATIA_SMTP_ENABLED=true`, `DICTATIA_SMTP_HOST`, `DICTATIA_SMTP_PORT`, `DICTATIA_SMTP_SECURITY_MODE`, `DICTATIA_SMTP_USERNAME`, `DICTATIA_SMTP_PASSWORD` and `DICTATIA_EMAIL_FROM_ADDRESS` in `.env` or a secret mount before using email OTP flows. Invitation, registration OTP and password-recovery lifetime, attempt, interval and bounded rate-limit values are deployment-configurable through the `DICTATIA_INVITATION_*`, `DICTATIA_OTP_*` and `DICTATIA_PASSWORD_RECOVERY_*` variables documented in `.env.example`. Do not commit `.env` or real credentials.

AI jobs use fake providers by default. To enable OpenAI processing, set
`DICTATIA_AI_JOB_PROVIDER=OpenAI` and inject `DICTATIA_AI_JOB_API_KEY` through
the deployment's secret mechanism. Configure `DICTATIA_AI_JOB_REASONING_EFFORT`
as `none`, `minimal`, `low`, `medium`, `high`, `xhigh` or `max` when supported
by the selected model; leave it empty to omit the parameter for models without
reasoning support. Extraction output is capped at 15,000 tokens,
persisted extraction JSON at 256 KiB, and selected source audio at ten minutes
total per AI job by default; all three limits can be configured through the
variables in `.env.example`. This sends private recording audio and
transcript text to OpenAI; review the [MVP-011 provider and retention notes](docs/planning/MVP-011-REAL-AI-PROVIDER.md)
before enabling it. Automated tests use simulated HTTP responses and never call
the paid provider.

The MVP Compose stack applies EF Core migrations automatically for its single API instance and persists ASP.NET Core Data Protection keys in the `dictatia-data-protection-keys` volume. For a production deployment, place the stack behind HTTPS and protect the database and key volumes.

The API image includes the maintained Debian `ffmpeg` package for owner-authorized
on-demand MP3 downloads of private-note audio. The original audio remains in the
private volume; conversion uses temporary files, a 30-second timeout and a
two-request concurrency limit. Deployments may override `DICTATIA_FFMPEG_PATH`,
`DICTATIA_AUDIO_CONVERSION_TIMEOUT_SECONDS` and
`DICTATIA_AUDIO_CONVERSION_MAX_CONCURRENT` when operating under a compatible
runtime policy.

The internal Calendar is available at `/calendar`; it shows Activities and
optionally due-date Commitments, with compact cards and hover/touch previews.
The Customer and Visit map is available at `/maps`. The Customer layer uses the
coordinates of each Customer's explicitly primary address; Visit markers use
their saved Activity coordinates. The Customer map initially fits the matching
primary addresses, while existing records remain valid without coordinates.
The starter `.env.example` enables the public OpenStreetMap tile server for local
maps. An operator may configure `DICTATIA_MAP_TILE_URL` and
`DICTATIA_MAP_TILE_ATTRIBUTION` for a compatible HTTPS tile provider. Tile requests
are made directly by the browser and disclose its IP address and viewed map area;
they do not include Customer names, postal addresses, CRM IDs or notes. Public
OpenStreetMap tiles have no production capacity or availability guarantee and
must follow the [tile usage policy](https://operations.osmfoundation.org/policies/tiles/).

Customer address suggestions are optional and use Geoapify. Put the API key in
the server environment as `DICTATIA_GEOAPIFY_API_KEY` (Compose maps it to
`Geoapify__ApiKey`); never put it in a Vite variable or browser bundle. When a
user types an address, Dictatia sends only the partial address text and country
code to Geoapify. Selecting a suggestion fills the editable address and
coordinates; the ordinary Save action is still required. Suggestions are not
available without the key or during provider outages, and manual entry remains
available. Address requests are rate-limited, uncached and omitted from logs.

### Reverse proxy and client IP trust

Dictatia uses the effective client IP for bounded authentication and technical-integration rate limits. ASP.NET Core processes `X-Forwarded-For` and `X-Forwarded-Proto` only when the immediate connection is an explicitly trusted proxy. With no `ForwardedHeaders:KnownProxies` or `ForwardedHeaders:KnownNetworks` entries, forwarded headers are ignored and the connection's actual remote IP is used. This default prevents a client from forging `X-Forwarded-For` to evade limits.

Configure every proxy hop that can connect directly to the API. For a fixed proxy address, use `ForwardedHeaders:KnownProxies`; for a private proxy subnet, use `ForwardedHeaders:KnownNetworks` with CIDR notation. The middleware walks a multi-proxy `X-Forwarded-For` chain from the API outward, so all trusted hops must be represented and the network must not include untrusted clients. A broad network or an exposed API port lets callers control the rate-limit identity and can cause evasion or denial of service.

For example, a Docker Compose deployment with a reverse proxy on the private `172.20.0.0/16` network can pass the configuration as environment variables (the values are illustrative and must match the deployment network):

```yaml
services:
  api:
    environment:
      ForwardedHeaders__KnownNetworks__0: 172.20.0.0/16
      # Or list an exact proxy address instead:
      # ForwardedHeaders__KnownProxies__0: 172.20.0.10
```

Do not enable forwarded headers globally at an upstream proxy without restricting who can reach the API. Keep the API private behind the proxy, use HTTPS, and review the effective proxy addresses whenever the network topology changes.

To run checks without Compose:

```powershell
dotnet test .\Dictatia.slnx
Push-Location .\src\frontend
npm ci
npm run lint
npm test -- --run
npm run build
Pop-Location
```

## AI and privacy
Audio and transcripts can contain personal and commercially sensitive data. Cloud AI calls must be opt-in, documented and scoped to the selected provider. Never put credentials or raw transcripts in logs. Provide review, export, deletion and retention controls. Recording laws and GDPR obligations must be assessed by the deployer.

Access to CRM and AI data follows active workspace membership, role and the permissions of the technical integration credential when an external application is used. Record creators are retained for attribution, but do not exclusively own or hide shared customer information. AI-generated changes always require an authorized user to review and confirm them; integration credentials cannot perform that confirmation.

## Contributing
See [CONTRIBUTING.md](CONTRIBUTING.md) for the contribution workflow, validation expectations, security reporting guidance and licensing terms. Before implementing a feature, read `SPECS.md` and `AGENTS.md`.

## License, copyright and trademarks
The source code is licensed under the Apache License, Version 2.0 (`Apache-2.0`). See [LICENSE](LICENSE) for the full license text and [NOTICE](NOTICE) for project and applicable third-party attribution notices.

Copyright (c) 2026 Pablo Colón Simón for original Dictatia material in this repository, subject to third-party notices and contributions. Third-party components remain under their own licenses.

The source code is licensed under Apache License 2.0. The Dictatia name and branding are subject to a separate trademark policy.

See [TRADEMARKS.md](TRADEMARKS.md) for the current policy. The Dictatia trademark application is pending in Spain; this README does not claim a registered mark. See [CONTRIBUTING.md](CONTRIBUTING.md) for contribution terms.

## API-first integration strategy
Dictatia is **API-first**, not merely an application that happens to expose endpoints. All core workflows (customers, contacts, activities, visits, commitments, AI drafts and confirmation) must be usable by external clients without the web interface.

- Maintain an authoritative, reviewed **OpenAPI 3.1** contract under `contracts/openapi/`; generate and verify server/client artifacts against it.
- Publish stable, documented REST endpoints under `/api/v1`, with consistent pagination, filtering, errors (RFC 9457 Problem Details), UTC timestamps and explicit authorization.
- Provide machine-readable examples and a minimal integration guide. The PWA must use the same endpoints and permissions as third-party clients.
- Keep integrations optional: MVP-004 supports Admin-managed inbound `Integration` identities with multiple scoped, revocable and hashed `IntegrationCredential` records using `Authorization: Bearer`, in addition to interactive login. Credential lifetimes are mandatory, selected at creation between 1 and 1,825 days (365 by default), and cannot be changed; replacement is create, configure and revoke. The initial permission is `integration.self.read`, exposed by the contract-defined technical-identity verification endpoint; resource-specific permissions are introduced with their corresponding API increments. V1 introduces outbound webhooks and integration-oriented reliability.
- MVP-005.1 adds shared customer management endpoints, authenticated country reference data, optimistic concurrency and Admin-only physical customer deletion with a durable minimal audit. Technical credentials receive independent `customers.read` and `customers.write` scopes; write never implies read and Bearer credentials cannot delete customers. Customer creation requires an idempotency key and returns an opaque strong ETag; browser-cookie writes also require CSRF protection.
- Never expose AI provider credentials, private recordings or other users' data through integration APIs.

See `SPECS.md` for phase-specific API deliverables and compatibility rules.
