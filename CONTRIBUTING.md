# Contributing to Dictatia

Thank you for helping improve Dictatia. Contributions should preserve the
project's shared-workspace model, API-first contracts, security boundaries and
human confirmation of AI-proposed CRM changes.

## Before opening an issue or change

- Search existing issues and documentation first.
- Describe the expected and actual behaviour, scope, environment and a
  minimal reproduction where applicable.
- Use fictional or redacted data. Do not include credentials, `.env` files,
  customer records, recordings, transcripts or other personal data.
- For a feature, state the smallest vertical slice, acceptance criteria and
  security or privacy impact.

Read `AGENTS.md`, `SPECS.md`, `ARCHITECTURE.md` and the applicable planning
documents before proposing a change. Respect the MVP/V1/V2 boundaries and
accepted ADRs.

## Branches and pull requests

Use a focused branch for one approved increment (for example,
`docs/legal-001-licensing`). Keep the diff reviewable and do not combine
unrelated refactoring, dependency upgrades or generated files.

A pull request should explain the scope and acceptance criteria, link the
relevant issue or decision, describe security and privacy implications, list
documentation or contract changes, and include the checks that were actually
run. Do not commit secrets, real personal data, recordings, build output or
local configuration.

## Code, API and documentation changes

- Review `contracts/openapi/dictatia-v1.yaml` before changing an endpoint and
  keep first-party and third-party clients on the same versioned contract.
- Preserve Clean Architecture dependency direction, module boundaries,
  object-level authorization, optimistic concurrency and attribution rules.
- Never let an AI output directly mutate persisted CRM data; an authorized
  user must review and confirm proposed changes.
- Update the affected specification, architecture record, README or OpenAPI
  contract when the change alters them. Do not introduce a framework, service,
  queue, abstraction or dependency without a demonstrated requirement.

## Validation

Run the smallest relevant checks and report their real results. Depending on
the change, the repository workflow uses commands such as:

```powershell
dotnet restore
dotnet build --no-restore --configuration Release
dotnet format --verify-no-changes
dotnet test --no-build --no-restore --configuration Release --logger trx

Push-Location .\src\frontend
npm ci
npm run lint
npm test -- --run
npm run build
Pop-Location
```

OpenAPI and Compose validation are also part of the repository workflow when
the change affects those artifacts. Documentation-only changes should at
least pass `git diff --check` and have every new link reviewed.

## Review and acceptance

Maintainers review correctness, scope, security, privacy, compatibility and
tests before accepting a contribution. Approval is not automatic; the
maintainer may request changes, defer the work or decline it when it conflicts
with the product scope or architectural decisions.

Unless a separate written agreement applies, an accepted contribution is
made available under the Apache License, Version 2.0 terms described in its
Section 5. Contributors retain their copyright; this project does not require
an automatic copyright assignment, CLA or DCO through this document.

## Security reports

Do not open a public issue for a suspected vulnerability or include
exploitable details, secrets or personal data in public discussions. Use
GitHub's private vulnerability reporting or Security Advisory mechanism if it
is enabled for this repository. If it is not enabled, request a private
maintainer channel before disclosing details publicly.

## Related policies

- [License](LICENSE)
- [Third-party notices](NOTICE)
- [Trademark policy](TRADEMARKS.md)
