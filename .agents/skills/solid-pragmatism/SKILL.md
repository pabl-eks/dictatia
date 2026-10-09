---
name: solid-pragmatism
description: Review Dictatia code for pragmatic SOLID principles and minimal design; use during implementation, refactoring and code review to avoid speculative abstractions and unnecessary complexity.
---

# SOLID Without Overengineering
1. Start from a concrete use case, not from patterns. Prefer simple cohesive classes/functions and readable code.
2. SRP: split when responsibilities change for independent reasons; avoid one class per trivial operation.
3. OCP/DIP: introduce an interface at an actual external boundary (LLM, transcription, clock, storage) or where a second implementation/test seam exists; do not interface every service.
4. LSP/ISP: keep contracts small, consistent and substitutable; avoid giant provider interfaces and mode flags.
5. Do not add CQRS frameworks, event buses, generic repositories, factories, base classes or microservices without a documented need.
6. Review proposed complexity: can the same requirement be met with fewer types, fewer dependencies and fewer moving parts? Prefer the smaller tested design.
7. Refactor only with characterization tests and evidence of duplicated business rules or real coupling.
**Output:** specific SOLID issues, simplest fix, avoided abstractions and test evidence.
