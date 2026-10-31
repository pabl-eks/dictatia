# ADR-010: Temporary Device Audio for Offline Capture

- **Status:** Accepted decision; MVP-012.4 implementation planned
- **Date:** 2026-10-31

## Context

ADR-006/007 keep server audio private and do not cache or persist its bytes in
browser storage. The MVP now also requires recording when the device has no
network connection. Pending captured audio needs a narrowly defined local
exception so a user can send it later without deleting the only copy before
the server has accepted it. Browser storage is not guaranteed durable.

## Decision

- MVP-012.4 may store bounded *pending captured audio only* in IndexedDB,
  associated with the signed-in user and application origin. Expose clear
  device-only, uploading and server-persisted states, and a manual send action
  when connectivity returns. Reuse the existing authenticated Recordings
  upload, media validation and scoped idempotency boundary.
- Retain the local blob and stable retry identity until an unambiguous server
  acknowledgement confirms persistence. A failed request or uncertain network
  response leaves the item available for retry; equivalent retries must not
  create duplicate server clips. Only then may the local copy be removed.
- Do not display one user's pending recordings to a different signed-in user.
  Bound local count/size, handle quota and eviction as visible errors, and
  explain the residual risk of browser deletion or shared-device access. Do
  not store credentials, CRM drafts, server-downloaded audio or private-note
  content in IndexedDB under this exception.
- No Background Sync, automatic background upload, full CRM offline mode,
  bidirectional synchronization or native packaging is introduced by this
  decision.

## Alternatives considered

- **Memory-only pending blobs:** rejected because browser closure loses an
  offline recording.
- **Service Worker Background Sync:** deferred because manual upload meets the
  approved requirement without support and lifecycle complexity.
- **Native encrypted storage or full offline database:** deferred until a
  separate product and device-security need justifies it.

## Consequences

Offline capture introduces a deliberate, narrow exception to ADR-006's
browser-storage rule, without changing server audio ownership. Frontend tests
must cover offline capture, reconnect, upload acknowledgement, uncertain
responses, quota/eviction, browser restart and user switching. The UI must
state that device-only audio has not been backed up by the server and may be
lost if the browser removes its storage. No implementation is authorized by
this ADR alone.
