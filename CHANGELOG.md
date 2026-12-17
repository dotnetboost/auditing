# Changelog

All notable changes to this project are documented here.
This project follows [Semantic Versioning](https://semver.org/).

## [Unreleased]

## [1.0.0-preview.4] — 2026-12-17

Serves a second trail over HTTP, and says so when a hand-written entry for an ignored entity is
dropped. Every call that compiles against preview.3 compiles against this release. 554 tests on
net8.0 and net10.0 needing nothing installed, plus 280 integration tests against PostgreSQL, SQL
Server and MongoDB in containers.

### Added
- **`AuditEndpointOptions.Container` and `AuditEndpointOptions.RequestServices`**, for a second copy
  of the library — another `DbContext`, in a container the application builds itself. Every route
  resolves `IAuditManager` and `AuditingOptions` from `RequestServices(httpContext)` (default:
  `HttpContext.RequestServices`), the destructive routes included, and the discovery routes list
  the entities declared in `Container` (default: the application's container). Setting `Container`
  without `RequestServices` throws when the endpoints are mapped. Before, every route served the
  main container's trail whatever prefix it was mapped under. See `docs/rest-api.md`,
  *A second trail over HTTP*.
- **`IAuditObserver.IgnoredEntityWrittenByName`** (a default member, so existing observers still
  compile), raised when a write addressed by name — `audit.For(name, id)`, no `EntityType` — is
  dropped because the name is an ignored entity's. The `LoggingAuditObserver` logs it at `Warning`
  (event 7108). It is raised in addition to `WriteSuppressed(EntityIgnored, …)`, which is
  unchanged, and not for a write that names its type.

### Changed
- **Under a prefix other than `/api/audit`, the discovery routes' endpoint names carry a scope
  taken from the prefix** — `AdminAuditListAuditEntities` under `/admin/audit`. The default prefix
  keeps `ListAuditEntities` and `DescribeAuditEntity`. An application that maps once under its own
  prefix and generates links by those names must use the new ones.

### Fixed
- **The endpoints can be mapped more than once.** Every mapping named its discovery routes the same,
  so a second one — which `DestructivePolicy`'s own documentation recommends for disjoint policies —
  failed on the first request with *Duplicate endpoint name*.

### Documentation
- `docs/limitations.md` no longer reads as if `.IgnoreEntity<T>()` and recording by hand under the
  same name could be combined: such an entry is dropped. A new section names the two ways to keep
  it — another name, or an `AuditWrite.EntityType` that is not ignored.

## [1.0.0-preview.3] — 2026-11-14

Makes the EF Core capture safe beside another library's `SaveChanges` interceptor — such as
DotNetBoost.MultiLingual's — registered before it or after it, with or without a retrying strategy. 543
tests on net8.0 and net10.0 needing nothing installed, plus 280 integration tests against
PostgreSQL, SQL Server and MongoDB in containers.

### Added
- **`OnLostAtomicity(LostAtomicity.Report | Throw)`** on the builder, **`IAuditObserver.AtomicityLost`**
  (a default member, so existing observers still compile) and the
  **`dotnetboost.auditing.atomicity.lost`** counter. When an interceptor registered earlier commits
  the transaction in its own `SavedChanges`, the deferred `Created` entries can no longer be atomic
  with the change. That used to happen silently; it is now reported (the default — the
  `LoggingAuditObserver` logs it as an error), or fails the save under `Throw`.

### Changed
- **With another `SaveChanges` interceptor registered after it, the capture commits its own
  transaction from EF's `DbContext.SavedChanges` event,** once every interceptor has finished,
  instead of in its own `SavedChanges`. The later interceptor's post-save work is then inside the
  transaction, and a failure in it rolls the entity and its entry back. The event is synchronous, so
  that commit is one blocking round trip, even under `SaveChangesAsync`; with no interceptor after
  it, the commit stays where it was.
- **The EF Core capture adds its entries to the context being saved, instead of through
  `IAuditStore.AppendAsync`.** The store is bound to the scope's registered context, which is not
  always the one saving (see the second-context fix below). Explicit `IAuditManager` calls still go
  through the store. So a store wrapped or replaced to observe entries as they are recorded no
  longer sees the capture's: count them with the `dotnetboost.auditing.entries.recorded` counter,
  which still counts every one, or read them from the table.

### Fixed
- **A save another interceptor issues from inside this one is nested, not a new save.** It joins
  the save in progress; only the outermost save writes the deferred entries, commits or rolls back.
  Before, the nested save's completion did all three and the outer save's found nothing left.
- **A save replayed by another interceptor is recorded once.** DotNetBoost.MultiLingual replays a
  save under a retrying strategy; with the capture registered first, every change was recorded twice,
  and again after each retry. Either registration order is now correct.
- **A rollback that fails while a save is already failing no longer hides why the save failed.**
  The rollback is best-effort on those paths: disposing the transaction rolls back what is left, and
  the caller sees the save's own exception.
- **A save abandoned when a later interceptor's `SavingChanges` throws is cleaned up by the next
  save** on that context, which rolls back the transaction left open and records each change once.
  EF reports nothing for such a save, so until the next save the transaction stays open.
- **A concurrency conflict now rolls back the capture's transaction.** EF reports it through
  `ThrowingConcurrencyException`, not `SaveChangesFailed`, so the transaction stayed open. The
  rollback waits for EF's `DbContext.SaveChangesFailed` event: EF raises the hook while it is still
  reading the batch, and PostgreSQL and SQL Server refuse a `ROLLBACK` on a busy connection — whose
  error would then replace `DbUpdateConcurrencyException`.
- **A cancelled save no longer leaves the interceptor's transaction open.** EF reports a
  cancellation through `SaveChangesCanceled`, which the interceptor did not handle, so a save with
  a deferred creation kept its transaction and its state on the context, and retrying the same
  save recorded the creation twice. It now rolls back exactly as it does for `SaveChangesFailed`.
- **A creation inside a `TransactionScope` no longer throws.** The interceptor tried to open a
  transaction of its own inside the ambient one, which EF refuses. It now opens none, and both
  saves enlist in the scope.
- **A save another interceptor suppressed is no longer recorded.** With `SuppressWithResult`, the
  interceptor still captured: an update left an entry tracked for the context's next save, and a
  deferred creation threw because its key never arrived.
- **A second audited context in a scope now writes its own entries.** The capture recorded through
  the store, which holds the scope's registered context, so entries for another instance (or
  another type) were tracked on the wrong context and never written by the save they described.
  Entries now go to the context being saved, and a context with `UseAuditing(sp)` but no audit
  tables is refused with the fix in the message.

### Security
- **Aspire moved from 13.6.4 to 13.6.5**, for
  [GHSA-f7vh-h5g3-7jrh](https://github.com/advisories/GHSA-f7vh-h5g3-7jrh) (CVE-2026-120006), an
  elevation-of-privilege vulnerability in `Aspire.Hosting` and `Aspire.Hosting.AppHost` below
  13.6.5. Only the local AppHost uses Aspire; no shipped package depends on it, so nothing
  that consumes the library is affected. NuGet's audit fails the restore on 13.6.4, which is what
  this unblocks.

## [1.0.0-preview.2] — 2026-10-26

Makes `UseAuditing(sp)` usable in a context that DotNetBoost.MultiLingual also saves to. 493 tests
on net8.0 and net10.0 needing nothing installed, plus 202 integration tests against PostgreSQL,
SQL Server and MongoDB in containers.

### Added
- **`IgnoreEntity<TEntity>()` and `IgnoreEntities(params Type[])`** on the builder — a class-level
  `[AuditIgnore]` for a type the application cannot annotate. The case it exists for is
  DotNetBoost.MultiLingual's `Translation`, which shares the application's `DbContext`, is saved
  beside every translated entity, and is keyed on four columns: until now it made
  `UseAuditing(sp)` unusable beside `UseMultiLingual(sp)`.
  - The same rule as the attribute: suppressed and reported as `EntityIgnored`, ahead of
    `[Audited]` and `RequireOptIn`, subclasses included, and a write addressed by name —
    `audit.For("Translation", id)` — suppressed too.
  - Held in the options rather than in `AuditPlan`, which caches what a type's attributes say;
    an ignore is configuration, like `RequireOptIn`.
  - `Build()` refuses a type that is both declared (`DeclareEntity`, `DeclareEntities`, or an
    assembly scan) and ignored, and an ignored type that shares a declared entity's stored name.
    So an ignored type never appears in `GET /api/audit/entities`.
  - Named `IgnoreEntity` rather than `Ignore` because EF Core's `modelBuilder.Ignore<T>()` means
    "do not map this type", and the two would sit a few lines apart.

### Fixed
- **An excluded entity with a multi-column key no longer throws on save.** The interceptor reported
  the skip with the entity's key, and reading a multi-column key throws — so a class-level
  `[AuditIgnore]` on such an entity, which the refusal's own message recommends, failed every save
  anyway, as did one that `RequireOptIn` left out. A skipped entity is now reported with an empty
  key when its key spans several columns: the library never composes one, and empty is what a
  report already says for an entity skipped before it was addressed — as it is for a single key
  too long for the column, which threw the same way. An entity with a multi-column
  key that is *not* excluded is still refused, and the message now names `IgnoreEntity<T>()`
  alongside `[AuditIgnore]`.

## [1.0.0-preview.1] — 2026-10-23

The first published build, and a preview rather than a release: nothing outside this repository has
used the surface yet, and the public API baseline in `PublicApi.txt` is the part most likely to
still move. Installing it needs `--prerelease` until there is a stable version. All five packages
are built and tested: 480 tests on net8.0 and net10.0 needing nothing installed, plus 202
integration tests against PostgreSQL, SQL Server and MongoDB in containers.

### Added
- **`DotNetBoost.Auditing.Core`** — the engine and its contracts.
  - `IAuditManager` — the one service application code injects: `For(entity)` / `For(name, id)`
    with `Created`/`Updated`/`Deleted` verbs, reads that are always clamped to a page, and
    retention and erasure. One interface, as in the suite's other three libraries; `scope.md` §10
    says what the single surface cost. `IAuditStore` for the store packages to implement.
  - `AuditEntry` + `AuditPropertyChange`: two tables, one row per property that changed, no
    foreign key to the application's own tables.
  - `[AuditEntity]`, `[Audited]`, `[AuditIgnore]`, `[AuditRedact]`, `[AuditRetention]`.
  - `AuditSchema.Describe(type)` — the properties of an audited entity and their rules, read from
    `AuditPlan` and cached per type. The rule for *which* properties count lives there too, so a
    description and the recorder cannot drift apart.
  - `AuditDiff.Between(before, after)` + `InitialValues` / `FinalValues` — the explicit path's
    stand-in for a change tracker, so a Dapper or MongoDB application reports what moved without a
    hand-written `if` per property. It leaves out the key (already the entry's address) and
    `[AuditIgnore]` properties, compares `[AuditRedact]` ones and leaves the withholding to the
    engine, and skips anything that is not a simple value — a navigation property, a collection, a
    nested object — which is documented rather than hidden, because that part is silent. Key
    discovery now lives in one place that both this and `ConventionEntityKeyAccessor` read, so the
    diff and the addressing cannot disagree about which property is the key.
  - **DotNetBoost Entity Addressing v1**, implemented independently and asserted by the test
    suite. `EntityKey.AddressingVersion` is published for a consumer to compare with
    `DotNetBoost.Media`'s and `DotNetBoost.MultiLingual`'s.
  - One NuGet dependency in total: `Microsoft.Extensions.DependencyInjection.Abstractions`.
- **Redaction applied in the engine**, not in each capture source, so no later source can forget
  it. `[AuditRedact]` records that a property changed with both values withheld, and a caller
  cannot opt out.
- **`IAuditObserver` — what the engine decided *not* to record.** Recording returns `null` to say
  "deliberately not recorded", which a caller on the explicit path may check and the EF Core
  interceptor cannot: it records changes nobody asked it about, so there was no return value
  anywhere for it to hand back, and it threw the `null` away. An application that stopped being
  audited — opt-in turned on, `[AuditIgnore]` reaching a base class, `DeclareEntitiesFrom`
  forgotten — therefore carried on looking healthy while the trail quietly stopped covering a
  table, which is unrecoverable by the time anyone goes looking.
  - Five reasons, each reported with the entity and the action: `RecordingDisabled`,
    `EntityIgnored`, `NotOptedIn`, `EntityNotDeclared` and `NothingChanged`. `EntityNotDeclared` is
    deliberately its own reason rather than part of `NotOptedIn` — it means a missing declaration
    rather than a decision, and they warrant different levels.
  - A sixth report for the write that *is* recorded but without the model's rules, because nothing
    is declared under its name. That is the one failure here that cannot be undone: a `[AuditRedact]`
    property has just gone into the table in full, and the engine cannot infer that it has one, so
    it says what it does know rather than guessing.
  - The interceptor reports its own skips, since it decides them before the engine is reached — the
    reason comes from `AuditRecorder.SuppressionFor` so the rule still lives in one place. The
    `IsAudited` the discovery endpoint calls stays silent, because reporting from there would
    describe an HTTP read as a suppressed write.
  - `.UseObserver<T>()` registers one; the default does nothing, so this costs an application that
    does not want it a virtual call per suppressed write. `DotNetBoost.Auditing.API` ships the
    `ILogger`-backed `.UseLoggingObserver()`, which keeps Core's single NuGet dependency intact —
    warnings for the two suppressions that are usually a misconfiguration, Debug for the three that
    are configured intent, because a high-churn ignored entity reports one on every save and at any
    higher level it would be the first thing an operator filtered out.

- **Three counters, on the meter `DotNetBoost.Auditing`.** `entries.recorded` tagged by entity and
  action, `writes.suppressed` tagged by entity, reason and action, and `entries.deleted` tagged
  `prune` or `erase`. The first is the one to alert on, and it is the absence that matters: "this
  entity recorded nothing for an hour" is the shape of every way a trail stops covering a table, and
  it is the question a suppression report cannot answer — a report is about the writes that *were*
  declined and says nothing about the ones that should have arrived and did not. The counters are
  also the only form in which the Debug-level suppressions are visible in production.
  - **Not an `IAuditObserver` implementation**, deliberately: the observer is registered with
    `Replace`, so metrics behind it would be switched off by an application that registered an
    observer of its own, and telemetry should not be something you can turn off by accident. The
    observer is for what an application must react to; a counter is for what it watches.
  - Core keeps its single NuGet dependency. `Meter` and `IMeterFactory` are in the shared framework
    on both target frameworks — which is also why `Activity.Current` was already usable for
    correlation ids. The engine takes the host's `IMeterFactory` when there is one and owns a meter
    when there is not, so a console application that only called `AddAuditing()` still starts.
  - Nothing is emitted until something subscribes, and each instrument is asked whether it is
    enabled before a tag is built, so an unsubscribed counter is a field read and a branch.
  - **The entity key and the actor are not tags anywhere.** Both are unbounded — one of those turns
    a counter into a time series per row or per person — and the actor is personal data the rest of
    the library is careful with. Both sit on every write, so a test asserts no measurement carries
    either rather than leaving it to the documentation.
  - The Aspire defaults subscribe, so the dashboard shows all three for every sample API with no
    wiring in the samples: creating a product moves `recorded`, and `GET /api/products/{id}` bumps
    an `[AuditIgnore]` view count so reading one moves `suppressed` instead.
  - [observability.md](docs/observability.md) is the new page for both halves — the observer and the
    counters, what each answers, and why the two misconfigurations are warnings rather than
    instruments of their own.

- **Smaller corrections, each with a reason to care.**
  - **Truncation no longer splits a surrogate pair.** Cutting a value at the configured limit could
    leave half of one, which is not a character but invalid UTF-16 — a UTF-8 database either mangles
    it to U+FFFD or refuses the row, so an emoji landing on the boundary could have cost the whole
    entry. The pair is dropped instead, making the value one character shorter than the limit.
  - **`DELETE {prefix}/actor` takes the actor as a query parameter** rather than a path segment. An
    actor is an opaque identifier the application chose: a subject claim can be a URI and a Windows
    account carries a backslash, neither of which addresses as a path, so those trails could not be
    erased through the API at all. A catch-all route would have fixed the slashes and introduced a
    worse problem — it swallows trailing segments, so `/actor/alice/oops` would have erased for
    `"alice/oops"` and answered `200` with `"deleted": 0`, a typo indistinguishable from a correct
    request, on the one endpoint where nothing can be undone. A missing or blank actor is now a
    `400` rather than a request that reaches the engine.
  - **An `ArgumentException` from the recording path names the field**, not `value`. All three
    refusals — entity name, entity key, property name — reported `ParamName` as the engine's own
    local name, so anything rendering it named nothing useful.
  - **A failed assembly scan says which assembly and what to do.** `DeclareEntitiesFrom` threw
    `ReflectionTypeLoadException` with a message that names neither. It is still a refusal rather
    than the subset of types that did load: carrying on with those would let an `[Audited]` entity
    among the missing ones record nothing and report nothing, which is the trade the wrong way
    round.
  - **The stale `IAuditRecorder` name** is gone from the two package `<Description>` elements that
    ship to nuget.org, from Core's `InternalsVisibleTo` comment, and from the `.editorconfig`
    justification for suppressing CA1716.
  - **limitations.md records what the context believes after a failed deferred save.** EF accepts
    the primary save's changes before the interceptor's `SavedChanges` runs, so when the deferred
    write fails the database rolls back correctly while the entity is left `Unchanged` holding the
    key the INSERT gave it. Measured rather than reasoned about. The save still throws, so the trap
    is catching it and reusing that context — a later `SaveChanges` would write nothing and lose
    the row.

- **Keyset paging: `AuditQuery.After` and `AuditPage.NextCursor`.** `Skip`/`Take` made the database
  read and discard everything before the page, so page 4,000 of a trail cost 200,000 rows to serve —
  on the one table in an application that only grows. It was also unstable: an entry arriving
  between two requests shifted every later row by one, so a client walking a live trail saw a row
  twice and missed another. A cursor costs the same at any depth, and an insert cannot move a row
  across a boundary defined by the rows themselves.
  - It works because the ordering every store already issued — `OccurredAt` descending with `Id`
    as the tiebreaker — is a *total* order. That tiebreaker was there so two entries in the same
    tick could not swap places between pages; this is what it buys. A timestamp-only cursor would
    return a tied group again or skip it, which a conformance test pins by stepping through four
    entries that share an instant, one at a time.
  - `AuditCursor` carries `(OccurredAt, Id)` and round-trips as one base64url token — URL-safe with
    no escaping, and readable by anyone debugging rather than pretending to be a secret. It parses
    back to the tick, because a cursor whose instant moved would silently skip or repeat an entry.
    Anything the library did not issue is refused rather than read as some other position.
  - Spelled per store against each engine's own comparison, so the predicate and the `ORDER BY`
    cannot disagree: `OR` rather than the row-value form `(a, b) < (x, y)`, which PostgreSQL has and
    SQL Server does not; `Guid.CompareTo` in EF Core, because `Guid` only gained comparison
    operators in .NET 9 and this package also targets net8.0. Verified against SQL Server's unusual
    `uniqueidentifier` ordering as well as PostgreSQL's, SQLite's and MongoDB's.
  - `NextCursor` is derived by the engine from the last entry rather than by each store, so what a
    cursor points at is defined once. It is **not** a promise that more exist — the last full page
    carries one and the next request comes back empty, which avoids reading a row past every page
    to answer a question most callers never ask.
  - `Skip` with `After` is refused rather than one silently winning: they are two answers to where
    the page starts, and a read that ignored one would page wrongly and quietly. `Skip` stays, and
    is still the right tool for a UI with numbered pages — the dashboard uses it for exactly that.
  - Over HTTP: `?after=` and `nextCursor` on the page. A malformed cursor is a `400` rather than the
    newest page, which would have left a client looping over page one for ever with nothing to
    explain why.

- **The public surface is a committed file.** Five packages expose fifty-odd public types between
  them and nothing in the build objected when one more appeared, so a type added in passing became a
  compatibility commitment nobody decided to make — a live risk, since four public types were added
  while this changelog entry's siblings were being written. `SurfaceTests` renders each package's
  surface and compares it to `PublicApi.txt` beside that project, so every addition, removal and
  re-signing turns up as a diff next to the code that caused it, with `DOTNETBOOST_SURFACE=update`
  to accept one deliberately.
  - Not `Microsoft.CodeAnalysis.PublicApiAnalyzers`, which is the standard answer and fails the
    build rather than the suite — better, except that its baseline can only be *created* by its IDE
    code fix (`dotnet format` does not apply it), and a file regenerable only inside an IDE does not
    belong in a repository driven entirely from the command line.
  - Rendering the format here bought two things the analyzer would not have given: the baselines are
    shared between both shipped frameworks, so a member present on net10.0 and absent on net8.0
    fails on the run that disagrees; and the text reads as C#, because the point is that a person
    reviews the diff. Fully qualified and carrying nullability, so a namespace move and a `string` →
    `string?` both show up — the two surface breaks that are easiest to make by accident.

- **`AuditingOptions.Enabled` no longer claims to be flippable from configuration.** It never was:
  there is no binding and no `IOptionsMonitor`, so the value is read once at startup and changing it
  takes a restart. The documentation now says that, and says what you *can* do — read it from
  configuration when registering — rather than promising a runtime switch the engine does not have.
  It was the last place in the library where the docs described behaviour the code does not have.

- **Scale is measured, and the measurement found a defect.** `ScaleTests` builds a million-entry
  trail and times four things on PostgreSQL 16. It is skipped unless `DOTNETBOOST_SCALE=run` is set
  and is not in the CI workflow's list of test projects, because a benchmark is not a gate: the
  numbers move with the machine, and failing a build on them would mean failing builds nobody can
  act on. What it produces is a dated paragraph in [testing.md](docs/testing.md) with the hardware
  named, so a reader can tell measurement from reasoning.
  - **The keyset predicate was costing 120-fold more than it needed to.** The first run measured
    23ms for a page at depth 500,000 and 116 seconds to walk there — nothing like the constant cost
    the documentation claimed. `EXPLAIN` said why: the portable
    `a < @a OR (a = @a AND b < @b)` reaches the planner as a **Filter** on an index scan, so a
    deeper page reads and discards more rows, while the row-value form `(a, b) < (@a, @b)` becomes
    an **Index Cond** and seeks. The Dapper store now issues row values wherever the engine has
    them; the same page went **23ms → 0.1ms** and the walk **116s → 1.4s**. SQL Server has no
    row-value comparison and keeps the OR, so the flat cost does not hold there — stability does,
    because that is a property of what a cursor is rather than of how the predicate is written.
  - The prune is vindicated: 913,613 entries in 914 batches took 7.1s, 8ms mean per batch and
    **49ms slowest** — and the slowest single batch is the number the batching exists to bound,
    because it is the longest a recording can be waiting behind a sweep.
  - Both indexes earn their place against a selective question: one entity's newest 50 is 1.3ms
    against 19.9ms with the candidate indexes dropped, and a rare property's changes 0.5ms against
    13.1ms.
  - **Two of the four measurements were wrong on the first run, in the direction that flattered the
    library**, and the comments now say what they used to measure: dropping one index left a second
    that could serve the same read, and the per-property query asked for half the table, where a
    sequential scan beating an index is correct behaviour and evidence about nothing.

- **Concurrency is tested, against PostgreSQL.** Four tests for what happens when several things
  use a trail at once: eight writers on their own connections, eight scopes saving through the EF
  Core interceptor at the same time — every one down the deferred path, which is the most intricate
  code in the library and had never been run concurrently — a prune sweeping while recording
  continues, and a cursor walk with an entry arriving between every page. Nothing asserts a
  duration; every assertion is a count, a set or an absence, so a slow container cannot fail them.
  - PostgreSQL rather than SQLite, because SQLite's shared cache admits one writer and two
    connections contending there say more about SQLite than about this library.
  - The prune test is the evidence for the batching: a sweep and eight writers overlap, nothing
    deadlocks, every old entry goes and every new one stays. The cutoff being fixed when the sweep
    starts is what makes the second half true by construction.
  - The paging test doubles as evidence for the cursor. Replacing `After` with `Skip` in it turns
    250 milliseconds into more than ten minutes: each arrival pushes a row back into the part not
    yet walked, so the walk never reaches an empty page. Offset paging under concurrent writes is
    usually described as showing a row twice — it can also simply never finish.

- **Fixed: two audited writes on one connection could corrupt each other.** The Dapper store
  borrows the scope's `IDbConnection` — which the application can inject too — with "open it if it
  is closed, close it if I opened it". That is a check-then-act on shared state: two concurrent
  writes could both find it closed, both open it, and then the first to finish would close it while
  the second was still issuing statements. The window is as wide as a connection takes to open, a
  network round trip for anything but SQLite, which makes it one of the easier races to lose rather
  than a theoretical one.
  - What it cost, reproduced: `ArgumentNullException: SafeHandle cannot be null` from inside the
    native SQLite driver, and **40 of 20,001 entries written**. A meaningless error and a
    half-written trail, which for an auditing library is the worst available pair of outcomes.
  - The store now serialises its own operations per connection, so a second write queues behind the
    first. That is not a performance decision: an ADO.NET connection cannot run two commands at
    once, so the two have to take turns whatever the library does — the only question was whether
    they take turns or corrupt each other. The schema bootstrap goes through the same gate.
  - It cannot cover the application running *its own* commands on that connection concurrently with
    the library; nothing inside this library can. [limitations.md](docs/limitations.md) says so, and
    says to give parallel work its own scope.
  - Three tests: the ordering invariant, deterministic and with no sleeps; the end-to-end scenario
    above, which fails two ways out of three without the fix on every run; and that a connection the
    *application* opened is still never closed by the store.

- **Documented: an erasure finishes when the trail is empty, not at a cutoff.** A prune's cutoff is
  fixed at the start, so it is finite by construction; erasure has no cutoff, so an actor who is
  still recording extends their own erasure. Arithmetic rather than a risk — a batch deletes a
  thousand entries per round trip — and the reachable cost is duration rather than non-termination.
  Deliberately untested: the first attempt at a live-writer test was a lock-contention storm that
  said more about SQLite's single writer than about the loop, and a flaky test there would be worse
  than the note.

- **Retention that a prune actually honours.** `AuditPruneScope` exists so that an entity with a
  longer `[AuditRetention]` than the configured default survives the global sweep — without the
  exclusion, a per-entity retention would be silently the opposite of what it says.

- **Erasure is batched in both relational stores**, like the prune already was. The ids of an
  erasure go into the DELETE as an `IN` list, which Dapper expands to one parameter per id and
  EF Core may translate the same way — so an unbatched erasure of a long trail did not run slowly,
  it threw: SQL Server at 2,100 entries, SQLite at 32,766. On the path a subject-access deletion
  request takes, which is the worst place for a size limit nobody wrote down. Erasure still takes
  no batch size and is complete when it returns, because an erasure that stopped half way and
  reported a count would read as a successful one; the store keeps itself within its engine's
  limits because that is the store's business and not the caller's. A cancelled erasure throws
  having deleted whole batches, and is safe to run again. Guarded at both levels: the conformance
  suite erases a trail of 2,500 across every store and engine, past SQL Server's ceiling, and each
  relational store has a test over 40,000 that fails without the fix and needs no Docker.

- **A prune's `batchSize` is honoured whatever the dialect's parameter ceiling.** The Dapper store
  groups its DELETE by what one statement can carry — every id on PostgreSQL, where `= ANY(@Ids)`
  is a single parameter, a thousand at a time elsewhere — rather than lowering the batch to fit.
  The batch is the caller's to choose, and `DeleteOlderThanAsync` promising that a short return
  means the backlog is clear is what the drain loop reads: clamping the batch would have stopped a
  prune after one round with entries still past their retention, which is a silent under-delete and
  worse than the throw it would be avoiding. The REST prune endpoint takes a batch size from the
  request body, so this was reachable from outside.

- **`DotNetBoost.Auditing.EntityFrameworkCore`** — the capture and the store.
  - A `SaveChangesInterceptor` that records `Modified` and `Deleted` entities **in the caller's own
    save**, so the change and its trail share one transaction with nothing opened to arrange it.
  - Creations with a store-generated key are deferred to a second save, because the id does not
    exist until the INSERT has run — and the interceptor owns a transaction across both when the
    caller has none. A failure writing the deferred entry rolls the creation back with it, which is
    tested against a real database.
  - `EfCoreAuditStore`: paged reads clamped by the engine, `Id` as the ordering tiebreaker so paging
    a busy trail is stable, UTC converters so timestamps come back as UTC rather than Unspecified,
    and set-based deletes that remove the property rows explicitly rather than trusting a cascade
    the database may not be enforcing.
  - `EfCoreEntityKeyAccessor` reads keys from the model, so a fluently configured or shadow key
    works where the convention cannot see one.
  - `ApplyAuditing()` maps both tables with four indexes: the per-entity read, the actor read, the
    prune scan and the correlation lookup.
- **`DotNetBoost.Auditing.MongoDb`** — the document store, proven against MongoDB 7.
  - **One collection with the property changes embedded**, deliberately unlike the relational
    stores. Their reason for a second table was indexability, and MongoDB indexes array fields
    natively, so `Changes.PropertyName` gets a multikey index and the argument does not carry over.
    Embedding also makes one insert write a complete entry, and makes deleting an entry take its
    changes with it.
  - The entry's id is the document `_id` as a **standard** UUID, not the driver's legacy binary
    subtype, which other drivers and the shell read as a different value. `Action` is stored as its
    name rather than its number.
  - **No global class map is registered.** The driver's registry is static and process-wide, so the
    documents are this package's own attribute-annotated types rather than maps over the Core
    models — a test asserts no map exists for them.
  - `WithSession(session)` for atomicity with your own work, which needs a replica set. BSON dates
    hold milliseconds, so timestamps here are coarser than the relational stores' ticks; both are
    documented in `docs/limitations.md`.
- **`DotNetBoost.Auditing.Dapper`** — the store for applications without EF Core.
  - The same two tables in the same shape as the EF Core store, so **one database serves either** —
    proved by a test that writes with one store and reads with the other, in both directions,
    including GUID, timestamp and boolean representations on SQLite.
  - `WithTransaction(tx)`, or an `IDbTransaction` in the scope, is how a change and its trail commit
    together. Without one the entry is written when `AppendAsync` is called, which is the opposite of
    the EF Core store and is documented rather than smoothed over.
  - `DapperSchema.EnsureCreatedAsync` / `Script(dialect)` for SQL Server, PostgreSQL and SQLite, with
    the column widths taken from the same Core constants the EF Core configuration uses, so the two
    cannot drift. Only ever CREATEs.
  - **The store converts the identity columns itself.** SQLite has no GUID type and returns the
    `TEXT` it stored, and Dapper cannot convert a string to a `Guid` because `Guid` is not
    `IConvertible` — it misses the fallback that gets `DateTime` and `bool` across the same gap. The
    alternative, a global `SqlMapper` type handler, would change how every `Guid` in the host
    application is read, so the store reads those columns as they come instead.
  - Timestamps are stamped `DateTimeKind.Utc` on the way out, matching the EF Core store's value
    converter, and the property rows are deleted explicitly rather than trusting a cascade SQLite
    does not enforce by default.
- **`DotNetBoost.Auditing.API`** — the HTTP surface.
  - `MapAuditEndpoints()`: a filtered, paged read and a single-entry read, plus opt-in erasure and
    prune endpoints. Every read is bounded by the engine and the response reports the page size it
    actually served, so a client that asked for more finds out.
  - **Authorization is required by default**, unlike the sibling packages, which map anonymously and
    leave it to the application. A trail says who changed what and when; the failure mode of getting
    that wrong is a quiet disclosure rather than a broken feature, so opting out
    (`RequireAuthorization = false`) has to be written down.
  - **The erasure and prune endpoints are not mapped at all** unless asked for — absent rather than
    merely secured. `DestructivePolicy` is required on top of `Policy` rather than instead of it, so
    it is impossible to configure a destructive endpoint that is easier to reach than the reads.
  - **Discovery endpoints.** `GET /api/audit/entities` lists the declared entities and
    `GET /api/audit/entities/{entityName}` describes one entity's properties and the rule each
    falls under — `Record`, `Redact` or `Ignore`. Neither returns anything recorded, both sit
    inside the read group so the same authorization covers them, and `MapDiscovery = false` turns
    them off. Without them a client filtering by `entityName` is filtering by a name somebody typed
    out of the source, and which properties are redacted — the one thing a UI has to render
    differently — can only be learned by waiting for a change to one of them. `audited` is asked of
    the engine per request rather than worked out from the attributes, so the kill switch and
    opt-in mode show up as an entity that is not audited instead of as an unexplained empty trail.
  - The entity list also publishes **`maxPageSize`**, the bound every read is clamped to. A limit
    a client has to be told out of band is one it eventually has wrong, and the dashboard held its
    own copy of this number until now.
  - The dashboard uses all of it: the entity filter is a list of the declared entities rather than
    a text box, a filtered trail shows that entity's properties with their rules beside it, and the
    page-size selector offers what the engine will actually serve. None of it is written out in the
    client, so it cannot drift from the server.
  - `UseHttpContextActor()` records the request's `NameIdentifier` claim, preferring it to the
    display name: a name can be changed by the person it names, which is the wrong key for a record
    of who acted. Outside a request, or unauthenticated, the actor stays honestly `null`.
  - `AuditAction` is serialized by name, `total` is `null` when no count was taken rather than zero,
    and a redacted value is absent from the response body — asserted against the whole body, not the
    parsed shape.
- **`AuditWrite.CorrelationId`** — a capture source can stamp the value itself. The ambient
  `Activity` is not a good enough default on its own: outside a request there is none, so every
  entry would get an id of its own; inside one there is exactly one, so two separate saves would
  look like a single edit. The interceptor stamps one value per `SaveChanges`.
- **`AuditingOptions.RecordUpdatesWithoutBeforeImage`** (default `true`) — `db.Update(entity)` on an
  entity the context never loaded leaves EF nothing to diff against, so such an entry records the
  new values with no old ones instead of recording nothing. An auditing library that silently keeps
  no trail for a common EF pattern is worse than one that keeps a partial trail and says so.

### Fixed
- **The Dapper store was broken on PostgreSQL.** Dapper rewrites `IN @Ids` into
  `IN (@Ids1, @Ids2, …)` on SQL Server and SQLite and **does not do it at all on Npgsql**, so
  PostgreSQL was handed `IN $1` and refused it: every read that loaded property changes, and every
  delete, failed. Nothing in the C# says which engine is underneath, so the SQLite unit suite passed
  it cheerfully — the integration suite found it on its first run. `AuditStatements.AnyOf` and
  `NoneOf` now spell the predicate per dialect, using PostgreSQL's own `= ANY(@Ids)` / `<> ALL(@Ids)`,
  which is also one parameter rather than one per id and so has no 2100-parameter ceiling.

### Added — testing
- **`DotNetBoost.Auditing.IntegrationTests`** — 202 tests against **PostgreSQL 16, SQL Server 2022
  and MongoDB 7 (as a replica set)** in Testcontainers.
  - A **conformance suite**: one set of contract tests inherited once per store and engine, so all
    five combinations are shown answering the same questions the same way. The one place the stores
    legitimately differ — when an appended entry becomes durable — is a `FlushAsync` hook each
    subclass implements, so the difference is written down rather than hidden.
  - The interceptor's atomicity guarantee against PostgreSQL rather than SQLite, including forcing
    the deferred audit write to fail after the row's INSERT succeeded and asserting the row is gone.
  - Both relational DDL scripts **executed**, with their indexes, cascade and column widths asserted
    against each server's own catalogue — they had previously been checked by searching their text.
  - Cross-store compatibility on PostgreSQL, whose real `uuid` and `timestamptz` types the two
    stores reach by different routes.
  - MongoDB indexes read back from the server, the multikey query the embedding decision rests on,
    and `WithSession` committing and aborting a transaction.
  - **It fails without Docker rather than skipping**, because a container suite that skips silently
    reports green and the stores it exists to prove would go on looking tested.
- CI runs it as a job of its own, and a release now waits on it.
- **The test projects now follow the suite's layout**, organised by kind of test rather than by
  package: `TestSupport`, `UnitTests`, `ProviderTests`, `ApiTests`, `IntegrationTests` — the same
  five `DotNetBoost.Settings`, `.Media` and `.MultiLingual` use. Three per-package projects became
  one `ProviderTests`, which is what lets the stores be tested against each other.
  - **`InMemoryAuditStore` in `TestSupport` replaces the hand-written fake, and sits the contract
    suite.** The Core engine's tests are built on it, and a test built on a double is only worth
    something if the double behaves like the real thing. The old fake was held to no standard at
    all; one engine test turned out to be relying on it being unrealistic, and said so the moment
    the double started copying on write the way a database does.
  - `StoreConformance` moved to `TestSupport`, so the same 28 contract tests run over SQLite with
    nothing installed *and* over the three real engines in containers.
  - **`EntityAddressingConformance`** — the Entity Addressing v1 suite as an abstract class an
    application derives from to prove two DotNetBoost libraries address entities identically. The
    agreement had rested on three implementations happening to match, with no test anywhere.

### Added — running it
- **`samples/SampleApp`** — a product catalogue that keeps a complete trail, where the interesting
  thing is how little of it is about auditing: three attributes on `Product`, two lines at startup,
  and nothing in any endpoint. Each endpoint demonstrates one thing — the deferred key on a
  creation, only-what-moved on an update, an `[AuditIgnore]` counter that records nothing, a trail
  that outlives the row it describes, and a set-based `ExecuteUpdate` the change tracker never sees
  recorded explicitly through `IAuditManager` — rounded in the statement *and* in the entry, by the
  same rule, so the recorded new value is exactly what the column ends up holding.
  - **No authentication and no authorization.** `SystemActorAccessor.cs` records every entry
    against `"system"`, and `MapAuditEndpoints` is opened with `RequireAuthorization = false`
    because its default is *on*. Both are documented as nothing to copy: a constant actor is a lie
    dressed as an answer in any application that has users — which is why the library's own default
    returns `null` — and the opt-out serves the whole trail to anyone who can reach the port.
- **`samples/SampleApp.Dapper`** — the same API over the Dapper store. The same routes, the same
  request and response bodies (literally the same DTO files) and the same two entities, so
  `clients/dashboard` can be pointed at either; what differs is that **every entry is written by
  hand**, because there is no change tracker to read.
  - The before-image comes from a `SELECT` in the `PUT`, which is the other half of what the
    explicit path costs: a blind `UPDATE` is one round trip cheaper and records nothing worth
    reading.
  - `Data/UnitOfWork.cs` puts an `IDbTransaction` in the request scope, which `UseDapper(...)`
    resolves when it builds its store — so a row's `UPDATE` and its entry's `INSERT`s commit
    together with nothing in the endpoints saying so. `POST /api/products/{id}/fail` writes both and
    throws, and leaves **neither** behind.
  - `DeclareEntitiesFrom` is not optional here, and the sample says why in three places: redaction
    for writes addressed by name, `StockCheck`'s own retention for the pruner, and the discovery
    endpoint the dashboard's model page reads.
- **`samples/SampleApp.MongoDb`** — the same API again over the MongoDB store, with the same
  explicit recording almost line for line: the explicit path costs the same whatever the engine.
  - An entry is **one document** with its property changes embedded, so a single insert writes a
    complete entry and a prune takes the changes with it.
  - The atomicity window is **shown rather than hidden**. The AppHost runs a standalone `mongod`,
    where a transaction is unavailable, so `POST /api/products/{id}/fail` changes a price, commits
    it, and throws before recording — leaving a price that moved and a trail that says it did not.
    That is the explicit path's real failure mode; the README has the one-node replica set and the
    `WithSession` that close it.
- **`aspire/`** — an AppHost that starts PostgreSQL, MongoDB, all three sample APIs and the
  dashboard together and injects every address, plus the shared ServiceDefaults. Each sample's trail
  lives in the **same** database as that sample's own data, which is the design rather than a
  convenience: it is what lets a change and its entry commit in one transaction. The Dapper sample
  takes a second database on the same PostgreSQL server, so pgweb reaches both and the two schemas
  can be compared — they are identical, which is exactly the claim that store makes.
- **`clients/dashboard`** — a Nuxt 4 trail browser: filter by entity, key, action, actor and window;
  page through; open an entry; read one product's history beside the product.
  - The audit endpoints require authorization, so the dashboard needs an identity — and
    `server/api/[...path].ts` attaches it **server-side**. An identity shipped to the browser would
    let anyone with the page read the whole trail.
  - The UI distinguishes the three absences a trail viewer usually conflates: a redacted value
    (withheld on purpose), a `null` (never stored), and `total: null` (not counted, which is not
    zero — paging falls back to "there might be more").

### Documentation
- **The README opens with a runnable quick start.** It used to open with the three capture
  sources, the model attributes, bounded reads and retention, so the first thing a reader met was
  the design rather than a working trail. It now follows the shape `DotNetBoost.Settings`,
  `.Media` and `.MultiLingual` use — quick start, using it in your own code, using your existing
  database, what else it can do, the demo, packages — and each piece of reasoning it used to carry
  is a row in its guide table pointing at the page that already held it in full: `scope.md`,
  `stores.md`, `limitations.md`, `rest-api.md`. "What it is, and what it is not" stays, trimmed to
  the table and one paragraph, because it is what stops someone adopting this for request logging.
  - The quick start is an application that was built and run, not a sketch: every C# block in the
    file compiles against `src/`, and the trail in its last step is that run's own response, with
    the fields it trims named under the block. Because nothing is on NuGet yet it adds project
    references and says what those three lines become once the packages are published, rather than
    printing a `dotnet add package` that cannot work today.
  - Two of its snippets were wrong and are corrected. Reads and prunes were still shown on
    `reader.` and `pruner.`, which the merge into `IAuditManager` removed, and
    `UpdatedAsync(changes, ct)` does not compile at all — the second positional parameter is
    `metadata` — so every explicit call now passes `ct: ct`.

- **`docs/configuration-reference.md`** — every builder method, every option on
  `AuditingOptions` with its default, the attributes, each store's own options, `AuditEndpointOptions`
  and what `Build()` refuses. It was written because eight builder methods and four options had no
  page at all: `WithRetention`, `WithPageSize`, `WithMaxValueLength`,
  `WithoutCreatedAndDeletedValues`, `DisableRecording`, `UseActorAccessor`, `UseEntityKeyAccessor`
  and `UseCustomStore`, and `Enabled`, `RecordCreatedValues`, `RecordDeletedValues` and
  `DefaultPageSize`. The security defaults that differ from the sibling packages carry their reason
  in the table, and `DestructivePolicy` says it is required *on top of* `Policy`.
- **`docs/architecture.md`** — the layer diagram, the engine's three internal classes, and the
  things that were in the code and nowhere else: that every rule is applied in `AuditRecorder` so no
  capture source can forget one, that `IAuditStore` is deliberately dumb and has **no update verb**,
  that `DeleteOlderThanAsync` takes an `AuditPruneScope` because a longer per-entity retention must
  be excluded from the global sweep rather than caught by it, and that durability — the one
  difference the store contract cannot hide — is a `FlushAsync` hook in the conformance suite rather
  than behaviour left unwritten. Plus each package's real dependency set, the repository layout and
  how the suites are run.
  - Both pages were checked against the tree rather than written from memory: every member named
    resolves in `src/`, every stated default matches its field initialiser, the store has exactly
    seven verbs, and every path in the layout tree exists.
  - `scope.md` §§1–3 and §10 stay where they are, though an architecture page would otherwise take
    them. Those section numbers are cited from the docs index, the README, this file and
    `IAuditManager`'s XML docs, so renumbering would break a dozen references to buy a tidier split.
- **The docs index no longer advertises holes that are not there.** Its "Still to write" table
  listed pages with nothing beside them, so a reader looking for redaction, retention, recording or
  the read verbs was told the page does not exist — when each is written, in `scope.md` §§6–9. Every
  planned page now names where to read that material today. The three sample READMEs it links were
  missing from it.
- **The three sample READMEs are on one skeleton**, the one the sibling libraries' samples use, so a
  reader who has read one knows where to look in the next. `SampleApp` had no "trying it" section at
  all and a `curl` block orphaned inside its authorization section; that is now the start of a tour
  which was **run** against a throwaway PostgreSQL and says what came back, and the security caveat
  moved to the end where the siblings keep theirs. The Dapper page promised "two things" and listed
  three; the MongoDB page's four sections became one, keeping Atomicity on its own because it is why
  that sample exists. Both claimed the shared DTOs are compiled into "both projects" — the csproj
  files link them into all three.

With these two pages the documentation set matches the suite's. `architecture.md`,
`configuration-reference.md`, `aspire.md`, `dashboard.md` and `rest-api.md` are in all three sibling
libraries and `limitations.md` in two of them. `scope.md`, `stores.md` and `testing.md` have no
counterpart there, deliberately — `stores.md` is named for what the API calls them (`IAuditStore`,
`UseCustomStore`), and the other two carry material the siblings never had to write down.

### Notes
- The library depends on no other DotNetBoost package and names none of them. Composition with
  Settings, Media and MultiLingual is application code, worked out in `dotnetboost-sample`.
- Scope, and what is deliberately left out, is in [docs/scope.md](docs/scope.md); what the library
  cannot do is in [docs/limitations.md](docs/limitations.md).
