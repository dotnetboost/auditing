using DotNetBoost.Auditing.Core;
using DotNetBoost.Auditing.Core.Interfaces;
using DotNetBoost.Auditing.Core.Metadata;
using DotNetBoost.Auditing.Core.Models;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace DotNetBoost.Auditing.API
{
    /// <summary>One property's change, as the endpoints return it.</summary>
    /// <param name="PropertyName">The property, as named on the class.</param>
    /// <param name="OldValue">Its value before, or <c>null</c> — see <paramref name="IsRedacted"/>.</param>
    /// <param name="NewValue">Its value after, or <c>null</c>.</param>
    /// <param name="IsRedacted">
    /// Whether the values were withheld because the model marks the property sensitive. When this
    /// is set, the two nulls mean "not disclosed" rather than "was empty", and a client should say
    /// so rather than render a blank.
    /// </param>
    /// <param name="IsTruncated">Whether either value was cut short at the configured limit.</param>
    public sealed record AuditChangeResponse(
        string PropertyName,
        string? OldValue,
        string? NewValue,
        bool IsRedacted,
        bool IsTruncated)
    {
        /// <summary>Maps a stored row to its wire shape.</summary>
        /// <param name="change">The stored property change.</param>
        /// <returns>The response shape.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="change"/> is <c>null</c>.</exception>
        public static AuditChangeResponse From(AuditPropertyChange change)
        {
            ArgumentNullException.ThrowIfNull(change);

            return new AuditChangeResponse(
                change.PropertyName,
                change.OldValue,
                change.NewValue,
                change.IsRedacted,
                change.IsTruncated);
        }
    }

    /// <summary>One recorded change, as the endpoints return it.</summary>
    /// <param name="Id">The entry's identity.</param>
    /// <param name="EntityName">The entity's stored name, e.g. <c>Product</c>.</param>
    /// <param name="EntityId">That entity's key.</param>
    /// <param name="Action">
    /// <c>Created</c>, <c>Updated</c> or <c>Deleted</c>. Serialized as its name rather than its
    /// number, so a client reads the trail without a lookup table and a renumbering cannot silently
    /// change what a stored response meant.
    /// </param>
    /// <param name="Actor">
    /// Who made the change, or <c>null</c> when it was never captured. <c>null</c> is not a claim
    /// about anybody — do not render it as "system".
    /// </param>
    /// <param name="CorrelationId">Ties this entry to the others of the same edit.</param>
    /// <param name="OccurredAt">When it happened. Always UTC.</param>
    /// <param name="Metadata">
    /// Whatever the application stored alongside the entry, as the string it stored. Passed through
    /// rather than parsed: the library never looked inside it, and an endpoint that started parsing
    /// it would be the first thing to break when an application put something else there.
    /// </param>
    /// <param name="Changes">
    /// The properties that moved. Empty when the read asked for entries without them, and
    /// legitimately empty for a deletion recorded without its values.
    /// </param>
    public sealed record AuditEntryResponse(
        Guid Id,
        string EntityName,
        string EntityId,
        string Action,
        string? Actor,
        string CorrelationId,
        DateTime OccurredAt,
        string? Metadata,
        IReadOnlyList<AuditChangeResponse> Changes)
    {
        /// <summary>Maps a stored entry to its wire shape.</summary>
        /// <param name="entry">The stored entry.</param>
        /// <returns>The response shape.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="entry"/> is <c>null</c>.</exception>
        public static AuditEntryResponse From(AuditEntry entry)
        {
            ArgumentNullException.ThrowIfNull(entry);

            return new AuditEntryResponse(
                entry.Id,
                entry.EntityName,
                entry.EntityId,
                entry.Action.ToString(),
                entry.Actor,
                entry.CorrelationId,
                entry.OccurredAt,
                entry.Metadata,
                [.. entry.Changes.Select(AuditChangeResponse.From)]);
        }
    }

    /// <summary>A page of a trail, as the endpoints return it.</summary>
    /// <param name="Entries">The matching entries, newest first.</param>
    /// <param name="Total">
    /// How many entries matched in total, or <c>null</c> when the read did not ask for a count.
    /// <c>null</c> means <b>not counted</b> and never zero — a client must not paginate against it.
    /// </param>
    /// <param name="Skip">The offset served.</param>
    /// <param name="Take">
    /// The page size served, <b>after clamping</b>. A client that asked for more gets the most it
    /// may have, and this is how it finds out.
    /// </param>
    public sealed record AuditPageResponse(
        IReadOnlyList<AuditEntryResponse> Entries,
        long? Total,
        int Skip,
        int Take)
    {
        /// <summary>
        /// The token to send as <c>?after=</c> for the next page, or <c>null</c> when this page is
        /// empty and the walk is over.
        /// <para>
        /// <b>Not a promise that more exist</b> — it is where this page ended. The last full page
        /// carries one, and the request after it comes back empty. Prefer it to <c>skip</c> for
        /// walking a trail: it does not get dearer with depth, and an entry arriving between two
        /// requests cannot shift a row across a page boundary and make a client see it twice.
        /// </para>
        /// </summary>
        public string? NextCursor { get; init; }

        /// <summary>Maps a page to its wire shape.</summary>
        /// <param name="page">The page.</param>
        /// <param name="skip">The offset served.</param>
        /// <returns>The response shape.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="page"/> is <c>null</c>.</exception>
        public static AuditPageResponse From(AuditPage page, int skip)
        {
            ArgumentNullException.ThrowIfNull(page);

            return new AuditPageResponse(
                [.. page.Entries.Select(AuditEntryResponse.From)],
                page.Total,
                skip,
                page.Entries.Count)
            {
                NextCursor = page.NextCursor?.ToString()
            };
        }
    }

    /// <summary>Body of <c>POST {prefix}/prune</c>.</summary>
    public sealed record PruneRequest
    {
        /// <summary>
        /// Delete entries older than this many days, whatever the configured retention. Omit to
        /// prune by the configured and declared retentions instead.
        /// </summary>
        public int? OlderThanDays { get; init; }

        /// <summary>Only this entity's entries, or omit for every entity.</summary>
        public string? EntityName { get; init; }

        /// <summary>How many entries to delete per round trip. Default 1000.</summary>
        public int BatchSize { get; init; } = 1000;
    }

    /// <summary>What a prune or an erasure did.</summary>
    /// <param name="Deleted">How many entries were deleted.</param>
    public sealed record DeletionResponse(int Deleted);

    /// <summary>How the generated endpoints are secured and which of them exist.</summary>
    public sealed class AuditEndpointOptions
    {
        /// <summary>
        /// Whether the endpoints require an authenticated caller. <b>Default <c>true</c>.</b>
        /// <para>
        /// The sibling packages map their endpoints anonymously and leave securing them to the
        /// application. This one does not, because of what the data is: a trail says who changed
        /// what and when, which is a map of an organisation's activity and, through
        /// <see cref="AuditEntry.Actor"/>, personal data about its staff. The failure mode of
        /// getting that wrong is not a broken feature, it is a quiet disclosure — so the default is
        /// the safe one and opting out has to be written down.
        /// </para>
        /// </summary>
        public bool RequireAuthorization { get; set; } = true;

        /// <summary>
        /// An authorization policy to require instead of mere authentication — <c>"AuditReader"</c>.
        /// Ignored when <see cref="RequireAuthorization"/> is off.
        /// </summary>
        public string? Policy { get; set; }

        /// <summary>
        /// Whether to map the erasure endpoints — <c>DELETE {prefix}/entity/…</c> and
        /// <c>DELETE {prefix}/actor/…</c>. <b>Default <c>false</c>.</b>
        /// <para>
        /// Not mapped rather than merely secured. Erasure is the one irreversible thing the library
        /// does, it exists for subject-access deletion requests rather than for routine use, and an
        /// HTTP verb that deletes a trail is not something to publish because a library happened to
        /// offer it.
        /// </para>
        /// </summary>
        public bool MapErasure { get; set; }

        /// <summary>
        /// Whether to map <c>POST {prefix}/prune</c>. <b>Default <c>false</c></b>, for the same
        /// reason as <see cref="MapErasure"/>: a prune deletes history, and most applications should
        /// schedule <see cref="IAuditManager.PruneAsync(int, CancellationToken)"/> rather than expose it.
        /// </summary>
        public bool MapPrune { get; set; }

        /// <summary>
        /// Whether to map the discovery endpoints — <c>GET {prefix}/entities</c> listing the
        /// declared entities and <c>GET {prefix}/entities/{entityName}</c> describing one entity's
        /// properties. <b>Default <c>true</c>.</b>
        /// <para>
        /// Neither returns anything recorded. They are mapped inside the read group, so they are
        /// covered by <see cref="RequireAuthorization"/> and <see cref="Policy"/> like the reads —
        /// and what they disclose, entity and property names, is already all over the entries that
        /// same caller may read. Turn it off if you would rather not publish the inventory, for
        /// instance where the endpoints are mapped anonymously.
        /// </para>
        /// </summary>
        public bool MapDiscovery { get; set; } = true;

        /// <summary>
        /// An <b>additional</b> policy for the erasure and prune endpoints, when they are mapped —
        /// reading a trail and destroying one are different privileges.
        /// <para>
        /// It is required <i>on top of</i> <see cref="Policy"/>, not instead of it: the destructive
        /// endpoints are nested inside the read group, so a caller must satisfy both. That is the
        /// safe direction — it is impossible to configure a destructive endpoint that is easier to
        /// reach than the reads, and any authorization an application adds to the group this method
        /// returns covers every endpoint in it rather than only the harmless ones.
        /// </para>
        /// <para>
        /// So grant the destructive role the read policy as well. If the two must be genuinely
        /// disjoint, map the endpoints twice under different prefixes with different options.
        /// </para>
        /// </summary>
        public string? DestructivePolicy { get; set; }

        /// <summary>
        /// The container the trail is registered in, read once at map time — for the discovery
        /// routes' <c>AuditModelRegistry</c>. <c>null</c>, the default:
        /// <see cref="IEndpointRouteBuilder.ServiceProvider"/>, the application's own container.
        /// <para>
        /// Set it, with <see cref="RequestServices"/>, to serve a <b>second trail</b>: one bound to
        /// another <c>DbContext</c> in an <see cref="IServiceCollection"/> the application builds
        /// itself. Setting it without <see cref="RequestServices"/> throws at map time, because the
        /// discovery routes would list one container's entities while the reads query another's
        /// store.
        /// </para>
        /// </summary>
        public IServiceProvider? Container { get; set; }

        /// <summary>
        /// Where each request's <see cref="IAuditManager"/> and <see cref="AuditingOptions"/> come
        /// from — typically a scope of <see cref="Container"/> the application creates per request.
        /// <c>null</c>, the default: <see cref="HttpContext.RequestServices"/>. Required when
        /// <see cref="Container"/> is set.
        /// <para>
        /// Every route follows it, the destructive ones included, so a second trail mapped with
        /// <see cref="MapErasure"/> or <see cref="MapPrune"/> erases and prunes its own store only.
        /// </para>
        /// </summary>
        public Func<HttpContext, IServiceProvider>? RequestServices { get; set; }
    }

    /// <summary>Minimal-API endpoints over a trail.</summary>
    public static class AuditEndpoints
    {
        /// <summary>
        /// Maps the read endpoints under <c>/api/audit</c>, and the destructive ones if asked:
        /// <code>
        /// app.MapAuditEndpoints();                                  // reads, authorized
        /// app.MapAuditEndpoints(o =&gt; o.Policy = "AuditReader");     // reads, under a policy
        /// </code>
        /// <list type="bullet">
        /// <item><description><c>GET {prefix}</c> — a filtered, paged page of the trail, newest first. Page with <c>?after=</c>.</description></item>
        /// <item><description><c>GET {prefix}/{id}</c> — one entry with its property changes.</description></item>
        /// <item><description><c>GET {prefix}/entities</c> — the declared entities. No entries.</description></item>
        /// <item><description><c>GET {prefix}/entities/{entityName}</c> — one entity's properties and their rules.</description></item>
        /// <item><description><c>DELETE {prefix}/entity/{entityName}/{entityId}</c> — erase one entity's trail. Opt-in.</description></item>
        /// <item><description><c>DELETE {prefix}/actor?actor=…</c> — erase one actor's entries. Opt-in.</description></item>
        /// <item><description><c>POST {prefix}/prune</c> — apply retention. Opt-in.</description></item>
        /// </list>
        /// <para>
        /// Every read is bounded by the engine: <c>take</c> is clamped to the configured maximum and
        /// an omitted <c>take</c> is the configured default, never "all of them". The page reports
        /// the size it actually served.
        /// <para>
        /// Walk a trail with <c>?after=</c> and the <c>nextCursor</c> each page returns, rather than
        /// with <c>?skip=</c>: an offset makes the database read and discard everything before the
        /// page, and shifts under a client while entries are arriving. Sending both is a
        /// <c>400</c>.
        /// </para>
        /// </para>
        /// </summary>
        /// <param name="endpoints">The route builder.</param>
        /// <param name="configure">Security and which endpoints exist. Optional.</param>
        /// <returns>The route group, so an application can add its own metadata or filters.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="endpoints"/> is <c>null</c>.</exception>
        public static RouteGroupBuilder MapAuditEndpoints(
            this IEndpointRouteBuilder endpoints,
            Action<AuditEndpointOptions>? configure = null) =>
            endpoints.MapAuditEndpoints(DefaultPrefix, configure);

        private const string DefaultPrefix = "/api/audit";

        /// <summary>
        /// As <see cref="MapAuditEndpoints(IEndpointRouteBuilder, Action{AuditEndpointOptions})"/>,
        /// under a prefix of your own.
        /// </summary>
        /// <param name="endpoints">The route builder.</param>
        /// <param name="prefix">The base path, e.g. <c>/admin/audit</c>.</param>
        /// <param name="configure">Security, which endpoints exist and which container serves them. Optional.</param>
        /// <returns>The route group.</returns>
        /// <remarks>
        /// A second trail — another <c>DbContext</c> with a container of its own — is served by
        /// naming that container:
        /// <code>
        /// endpoints.MapAuditEndpoints("/api/admin/audit", o =&gt;
        ///     {
        ///         o.Container       = second.Root;
        ///         o.RequestServices = http =&gt; http.RequestServices.GetRequiredService&lt;SecondScope&gt;().Services;
        ///     });
        /// </code>
        /// </remarks>
        /// <exception cref="ArgumentNullException"><paramref name="endpoints"/> is <c>null</c>.</exception>
        /// <exception cref="ArgumentException">
        /// <paramref name="prefix"/> is empty, or <see cref="AuditEndpointOptions.Container"/> is set
        /// without <see cref="AuditEndpointOptions.RequestServices"/>.
        /// </exception>
        public static RouteGroupBuilder MapAuditEndpoints(
            this IEndpointRouteBuilder endpoints,
            string prefix,
            Action<AuditEndpointOptions>? configure = null)
        {
            ArgumentNullException.ThrowIfNull(endpoints);
            ArgumentException.ThrowIfNullOrWhiteSpace(prefix);

            var options = new AuditEndpointOptions();
            configure?.Invoke(options);

            if (options.Container is not null && options.RequestServices is null)
            {
                throw new ArgumentException(
                    "AuditEndpointOptions.Container is set but RequestServices is not. The discovery routes " +
                    "would list the entities of one container while the reads query the store of another " +
                    "(HttpContext.RequestServices). Set RequestServices to resolve from a scope of the container.",
                    nameof(configure));
            }

            var container = options.Container ?? endpoints.ServiceProvider;
            var routes    = new AuditRoutes(options.RequestServices ?? DefaultRequestServices);

            // Endpoint names must be unique across the application, so a mapping under another
            // prefix — a second trail, or the same trail under a second set of policies — scopes its
            // own. The default prefix keeps the names earlier releases published.
            var trimmed = prefix.TrimEnd('/');
            var names   = string.Equals(trimmed, DefaultPrefix, StringComparison.OrdinalIgnoreCase)
                ? string.Empty
                : NameScope(trimmed);

            var group = endpoints.MapGroup(trimmed)
                .WithTags("Audit")
                .AddEndpointFilter<AuditProblemFilter>();

            if (options.RequireAuthorization)
            {
                if (options.Policy is { Length: > 0 } policy)
                    group.RequireAuthorization(policy);
                else
                    group.RequireAuthorization();
            }

            group.MapGet("/", routes.QueryAsync)
                .WithSummary("A page of the trail, filtered, newest first. Always bounded.")
                .ProducesProblem(StatusCodes.Status400BadRequest);

            group.MapGet("/{id:guid}", routes.GetAsync)
                .WithSummary("One entry with its property changes.")
                .ProducesProblem(StatusCodes.Status404NotFound);

            if (options.MapDiscovery)
                RegisterDiscovery(group, container, routes, names);

            if (options.MapErasure)
            {
                var erasure = Destructive(group, options);

                erasure.MapDelete("/entity/{entityName}/{entityId}", routes.EraseEntityAsync)
                    .WithSummary("Erases one entity's entire trail. Irreversible.")
                    .ProducesProblem(StatusCodes.Status400BadRequest);

                erasure.MapDelete("/actor", routes.EraseActorAsync)
                    .WithSummary("Erases every entry recorded against one actor. Irreversible.")
                    .ProducesProblem(StatusCodes.Status400BadRequest);
            }

            if (options.MapPrune)
            {
                Destructive(group, options)
                    .MapPost("/prune", routes.PruneAsync)
                    .WithSummary("Deletes entries past their retention. Irreversible.")
                    .ProducesProblem(StatusCodes.Status400BadRequest);
            }

            return group;
        }

        /// <summary>
        /// <c>GET {prefix}/entities</c> and <c>GET {prefix}/entities/{entityName}</c> — which
        /// entities are declared and what the model says about their properties, so a client can
        /// build a filter or render a trail from the model instead of from the entries it happens
        /// to have seen.
        /// </summary>
        /// <remarks>
        /// Only what cannot change is read once here: the declared entities and the attributes on
        /// them, which are fixed for the life of the process. Everything the <b>options</b> decide
        /// — the page bound, the fallback retention, whether an entity is audited at all — is
        /// resolved per request, so the answer describes the engine as it is now rather than as it
        /// was when the routes were mapped.
        /// </remarks>
        private static void RegisterDiscovery(
            RouteGroupBuilder group,
            IServiceProvider container,
            AuditRoutes routes,
            string names)
        {
            var registry = container.GetRequiredService<AuditModelRegistry>();

            var declared = registry.EntityTypes
                .Select(pair => DeclaredEntity.From(pair.Key, pair.Value))
                .OrderBy(e => e.Name, StringComparer.Ordinal)
                .ToList();

            var byName = declared.ToDictionary(e => e.Name, StringComparer.Ordinal);

            group.MapGet("/entities", (HttpContext http) =>
            {
                var (audit, options) = routes.Engine(http);

                return TypedResults.Ok(new AuditEntitiesResponse(
                    MaxPageSize: options.MaxPageSize,
                    Entities:    [.. declared.Select(e => e.Describe(audit, options))]));
            })
                .WithName($"{names}ListAuditEntities")
                .WithSummary("The declared entities and the page bound. Returns nothing recorded.")
                .Produces<AuditEntitiesResponse>();

            group.MapGet("/entities/{entityName}", Results<Ok<AuditEntitySchema>, NotFound> (
                HttpContext http,
                string entityName) =>
            {
                // 404 rather than an empty description: an entity nothing was declared for has no
                // properties the engine knows about, and answering with an empty list would read
                // as "declared, and has no properties", which is a different and wrong thing.
                if (!byName.TryGetValue(entityName, out var entity))
                    return TypedResults.NotFound();

                var properties = AuditSchema.Describe(entity.Type)
                    .Select(p => new AuditPropertyDescriptor(
                        Name:     p.Name,
                        Type:     p.ClrType,
                        Nullable: p.IsNullable,
                        Rule:     p.Rule.ToString()))
                    .ToList();

                var (audit, options) = routes.Engine(http);
                var described        = entity.Describe(audit, options);

                return TypedResults.Ok(new AuditEntitySchema(
                    Name:            described.Name,
                    ClrType:         described.ClrType,
                    Audited:         described.Audited,
                    RetentionDays:   described.RetentionDays,
                    HasOwnRetention: described.HasOwnRetention,
                    Properties:      properties));
            })
            .WithName($"{names}DescribeAuditEntity")
            .WithSummary("One entity's properties and the rule each falls under. Returns nothing recorded.")
            .Produces<AuditEntitySchema>()
            .ProducesProblem(StatusCodes.Status404NotFound);
        }

        /// <summary>
        /// One declared entity's fixed facts, read at map time. Everything configuration has a say
        /// in is left to <see cref="Describe"/>.
        /// </summary>
        private sealed record DeclaredEntity(
            string Name,
            Type Type,
            bool OptedIn,
            bool Ignored,
            TimeSpan? OwnRetention)
        {
            public static DeclaredEntity From(string name, Type type)
            {
                var plan = AuditPlan.For(type);
                return new DeclaredEntity(name, type, plan.OptedIn, plan.Ignored, plan.Retention);
            }

            /// <summary>
            /// The entity as it stands now.
            /// <para>
            /// <c>Audited</c> is asked of <see cref="IAuditManager"/> rather than worked out from
            /// the attributes here, so that one definition of "audited" serves both the audit
            /// and anything reading this endpoint.
            /// </para>
            /// </summary>
            public AuditEntityDescriptor Describe(IAuditManager audit, AuditingOptions options) =>
                new(Name:            Name,
                    ClrType:         Type.Name,
                    Audited:         audit.IsAudited(Type),
                    OptedIn:         OptedIn,
                    Ignored:         Ignored,
                    RetentionDays:   (OwnRetention ?? options.Retention)?.TotalDays,
                    HasOwnRetention: OwnRetention is not null);
        }

        /// <summary>
        /// A sub-group for the endpoints that delete, so a stricter policy can cover them without
        /// loosening the reads.
        /// </summary>
        private static RouteGroupBuilder Destructive(RouteGroupBuilder group, AuditEndpointOptions options)
        {
            var destructive = group.MapGroup(string.Empty);

            if (options.RequireAuthorization && options.DestructivePolicy is { Length: > 0 } policy)
                destructive.RequireAuthorization(policy);

            return destructive;
        }

        /// <summary>
        /// A query string's empty parameter is absent, not a filter. <c>?actor=</c> means the client
        /// left the box blank, and matching entries whose actor is the empty string would return
        /// nothing and look like a bug — <c>actorMissing=true</c> is how that question is asked.
        /// </summary>
        private static string? Trimmed(string? value) =>
            string.IsNullOrWhiteSpace(value) ? null : value.Trim();

        private static IServiceProvider DefaultRequestServices(HttpContext http) => http.RequestServices;

        /// <summary>
        /// A prefix as a name scope: <c>/api/second-audit</c> → <c>ApiSecondAudit</c>. Copied from
        /// DotNetBoost.Settings rather than shared, like everything two libraries of the suite need.
        /// </summary>
        private static string NameScope(string prefix)
        {
            var sb    = new System.Text.StringBuilder(prefix.Length);
            var upper = true;

            foreach (var c in prefix)
            {
                if (!char.IsLetterOrDigit(c)) { upper = true; continue; }
                sb.Append(upper ? char.ToUpperInvariant(c) : c);
                upper = false;
            }

            return sb.ToString();
        }

        /// <summary>
        /// The route handlers, bound to the provider each request resolves the engine from — see
        /// <see cref="AuditEndpointOptions.RequestServices"/>. Instance methods rather than lambdas,
        /// so the minimal-API factory still reads every query parameter off the method's own
        /// signature and names it in the OpenAPI document.
        /// </summary>
        private sealed class AuditRoutes(Func<HttpContext, IServiceProvider> services)
        {
            public IAuditManager Manager(HttpContext http) =>
                services(http).GetRequiredService<IAuditManager>();

            public (IAuditManager Audit, AuditingOptions Options) Engine(HttpContext http)
            {
                var provider = services(http);
                return (provider.GetRequiredService<IAuditManager>(), provider.GetRequiredService<AuditingOptions>());
            }

            /// <summary>
            /// <c>GET {prefix}</c>. The filters are separate query parameters rather than a bound
            /// object so that each one is named in the OpenAPI document.
            /// </summary>
            public async Task<Ok<AuditPageResponse>> QueryAsync(
                HttpContext http,
                string? entityName,
                string? entityId,
                AuditAction? action,
                string? actor,
                bool? actorMissing,
                string? correlationId,
                DateTime? from,
                DateTime? to,
                int? skip,
                int? take,
                string? after,
                bool? includeTotal,
                bool? includeChanges,
                CancellationToken ct)
            {
                AuditCursor? cursor = null;

                if (Trimmed(after) is { } token)
                {
                    // Refused rather than ignored. A cursor that silently fell back to the first page
                    // would restart a walk from the top, and a client paging a long trail would loop
                    // over the newest page for ever without an error to explain it.
                    if (!AuditCursor.TryParse(token, out var parsed))
                    {
                        throw new ArgumentException(
                            "The 'after' cursor is not one this API issued. Send back the 'nextCursor' from a " +
                            "previous page rather than composing one, or omit it to start at the newest entry.",
                            nameof(after));
                    }

                    cursor = parsed;
                }

                var query = new AuditQuery
                {
                    EntityName     = Trimmed(entityName),
                    EntityId       = Trimmed(entityId),
                    Action         = action,
                    Actor          = Trimmed(actor),
                    ActorMissing   = actorMissing ?? false,
                    CorrelationId  = Trimmed(correlationId),
                    From           = from,
                    To             = to,
                    Skip           = skip ?? 0,
                    After          = cursor,
                    // Zero means "the configured default", which the audit applies. Passing it through
                    // rather than inventing one here keeps one definition of the page size.
                    Take           = take ?? 0,
                    IncludeTotal   = includeTotal ?? false,
                    IncludeChanges = includeChanges ?? true
                };

                var page = await Manager(http).QueryAsync(query, ct).ConfigureAwait(false);
                return TypedResults.Ok(AuditPageResponse.From(page, query.Skip < 0 ? 0 : query.Skip));
            }

            /// <summary><c>GET {prefix}/{id}</c>.</summary>
            public async Task<Results<Ok<AuditEntryResponse>, NotFound>> GetAsync(
                HttpContext http,
                Guid id,
                CancellationToken ct)
            {
                var entry = await Manager(http).GetAsync(id, ct).ConfigureAwait(false);

                return entry is null
                    ? TypedResults.NotFound()
                    : TypedResults.Ok(AuditEntryResponse.From(entry));
            }

            /// <summary><c>DELETE {prefix}/entity/{entityName}/{entityId}</c>.</summary>
            public async Task<Ok<DeletionResponse>> EraseEntityAsync(
                HttpContext http,
                string entityName,
                string entityId,
                CancellationToken ct)
            {
                var deleted = await Manager(http).EraseForAsync(entityName, entityId, ct).ConfigureAwait(false);

                // 200 with a count of zero rather than 404: an entity with no trail and an entity that
                // never existed are the same observation here, and "nothing to erase" is a successful
                // erasure.
                return TypedResults.Ok(new DeletionResponse(deleted));
            }

            /// <summary>
            /// <c>DELETE {prefix}/actor?actor=…</c> — the actor in the query string rather than in the
            /// path.
            /// </summary>
            /// <remarks>
            /// An actor is an opaque identifier the application chose, not a path segment: a subject
            /// claim can be a URI, a Windows account carries a backslash, and either can hold a
            /// character a path cannot. A query parameter encodes all of them.
            /// <para>
            /// A catch-all route would have handled slashes too, and was rejected for a different
            /// reason: it swallows trailing segments, so <c>/actor/alice/oops</c> would erase for the
            /// actor <c>"alice/oops"</c> and answer <c>200</c> with <c>"deleted": 0</c> — a typo
            /// indistinguishable from a correct request for someone with no trail, on the one endpoint
            /// where nothing can be undone.
            /// </para>
            /// </remarks>
            public async Task<Ok<DeletionResponse>> EraseActorAsync(
                HttpContext http,
                string? actor,
                CancellationToken ct)
            {
                // Missing or blank is the client's mistake, and says so as a 400 rather than erasing
                // something. AuditProblemFilter maps it; the engine would refuse it anyway.
                ArgumentException.ThrowIfNullOrWhiteSpace(actor);

                var deleted = await Manager(http).EraseForActorAsync(actor, ct).ConfigureAwait(false);
                return TypedResults.Ok(new DeletionResponse(deleted));
            }

            /// <summary><c>POST {prefix}/prune</c>.</summary>
            public async Task<Ok<DeletionResponse>> PruneAsync(
                HttpContext http,
                PruneRequest? request,
                CancellationToken ct)
            {
                var audit     = Manager(http);
                var body      = request ?? new PruneRequest();
                var batchSize = body.BatchSize;

                var deleted = body.OlderThanDays is { } days
                    ? await audit
                        .PruneOlderThanAsync(TimeSpan.FromDays(days), Trimmed(body.EntityName), batchSize, ct)
                        .ConfigureAwait(false)
                    : await audit.PruneAsync(batchSize, ct).ConfigureAwait(false);

                return TypedResults.Ok(new DeletionResponse(deleted));
            }
        }
    }
}
