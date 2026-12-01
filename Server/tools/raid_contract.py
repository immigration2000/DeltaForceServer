"""Listen development contracts. Invoked by build_contract.py; never hand-edit generated JSON."""
import json


def extend(schemas, paths, obj, ref, array, response):
    guid = {"type": "string", "format": "uuid"}
    string = {"type": "string"}
    boolean = {"type": "boolean"}
    date = {"type": "string", "format": "date-time"}
    revision = {"type": "string", "pattern": "^[1-9][0-9]*$"}
    outcome = {"type": "string", "enum": ["Pending", "Extracted", "Dead"]}
    schemas["RaidAction"] = obj({"requestId": guid})
    schemas["HostReadyRequest"] = obj({"requestId": guid, "address": {**string, "description": "Concrete IP address; never 0.0.0.0 or a URL"},
                                      "port": {"type": "integer", "minimum": 1, "maximum": 65535}})
    schemas["RaidCommitRequest"] = obj({"requestId": guid, "expectedRevision": revision, "definitionVersion": string})
    schemas["ConsumeTicketRequest"] = obj({"requestId": guid, "playerId": guid, "ticket": {**string, "minLength": 64, "maxLength": 64}})
    schemas["RaidReturnItem"] = obj({"itemId": guid, "definitionId": string, "quantity": {"type": "integer", "minimum": 1},
                                    "currentDurability": {"type": "number", "minimum": 0}, "location": ref("Location")})
    schemas["RaidOutcomeRequest"] = obj({"requestId": guid, "playerId": guid,
        "outcome": {"type": "string", "enum": ["Extracted", "Dead"]},
        "returnedItems": {**array(ref("RaidReturnItem")), "nullable": True, "maxItems": 512}}, ["requestId", "playerId", "outcome"])
    schemas["RaidMember"] = obj({"playerId": guid, "queueSequence": revision, "connected": boolean, "ready": boolean,
        "entryCommitted": boolean, "outcome": outcome, "isSpectating": boolean, "settled": boolean})
    schemas["RaidSession"] = obj({"raidId": guid, "matchId": guid, "squadId": guid, "hostPlayerId": guid, "mapId": string,
        "phase": {"type": "string", "enum": ["PreparingHost", "Connecting", "Running", "Finalizing", "Finished", "Cancelled"]},
        "deadline": date, "members": {**array(ref("RaidMember")), "minItems": 3, "maxItems": 3}})
    schemas["MatchStatus"] = obj({"status": {"type": "string", "enum": ["Idle", "Queued", "Matched"]},
        "reservation": {"allOf": [ref("RaidReservation")], "nullable": True},
        "assignment": {"allOf": [ref("RaidSession")], "nullable": True}})
    schemas["RaidConnection"] = obj({"raidId": guid, "serverType": {"type": "string", "enum": ["ListenDevelopment"]},
        "address": string, "port": {"type": "integer"}, "entryTicket": string, "expiresAt": date})
    schemas["RaidEntry"] = obj({"raidId": guid, "playerId": guid, "snapshot": ref("Snapshot"), "lockedItemIds": array(guid)})
    schemas["RaidBootstrap"] = obj({"raidId": guid, "squadId": guid, "mapId": string,
        "serverSeed": {"type": "integer", "format": "int32", "minimum": 0}, "definitionVersion": string,
        "rulesVersion": string, "entries": array(ref("RaidEntry"))})
    schemas["RaidPlayerSettlement"] = obj({"playerId": guid, "returnedItems": array(ref("RaidReturnItem"))})
    schemas["SettleRaidRequest"] = obj({"requestId": guid, "players": {**array(ref("RaidPlayerSettlement")), "minItems": 3, "maxItems": 3}})
    schemas["RaidSettlement"] = obj({"raidId": guid, "playerId": guid, "outcome": outcome,
        "status": {"type": "string", "enum": ["Settled"]}, "persistentRevision": revision,
        "holdingItemCount": {"type": "integer", "minimum": 0}})
    schemas["Holding"] = obj({"itemId": guid, "raidId": guid, "items": array(ref("RaidReturnItem"))})
    schemas["ClaimHoldingRequest"] = obj({"requestId": guid, "expectedRevision": revision})
    schemas["RaidSpawnAssignment"] = obj({"playerId": guid, "spawnGroupId": string, "spawnPointId": string})
    schemas["RaidExtractionAssignment"] = obj({"playerId": guid, "extractionIds": {**array(string), "minItems": 1, "maxItems": 32}})
    schemas["RaidEventReport"] = obj({"requestId": guid, "eventInstanceId": guid, "eventId": string,
        "selectionMode": {"type": "string", "enum": ["PreRaid", "DuringRaid"]},
        "phase": {"type": "string", "enum": ["Selected", "Triggered", "Completed"]}})
    schemas["RaidPlanRequest"] = obj({"requestId": guid, "squadId": guid, "mapId": string,
        "serverSeed": {"type": "integer", "format": "int32"}, "definitionVersion": string, "raidDefinitionVersion": string,
        "squadSpawnAssignments": {**array(ref("RaidSpawnAssignment")), "minItems": 3, "maxItems": 3},
        "extractionAssignments": {**array(ref("RaidExtractionAssignment")), "minItems": 3, "maxItems": 3},
        "selectedEvents": {**array(ref("RaidEventReport")), "maxItems": 32}})
    schemas["ContainerItemDefinition"] = obj({"definitionId": string, "layoutId": string, "storageTag": string})
    schemas["RaidReservation"]["properties"]["status"]["enum"] = ["Reserved", "Matched", "InRaid", "Cancelled", "Finished"]

    def add(path, method, operation, result, description, body=None):
        operation_data = {"operationId": operation, "tags": ["ListenDevelopment"], "description": description,
            "responses": {"200": response(result, "Success or exact stored response"),
                **{str(code): response(ref("ApiError"), desc) for code, desc in {
                    400: "Invalid request", 401: "Session expired", 403: "HostOnly, InvalidEntryTicket, ListenDevelopmentOnly",
                    404: "Not found for caller", 409: "Invalid state, timeout, duplicate ticket, revision/payload/result conflict",
                    422: "Inventory rule or return validation failure", 503: "DependencyUnavailable; retry same requestId"}.items()}}}
        parameters = [name for name in ("raidId", "requestId", "itemId") if "{" + name + "}" in path]
        if parameters:
            operation_data["parameters"] = [{"name": name, "in": "path", "required": True, "schema": guid} for name in parameters]
        if body:
            operation_data["requestBody"] = {"required": True, "content": {"application/json": {"schema": ref(body)}}}
        paths.setdefault(path, {})[method] = operation_data

    add("/api/matching/current", "get", "currentMatch", ref("MatchStatus"),
        "Consistent queue/assignment read. reservation.raidId remains the historical personal reservation ID; assignment.raidId is the shared session ID.")
    add("/api/container-definitions", "get", "containerItemDefinitions", obj({"definitionVersion": string,
        "inventoryDefinitionVersion": string, "items": array(ref("ContainerItemDefinition"))}),
        "Authenticated server-owned item-to-layout bindings, tied to the inventory definition hash. New looted containers use ItemId as ContainerId.")
    base = "/api/raid-sessions/{raidId}"
    add(base, "get", "raidSession", ref("RaidSession"), "Participant-only current lifecycle. Does not expose another player's inventory or ticket.")
    add(base + "/entry", "get", "raidEntrySnapshot", ref("RaidEntry"), "Own immutable carried snapshot. lockedItemIds is empty after session release.")
    add(base + "/bootstrap", "get", "raidBootstrap", ref("RaidBootstrap"),
        "Host-only, all three entries must be committed. UE owns spawn/extraction/event selection and keeps this seed private.")
    add(base + "/plan", "post", "recordRaidPlan", ref("RaidSession"),
        "Optional Host-only Connecting report. UE chooses spawns/extractions; backend verifies three assigned players, common spawn group and extraction candidates, distinct spawn IDs, seed and item version. Raid definition version is UE-owned, recorded for diagnostics. Plan is immutable.", "RaidPlanRequest")
    add(base + "/events", "post", "recordRaidEvent", ref("RaidSession"),
        "Host-only event record. PreRaid selection in Connecting, DuringRaid selection in Running. Selected -> Triggered -> Completed, replay allowed, regressions rejected. UE owns weighting, exclusivity, actual actor execution and reveal; this endpoint grants no rewards.", "RaidEventReport")
    for suffix, operation, body, description in [
        ("host-ready", "hostReady", "HostReadyRequest", "Host-only. Register a reachable Listen world; changes PreparingHost to Connecting."),
        ("host-creation-failed", "hostCreationFailed", "RaidAction", "Host-only, PreparingHost only. Cancel entire assignment without death. Cannot reverse a Ready session."),
        ("tickets/consume", "consumeEntryTicket", "ConsumeTicketRequest", "Host-only, player/raid-bound expiring single-use ticket. Same requestId replays; new key reusing a ticket is rejected."),
        ("members/me/ready", "memberReady", "RaidAction", "Requires own committed entry and Host-confirmed ticket consumption. Third Ready starts the raid."),
        ("members/me/leave", "memberLeave", "RaidAction", "After assignment, departure means death. Host loss or pre-start departure kills unfinished squad members. Extracted results remain fixed."),
        ("outcomes", "raidOutcome", "RaidOutcomeRequest", "Host-only result with full returned items. Extraction requires Running. Dead must return none; a pre-start disconnect report kills the unfinished squad. Host extraction spectates. All terminal results atomically settle and finish; no lobby snapshot upload."),
        ("settlements", "raidSettlementConfirm", "SettleRaidRequest", "Host-only confirmation of all three previously frozen outcomes. Different payload conflicts; repeated confirmation never grants items twice."),
    ]:
        add(base + "/" + suffix, "post", operation, ref("RaidSession"), description, body)
    add(base + "/entry/commit", "post", "commitRaidEntry", ref("RaidEntry"),
        "Connecting only. Validates revision/definition and captures every equipped item plus recursive container contents. Reserves no stash-only items. Same key replays snapshot.", "RaidCommitRequest")
    add(base + "/connection", "get", "raidConnection", ref("RaidConnection"),
        "Own ticket only, after Host Ready and entry commit, before consumption/expiry. Opaque player login token is never a travel ticket.")
    add(base + "/heartbeat", "post", "raidHeartbeat", ref("RaidSession"),
        "Host-only, including spectating Host. No request body; send every 5 seconds. Does not extend entry deadline, revive timeout, or reopen a finished raid.")
    add(base + "/settlement", "get", "ownRaidSettlement", ref("RaidSettlement"), "Own stored result; 404 until squad settlement commits. Requery inventory after settlement.")
    add("/api/raid-sessions/requests/{requestId}", "get", "raidCommandResult",
        {"oneOf": [ref(name) for name in ("RaidSession", "RaidEntry", "Snapshot", "ApiError")]},
        "Own durable command result with ORIGINAL HTTP status. 404 does not prove an in-flight request failed. Replay same requestId and payload after transport failure.")
    add("/api/inventory/holding", "get", "inventoryHolding", array(ref("Holding")), "Own full return groups awaiting placement. Parent and nested contents remain together.")
    add("/api/inventory/holding/{itemId}/claim", "post", "claimInventoryHolding", ref("Snapshot"),
        "Claim a full return group using latest revision. Full stash is 422 HoldingSpaceUnavailable; use a new intent/requestId after making room. Retries of success replay same snapshot.", "ClaimHoldingRequest")
    paths["/api/raids/reservations"]["post"]["description"] = (
        "Create a durable personal reservation and server queue sequence. With explicitly enabled isolated ListenDevelopment configuration, the third reservation atomically assigns a three-player squad. "
        "201 replays the historical Reserved response; matching/current returns live assignment. Reservation never locks items. Legacy reservation raidId is not assignment.raidId.")
    paths["/api/raids/{raidId}/entry/cancel"]["post"]["description"] = (
        "Before assignment cancel own reservation normally. After assignment delegate to death/leave policy; do not use cancellation to escape death. "
        "Original request replay cannot affect a newer reservation. Host creation failure uses its separate endpoint.")
    paths["/api/players/me"]["get"]["description"] += " Runtime party/raid now reflects actual three-player assignments; matching/current supplies detailed lifecycle."


def listen_collection():
    """Runnable real HTTP cycle; three distinct pre-existing test accounts are required."""
    requests = []

    def add(name, method, path, who=None, body=None, scripts=(), raw=None):
        headers = []
        if who:
            headers.append({"key": "Authorization", "value": "Bearer {{token" + who + "}}"})
        request = {"method": method, "url": "{{baseUrl}}" + path, "header": headers}
        if body is not None or raw is not None:
            headers.append({"key": "Content-Type", "value": "application/json"})
            request["body"] = {"mode": "raw", "raw": raw if raw is not None else json.dumps(body),
                               "options": {"raw": {"language": "json"}}}
        tests = ['pm.test("HTTP success", () => pm.expect(pm.response.code).to.be.oneOf([200,201,204]));', *scripts]
        requests.append({"name": name, "request": request, "event": [{"listen": "test", "script": {"type": "text/javascript", "exec": tests}}]})

    for who in "ABC":
        add("Login " + who, "POST", "/api/auth/login", body={"userId": "{{user" + who + "}}", "password": "{{password}}"}, scripts=[
            f'pm.collectionVariables.set("token{who}", pm.response.json().token); pm.collectionVariables.set("player{who}", pm.response.json().playerId);'])
    for who in "ABC":
        add("Queue " + who, "POST", "/api/raids/reservations", who, {"requestId": "{{$guid}}", "mapId": "beacon"})
    add("Shared assignment", "GET", "/api/matching/current", "A", scripts=[
        'const a=pm.response.json().assignment; pm.test("three members and first host", () => {pm.expect(a.members.length).to.eql(3); pm.expect(a.hostPlayerId).to.eql(pm.collectionVariables.get("playerA"));}); pm.collectionVariables.set("raidId", a.raidId);'])
    base = "/api/raid-sessions/{{raidId}}"
    add("Host world ready", "POST", base + "/host-ready", "A", {"requestId": "{{$guid}}", "address": "127.0.0.1", "port": 7777})
    for who in "ABC":
        add("Inventory " + who, "GET", "/api/inventory", who, scripts=[
            f'const b=pm.response.json(); pm.collectionVariables.set("revision{who}",b.revision); pm.collectionVariables.set("version{who}",b.definitionVersion);'])
        add("Commit entry " + who, "POST", base + "/entry/commit", who,
            {"requestId": "{{$guid}}", "expectedRevision": "{{revision" + who + "}}", "definitionVersion": "{{version" + who + "}}"}, scripts=[
                f'pm.collectionVariables.set("returns{who}", JSON.stringify(pm.response.json().snapshot.items.map(i=>({{itemId:i.itemId,definitionId:i.definitionId,quantity:i.quantity,currentDurability:i.currentDurability,location:i.location}}))));'])
        add("Entry ticket " + who, "GET", base + "/connection", who, scripts=[f'pm.collectionVariables.set("ticket{who}",pm.response.json().entryTicket);'])
        add("Consume ticket " + who, "POST", base + "/tickets/consume", "A",
            {"requestId": "{{$guid}}", "playerId": "{{player" + who + "}}", "ticket": "{{ticket" + who + "}}"})
        add("Ready " + who, "POST", base + "/members/me/ready", who, {"requestId": "{{$guid}}"})
    add("UE bootstrap", "GET", base + "/bootstrap", "A", scripts=[
        'pm.test("three carried manifests",()=>pm.expect(pm.response.json().entries.length).to.eql(3));'])
    for who in "ABC":
        raw = '{"requestId":"{{$guid}}","playerId":"{{player' + who + '}}","outcome":"Extracted","returnedItems":{{returns' + who + '}}}'
        add("Extract " + who, "POST", base + "/outcomes", "A", raw=raw)
    for who in "ABC":
        add("Settlement " + who, "GET", base + "/settlement", who, scripts=[
            'pm.test("settled exactly once",()=>pm.expect(pm.response.json().status).to.eql("Settled"));'])
    for who in "ABC":
        add("Logout " + who, "POST", "/api/auth/logout", who)
    return {"info": {"name": "DeltaForce Listen development full cycle", "schema": "https://schema.getpostman.com/json/collection/v2.1.0/collection.json",
        "description": "Real backend HTTP simulation of UE Host. Requires isolated development DB, Listen options, three distinct accounts userA/userB/userC/password. Does not verify UE LAN gameplay. Run --no-report-events."}, "item": requests}
