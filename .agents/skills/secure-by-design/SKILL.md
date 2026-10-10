---
name: secure-by-design
description: Review and implement security controls for Dictatia features, APIs, uploads, authentication, data ownership, AI integrations and deployment; use on any security-sensitive change.
---

# Security by Design
1. Read `SPECS.md` security section and identify assets, entry points, trust boundaries, abuse cases and data retention implications.
2. Map relevant threats to current OWASP Web Top 10, API Top 10, ASVS and LLM Top 10; do not claim certification or compliance from a checklist alone.
3. Require server-side authentication, active single-workspace membership, role checks and token scopes for every protected endpoint, including AI jobs and file downloads. Test shared-record access, inactive users, Member/Admin boundaries and ID-based authorization.
4. Validate inputs and uploaded media server-side: allowlisted types, actual content, bounded size/duration, randomized storage path outside webroot and safe decoding.
5. Protect cookies with CSRF defenses when applicable, secure transport, rate limiting, secrets injection and least-privilege database credentials. Redact audio, transcripts, PII and tokens from logs.
6. Treat all transcriptions, retrieval results and LLM outputs as hostile data. Require schema validation and human confirmation; block untrusted tool commands and retrieval outside the actor's authorized workspace and role.
7. Add at least one automated abuse test per changed attack surface and record residual risk. Reject unnecessary dependencies and controls that add complexity without mitigating a real threat.
**Output:** threat summary, controls applied, tests run, residual risks and relevant OWASP categories.
