# REST API

`DotNetBoost.Auditing.API` maps minimal-API endpoints over a trail.

```csharp
services.AddAuditing()
        .UseEntityFrameworkCore<AppDbContext>()
        .UseHttpContextActor()        // the line that turns a change log into an audit trail
        .Build();

app.MapAuditEndpoints();              // authorized, reads only
```

`UseHttpContextActor()` is the important half. Without it the default accessor returns `null` and
every entry's actor is honestly unknown.

## The endpoints

| | | |
|---|---|---|
| `GET` | `/api/audit` | A filtered, paged page of the trail, newest first |
| `GET` | `/api/audit/{id}` | One entry with its property changes; `404` if there is none |
| `GET` | `/api/audit/entities` | The declared entities. No entries |
| `GET` | `/api/audit/entities/{entityName}` | One entity's properties and their rules. No entries |
| `DELETE` | `/api/audit/entity/{entityName}/{entityId}` | Erase one entity's trail. **Opt-in** |
| `DELETE` | `/api/audit/actor?actor=…` | Erase one actor's entries. **Opt-in** |
| `POST` | `/api/audit/prune` | Apply retention. **Opt-in** |

Mount them anywhere with `app.MapAuditEndpoints("/admin/audit")`. The call returns the
`RouteGroupBuilder`, so an application can add its own metadata, filters or authorization — and
whatever it adds covers every endpoint in the group, including the destructive ones.

## Two defaults that differ from the sibling packages

**Authorization is on.** `DotNetBoost.Media` and `DotNetBoost.Settings` map their endpoints
anonymously and leave securing them to the application. This package calls `RequireAuthorization()`
for you, because of what the data is: a trail says who changed what and when, which is a map of an
organisation's activity and, through `Actor`, personal data about its staff. The failure mode of
getting that wrong is not a broken feature, it is a quiet disclosure — so the default is the safe
one and opting out has to be written down:

```csharp
app.MapAuditEndpoints(o => o.RequireAuthorization = false);   // deliberate, and visible in review
app.MapAuditEndpoints(o => o.Policy = "AuditReader");         // or under a policy
```

**The destructive endpoints do not exist** unless asked for — not merely secured, absent. Erasure is
the one irreversible thing the library does, it exists for subject-access deletion requests rather
than routine use, and a verb that deletes a trail is not something to publish because a library
happened to offer it. Most applications should schedule `IAuditManager.PruneAsync` instead of exposing it.

```csharp
app.MapAuditEndpoints(o =>
{
    o.Policy            = "AuditReader";
    o.MapErasure        = true;
    o.MapPrune          = true;
    o.DestructivePolicy = "AuditAdmin";   // required ON TOP of Policy — see below
});
```

`DestructivePolicy` is **additional**, not a replacement: the destructive endpoints are nested
inside the read group, so a caller satisfies both or neither. That is the safe direction — it is
impossible to configure a destructive endpoint that is easier to reach than the reads. Grant the
destructive role the read policy as well; if the two must be genuinely disjoint, map the endpoints
twice under different prefixes.

## Mapping more than once

Endpoint names are unique across an application, so a mapping under any prefix other than
`/api/audit` names its discovery routes with a scope taken from the prefix: under `/admin/audit`
they are `AdminAuditListAuditEntities` and `AdminAuditDescribeAuditEntity`; under the default they
keep `ListAuditEntities` and `DescribeAuditEntity`. Before 1.0.0-preview.4 every mapping used the
default names, so a second mapping failed on the first request with *Duplicate endpoint name*.

## A second trail over HTTP

An application can run a second copy of this library: one bound to its main `DbContext` in the
main container, another bound to a second context in an `IServiceCollection` it builds itself.
Name that container, and say where a request's scope of it comes from:

```csharp
endpoints.MapAuditEndpoints("/api/admin/audit", o =>
    {
        o.RequireAuthorization = false;          // the group's own policy, added below
        o.Container            = second.Root;
        o.RequestServices      = http => http.RequestServices.GetRequiredService<SecondScope>().Services;
    })
    .RequireAuthorization("admin.audit");
```

- `Container` is read once, at map time, for the discovery routes: `GET {prefix}/entities` lists
  the entities declared in **that** container.
- `RequestServices` is where every route resolves `IAuditManager` and `AuditingOptions` per request
  — reads, discovery, and erasure and prune when they are mapped, so a second trail is erased and
  pruned on its own store only. Return a scope of the container you create per request, and dispose
  of it with the request (`HttpResponse.RegisterForDispose`).
- `Container` without `RequestServices` throws when the endpoints are mapped: the discovery routes
  would list one container's entities while the reads query another's store. `RequestServices`
  without `Container` is allowed, for an application that resolves the same trail through a scope
  of its own; the discovery routes then read the main container.
- Response shapes, the problem filter and the cursor rules are the same under every prefix.

## Reading a page

```
GET /api/audit?entityName=Product&entityId=42&take=50
GET /api/audit?actor=alice@example.com&from=2026-10-01T00:00:00Z&includeTotal=true
GET /api/audit?action=Deleted&actorMissing=true
GET /api/audit?correlationId=00-7c1f…-01          # the other halves of one edit
GET /api/audit?take=50&after=MjAyNi0xMC0x…         # the page after the last one read
```

**Walk a trail with `after`, not `skip`.** An offset makes the database read and discard everything
before the page, so page 4,000 costs 200,000 rows to serve — on the one table in the application
that only grows. It is also unstable: an entry arriving between two requests shifts every later row
by one, so a client sees a row twice and misses another. An insert cannot move a row across a
boundary defined by the rows themselves, and the page does not get dearer with depth: measured at
depth 500,000 of a million-entry trail, 0.1ms by cursor against 36ms by offset. On SQL Server the
stability holds but the flat cost does not — see
[limitations.md](limitations.md#deep-paging-on-sql-server-is-not-constant-cost).

`skip` is still there and still right for a UI with numbered pages, which genuinely needs to jump to
page 7 and is never deep — the dashboard in `clients/dashboard` uses it for exactly that.

| Parameter | |
|---|---|
| `entityName`, `entityId` | The address. `entityId` is only meaningful with `entityName` |
| `action` | `Created`, `Updated` or `Deleted`, by name |
| `actor` | Matched exactly. An empty `?actor=` is **not** a filter — it means the box was left blank |
| `actorMissing` | Only entries whose actor was never captured. `actor=` cannot ask this |
| `correlationId` | The other entries of the same edit |
| `from`, `to` | UTC. `from` is inclusive, `to` is **exclusive**, so consecutive windows do not double-count |
| `skip`, `take` | `take` is clamped to `maxPageSize` (which `GET /api/audit/entities` publishes); omitting it gives the configured default, never everything |
| `after` | The `nextCursor` from a previous page — **prefer this to `skip` for walking a trail.** A token this API issued; anything else is a `400`. Sending `after` and a non-zero `skip` together is a `400` too |
| `includeTotal` | Count the matches as well. Off by default: it is a second pass over the index |
| `includeChanges` | On by default. Turn it off for a wide window, where property rows outnumber entries |

The response reports the page it actually served:

```json
{
  "entries": [
    {
      "id": "7d1b…",
      "entityName": "Product",
      "entityId": "42",
      "action": "Updated",
      "actor": "alice@example.com",
      "correlationId": "00-7c1f…-01",
      "occurredAt": "2026-10-17T09:30:00Z",
      "metadata": null,
      "changes": [
        { "propertyName": "Price", "oldValue": "24.99", "newValue": "19.99", "isRedacted": false, "isTruncated": false }
      ]
    }
  ],
  "total": null,
  "skip": 0,
  "take": 1,
  "nextCursor": "MjAyNi0xMC0xN1QwOTozMDowMC4wMDAwMDAwWnw3ZDFiLi4u"
}
```

- `action` is a **name**, so a client reads the trail without a lookup table and a renumbering
  cannot change what a stored response meant.
- `total` is `null` when no count was asked for. **`null` means not counted, never zero** — a client
  must not paginate against it.
- `take` is the size served, after clamping. A client that asked for more finds out here.
- `nextCursor` is where this page ended. Send it as `?after=` for the next one. **It is not a
  promise that more exist** — the last full page carries one and the request after it comes back
  empty, with `nextCursor` null. Knowing in advance would mean reading a row past every page to
  answer a question most callers never ask.
- `isRedacted` means the two nulls are "not disclosed" rather than "was empty". Say so in the UI
  rather than rendering a blank — and the values are not in the response at all, which a test
  asserts against the whole body rather than the parsed shape.
- `metadata` is passed through as the string the application stored. The library never looked
  inside it, and an endpoint that started parsing it would be the first thing to break when an
  application put something else there.
- `occurredAt` is UTC with a `Z`.

## Discovery: which entities are audited

Nothing else says which entities the engine knows about, so a client filtering by `entityName` is
otherwise filtering by a name somebody typed out of the source — and which properties are redacted,
the one thing a UI has to render differently, can only be learned by waiting for a change to one of
them.

```
GET /api/audit/entities
```

```json
{
  "maxPageSize": 200,
  "entities": [
    { "name": "Invoice", "clrType": "InvoiceRecord", "audited": true,  "optedIn": false, "ignored": false, "retentionDays": 30,   "hasOwnRetention": true  },
    { "name": "Product", "clrType": "Product",       "audited": true,  "optedIn": false, "ignored": false, "retentionDays": 365,  "hasOwnRetention": false },
    { "name": "SessionPing", "clrType": "SessionPing", "audited": false, "optedIn": false, "ignored": true, "retentionDays": null, "hasOwnRetention": false }
  ]
}
```

- `maxPageSize` is `AuditingOptions.MaxPageSize`: the largest page a read may ask for. Asking for
  more is not refused, it is clamped, and a page's `take` reports what was actually served — this
  is how a client knows not to ask in the first place. It is published because the alternative is
  every client holding its own copy of a server-side limit, kept in step by hand.

- `name` is the **stored** name — what `[AuditEntity("…")]` set, which is what `entityName` filters
  on and not necessarily the class name.
- `audited` is the engine's own answer, asked per request, so it accounts for the kill switch and
  for opt-in mode as well as for `[AuditIgnore]`. An entity that is `false` with `ignored: false` is
  usually how an operator discovers `RequireOptIn` is on — the alternative being to wonder why the
  trail is empty.
- `retentionDays` is the effective retention: the entity's own `[AuditRetention]` when it has one,
  otherwise the configured default, which `hasOwnRetention` tells the two apart. **`null` means
  nothing is configured**, so a prune leaves the entries alone — never that they expire at once.

```
GET /api/audit/entities/Product
```

```json
{
  "name": "Product",
  "clrType": "Product",
  "audited": true,
  "retentionDays": null,
  "hasOwnRetention": false,
  "properties": [
    { "name": "Id",             "type": "Int32",   "nullable": false, "rule": "Record" },
    { "name": "Price",          "type": "Decimal", "nullable": false, "rule": "Record" },
    { "name": "SupplierSecret", "type": "String",  "nullable": false, "rule": "Redact" },
    { "name": "LastSeenAt",     "type": "DateTime","nullable": false, "rule": "Ignore" }
  ]
}
```

- `name` is the property **as named on the class**, which is exactly how `propertyName` is spelled
  in a recorded change — so the two match up without guessing at a casing convention.
- `rule` is a name, like `action` is, for the same reason. `Redact` is the one worth surfacing in a
  UI: it is why a change to that property arrives with both values `null` and `isRedacted` set.
- Ignored properties are **listed, as ignored** rather than omitted. "This property is deliberately
  not in the trail" is the answer to a question somebody would otherwise go and read the source for.
- An entity that was never declared is `404`, not an empty property list — the second would read as
  "declared, and has no properties", which is a different and wrong thing. Declare entities with
  `DeclareEntitiesFrom(assembly)` or `DeclareEntity<T>()`.

**The list is the declared entities, not every class the interceptor might see.** An application
that never called `DeclareEntitiesFrom(assembly)` or `DeclareEntity<T>()` gets `[]` here while its
trail fills up perfectly well — the registry is what the engine can resolve a *name* back to a
*type* with, and nothing else can answer what `[AuditRedact]` says about a name. Declaring is a
line in `AddAuditing()`; it is also what a prune needs to honour a per-entity `[AuditRetention]`.

Neither endpoint returns anything recorded, and a test asserts that against the whole body. They are
mapped inside the read group, so `RequireAuthorization` and `Policy` cover them like the reads. Turn
them off if you would rather not publish the inventory — worth doing if you mapped the endpoints
anonymously:

```csharp
app.MapAuditEndpoints(o => o.MapDiscovery = false);
```

## Status codes

| | |
|---|---|
| `200` | A page, an entry, or a count of what was deleted |
| `401` / `403` | Not authenticated, or the policy was not satisfied |
| `404` | No entry with that id — or an endpoint that was not mapped (`405` where the path shape has only a `GET`) |
| `400` | `ProblemDetails`: an empty or over-long addressing value, a prune age or batch size of zero or less, an entity whose key cannot be addressed |

Only the exceptions that can only mean "the request was wrong" become `400`. An
`InvalidOperationException` from this library usually means a misconfiguration — an actor accessor
returning more than the column holds, a store that is not registered — and reporting that as the
caller's fault would hide a fault the operator needs to see as a `500`.

An erasure of a trail that is not there is `200` with `"deleted": 0`. An entity with no trail and
one that never existed are the same observation, and "nothing to erase" is a successful erasure.

An erasure of a **large** trail is batched inside the store and complete when the `200` arrives —
there is no page size to pass and no second call to make. The one thing to know: if the client
disconnects partway, the request's cancellation token fires and the erasure stops having already
deleted whole batches. Nothing is rolled back, because holding a transaction across the sweep is
what batching exists to avoid, and the work is idempotent — so the remedy is to call it again
rather than to assume either outcome. Deletion is the one irreversible thing here, so it is worth
reading `"deleted"` rather than only the status code.

`POST /prune` takes a `batchSize` and honours it whatever its size: the store groups its own
statements to stay inside the engine's limits rather than quietly lowering the batch, because a
lowered batch would read to the pruner as "nothing left to delete" and leave entries past their
retention. Pick it for how long you are willing to hold locks, not to work around a ceiling.
