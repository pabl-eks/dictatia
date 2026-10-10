---
name: modular-clean-architecture
description: Design and implement Dictatia backend vertical slices in a modular monolith with Clean Architecture boundaries; use when adding modules, endpoints, persistence or cross-module integrations.
---

# Modular Clean Architecture
1. Read `SPECS.md`; choose the smallest domain slice and its owning module before creating code.
2. Keep dependencies inward: HTTP composition -> application use cases -> domain; infrastructure implements outward-facing ports. Domain must not depend on EF, ASP.NET or vendor SDKs.
3. Keep module ownership explicit. No direct cross-module table access; expose a narrow application contract only when a real cross-module use case exists.
4. Prefer folders and internal classes over many assemblies until build-time enforcement is needed. Avoid generic repository, mediator/event bus and distributed transaction scaffolding.
5. Define use-case input/output, validation, authorization, transaction boundary and failure semantics. Implement API and persistence adapters only after domain rules are clear.
6. Use EF Core directly in infrastructure/application as appropriate without leaking persistence into domain; parameterize queries and enforce active membership, role and token-scope authorization without treating record creators as exclusive owners.
7. Add unit, integration and architecture tests for the slice; update API contracts and module documentation.
**Output:** module ownership, dependency sketch, files changed, tests and explanation for any new abstraction.
