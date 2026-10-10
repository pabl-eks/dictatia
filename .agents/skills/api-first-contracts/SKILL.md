---
name: api-first-contracts
description: Design, implement and review Dictatia API-first REST contracts, OpenAPI schemas and external integrations. Use for any endpoint, DTO, authentication token, webhook, API compatibility, SDK or integration-related change.
---

# API-first delivery
1. Read `SPECS.md` API-first rules and the existing `contracts/openapi/dictatia-v1.yaml`.
2. Propose the smallest contract change before writing implementation code: path, method, operationId, scopes, schemas, status codes, errors, pagination and examples.
3. Preserve v1 compatibility. Do not silently rename fields, change requiredness or reinterpret existing values. Document intentional breaking changes.
4. Implement in the relevant modular-monolith module; keep transport DTOs separate from domain models and put authorization on the server. The web UI uses the same documented API.
5. Validate active workspace membership, object access, Admin-only operations, least-privilege token scopes, payload bounds and sensitive-data exposure; never leak secrets or recordings through list endpoints.
6. Use Problem Details for errors; idempotency keys for retry-sensitive operations; stable pagination ordering. For long AI work, expose job resources and explicit user confirmation.
7. Add contract validation, integration and negative authorization tests; run checks and report exact results.
8. Update API examples and integration documentation. Avoid adding GraphQL, an API gateway, event bus, SDKs or OAuth server without a demonstrated requirement.

## Completion checklist
- OpenAPI contract and runtime match; endpoints documented and versioned.
- External API token client can complete the workflow without UI-specific APIs.
- Shared-record collaboration, inactive users, role/scope denials, malformed payloads, duplicate retries and expiration/revocation are tested.
- No breaking changes or undocumented security regressions.
