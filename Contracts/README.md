# Backend v1 / future UE C++ boundary

API 1.4 adds an opt-in temporary listen queue. `POST /api/raids/listen/reservations` uses the existing reservation request and response. `GET /api/raids/listen/current-match` reports `Waiting` or the persistent `Ready` assignment for exactly three players on the same map. The shared `matchId` identifies the group. Each reservation's `raidId` identifies the reservation used for lookup and cancellation. See [the listen match flow](../Server/Matching.ko.md).

The public API base is fixed at `/api` and the OpenAPI document is served at `/openapi.json`. Release/contract metadata versions and payload schema versions are independent of URL paths; adding server functionality must not require changing the client BaseUrl. Contract filenames retain their schema version.

API v1.2 adds `GET /api/players/me`: `profile`, `blackSite`, active/unclaimed `crafting`, the existing `inventory` snapshot, and `runtime`. `profile.experience` is a nonnegative int64 decimal string. Cosmetic fields are nullable asset identifiers. Login metadata describes the current token, not presence. Party/raid assignment and crafting execution/claim remain future server workflows. Reserved matchmaking does not imply an active raid. The client cannot upload progression or an aggregate snapshot. Existing login/inventory/reservation responses are unchanged. The functional UE client has not yet adopted this new aggregate endpoint.

`OpenApi/backend.v1.json` is the committed HTTP contract. `Server/tools/build_contract.py` generates it and the small runnable `Postman/lobby.postman_collection.json`. If DTOs change, update the generator and regenerate in the same change. `Definitions/inventory.v1.json` is the immutable server definition manifest. `TestVectors/placement.v1.json` is language-neutral input for both C# and future UE C++ tests.

`.gitattributes` enforces LF for Contracts files so SHA-256 definition versions stay identical across Windows/Linux checkouts.

M1 conventions:

- JSON camelCase is case-sensitive. Unknown request properties and integer enums are rejected.
- GUIDs use lowercase hyphenated UUID strings. DefinitionId and gameplay tags retain their original case and spelling.
- Revision is a positive decimal int64 **string**, scoped to the authenticated player's entire persistent inventory (`persistent:self`).
- Cells are integers. Grid origin is top-left, X right/Y down, index starts at 0. Occupancy is `[x,x+w) × [y,y+h)`; rotation swaps width and height.
- A Grid has containerId, gridIndex, cellPosition and rotated. Its slotTag is null. A slot has slotTag, null containerId, gridIndex=-1, (0,0) and rotated=false. Omitted slot position normalizes to (0,0).
- Only the server confirms state. The client sends intent, source, destination, expectedRevision and definitionVersion; never a complete replacement inventory.
- Source must match the stored location and rotation. The server checks the caller's container access, grid boundaries, item footprint and collision or equipment category and slot occupancy. A swap validates both resulting locations. Containers inside unequipped items cannot be edited.
- Same player/requestId + same canonical payload returns the original stored result. The same ID with a different payload is rejected. Records are durable and do not expire in M1.
- Status and HTTP errors are documented in OpenAPI. A transport-level malformed JSON 400 may have no body; 401/503 use ApiError. Valid commands (including rule rejections) use OperationResult. Lookup replays its original status, while a missing record is 404 ApiError.
- Apply the whole Delta once at baseRevision. `updatedItems` are full upserts. `containerChanges` update accessibility; `slotChanges` can clear a slot with null itemId. Resynchronize on a revision gap.
- A valid drop at its existing location is `200 Applied` with empty change arrays and identical base and new revisions. Treat it as success with no local state change.
- Merge removes the fully consumed source GUID and records a tombstone. Split generates one new GUID; retries return the same GUID.

C# Domain code is not directly shared with C++. Preserve this contract, manifest version and test vectors when implementing UE transport, preview and replication. UE UI should use one ItemManager interface while its transport changes between lobby HTTP and future raid RPC/replication.

The active server is DeltaForceServer; the active UE client is Before. Before adapts M1 snapshots with InventoryV1Json and supports reservation start/cancel/status. Client inventory command/delta transport and listen-server raid gameplay remain future work. Reserved does not lock inventory or imply a ready raid server. Entry commit, escrow, settlement, protected slots, durability gameplay and server-to-server authentication remain future work.

