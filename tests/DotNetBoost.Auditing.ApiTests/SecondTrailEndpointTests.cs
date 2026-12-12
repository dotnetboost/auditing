using DotNetBoost.Auditing.API;
using DotNetBoost.Auditing.Core;
using DotNetBoost.Auditing.Core.Interfaces;
using DotNetBoost.Auditing.Core.Models;
using DotNetBoost.Auditing.EntityFrameworkCore;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace DotNetBoost.Auditing.ApiTests;

/// <summary>An entity only the second trail knows about.</summary>
public class Shipment
{
    public int Id { get; set; }
    public string Carrier { get; set; } = "";
}

public class SecondDbContext(DbContextOptions<SecondDbContext> options) : DbContext(options)
{
    public DbSet<Shipment> Shipments => Set<Shipment>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        ArgumentNullException.ThrowIfNull(modelBuilder);
        modelBuilder.ApplyAuditing();
        base.OnModelCreating(modelBuilder);
    }
}

/// <summary>
/// A second copy of the library — its own <c>DbContext</c>, its own container — served over HTTP
/// with <see cref="AuditEndpointOptions.Container"/> and <see cref="AuditEndpointOptions.RequestServices"/>.
/// Before those existed every route resolved from <see cref="HttpContext.RequestServices"/>, so a
/// second trail's routes served the main trail.
/// </summary>
public sealed class SecondTrailEndpointTests : IAsyncLifetime
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private static readonly object ScopeKey = new();

    private readonly SettableTime _time = new();
    private SqliteConnection _mainConnection = null!;
    private SqliteConnection _secondConnection = null!;
    private ServiceProvider _second = null!;
    private IHost _host = null!;
    private HttpClient _client = null!;

    public async Task InitializeAsync()
    {
        _mainConnection = new SqliteConnection("DataSource=:memory:");
        _mainConnection.Open();
        _secondConnection = new SqliteConnection("DataSource=:memory:");
        _secondConnection.Open();

        var mainConnection   = _mainConnection;
        var secondConnection = _secondConnection;

        // The second trail, in a container the application builds itself.
        var second = new ServiceCollection();
        second.AddSingleton<TimeProvider>(_time);
        second.AddDbContext<SecondDbContext>((sp, o) => o.UseSqlite(secondConnection).UseAuditing(sp));
        second.AddAuditing()
              .UseEntityFrameworkCore<SecondDbContext>()
              .DeclareEntity<Shipment>()
              .Build();
        _second = second.BuildServiceProvider();

        var secondRoot = _second;

        _host = await new HostBuilder()
            .ConfigureWebHost(web => web
                .UseTestServer()
                .ConfigureServices(services =>
                {
                    services.AddRouting();
                    services.AddAuthentication(TestAuthHandler.SchemeName)
                        .AddScheme<AuthenticationSchemeOptions, TestAuthHandler>(TestAuthHandler.SchemeName, null);
                    services.AddAuthorization();

                    services.AddSingleton<TimeProvider>(_time);
                    services.AddDbContext<ApiDbContext>((sp, o) => o.UseSqlite(mainConnection).UseAuditing(sp));
                    services.AddAuditing()
                            .UseEntityFrameworkCore<ApiDbContext>()
                            .DeclareEntity<Product>()
                            .Build();
                })
                .Configure(app =>
                {
                    app.UseRouting();
                    app.UseAuthentication();
                    app.UseAuthorization();

                    app.UseEndpoints(route =>
                    {
                        route.MapAuditEndpoints(o =>
                        {
                            o.MapErasure = true;
                            o.MapPrune   = true;
                        });

                        route.MapAuditEndpoints("/api/second/audit", o =>
                        {
                            o.MapErasure      = true;
                            o.MapPrune        = true;
                            o.Container       = secondRoot;
                            o.RequestServices = http => SecondScope(http, secondRoot);
                        });
                    });
                }))
            .StartAsync();

        using (var scope = _host.Services.CreateScope())
            await scope.ServiceProvider.GetRequiredService<ApiDbContext>().Database.EnsureCreatedAsync();

        using (var scope = _second.CreateScope())
            await scope.ServiceProvider.GetRequiredService<SecondDbContext>().Database.EnsureCreatedAsync();

        _client = _host.GetTestClient();
    }

    public async Task DisposeAsync()
    {
        _client.Dispose();
        await _host.StopAsync();
        _host.Dispose();
        await _second.DisposeAsync();
        await _mainConnection.DisposeAsync();
        await _secondConnection.DisposeAsync();
    }

    /// <summary>One scope of the second container per request, disposed with the response.</summary>
    private static IServiceProvider SecondScope(HttpContext http, IServiceProvider root)
    {
        if (http.Items[ScopeKey] is IServiceScope existing)
            return existing.ServiceProvider;

        var scope = root.CreateScope();
        http.Response.RegisterForDispose(scope);
        http.Items[ScopeKey] = scope;
        return scope.ServiceProvider;
    }

    private async Task RecordMainAsync(string name, string id)
    {
        using var scope = _host.Services.CreateScope();
        await scope.ServiceProvider.GetRequiredService<IAuditManager>().For(name, id).CreatedAsync();
        await scope.ServiceProvider.GetRequiredService<ApiDbContext>().SaveChangesAsync();
    }

    private async Task RecordSecondAsync(string name, string id)
    {
        using var scope = _second.CreateScope();
        await scope.ServiceProvider.GetRequiredService<IAuditManager>().For(name, id).CreatedAsync();
        await scope.ServiceProvider.GetRequiredService<SecondDbContext>().SaveChangesAsync();
    }

    private Task<HttpResponseMessage> SendAsync(HttpMethod method, string url, object? body = null)
    {
        var request = new HttpRequestMessage(method, url)
        {
            Content = body is null ? null : JsonContent.Create(body)
        };
        request.Headers.Add("X-Test-User", "reader");
        return _client.SendAsync(request);
    }

    private async Task<List<(string Name, string Id)>> TrailAsync(string prefix)
    {
        var response = await SendAsync(HttpMethod.Get, prefix);
        response.EnsureSuccessStatusCode();

        var page = (await response.Content.ReadFromJsonAsync<AuditPageResponse>(Json))!;
        return [.. page.Entries.Select(e => (e.EntityName, e.EntityId)).OrderBy(e => e.EntityName).ThenBy(e => e.EntityId)];
    }

    [Fact]
    public async Task Each_prefix_reads_its_own_trail()
    {
        await RecordMainAsync("Product", "1");
        await RecordSecondAsync("Shipment", "7");

        Assert.Equal([("Product", "1")], await TrailAsync("/api/audit"));
        Assert.Equal([("Shipment", "7")], await TrailAsync("/api/second/audit"));
    }

    [Fact]
    public async Task One_entry_is_found_under_its_own_prefix_only()
    {
        await RecordSecondAsync("Shipment", "7");

        var response = await SendAsync(HttpMethod.Get, "/api/second/audit");
        var id = (await response.Content.ReadFromJsonAsync<AuditPageResponse>(Json))!.Entries.Single().Id;

        Assert.Equal(HttpStatusCode.OK, (await SendAsync(HttpMethod.Get, $"/api/second/audit/{id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await SendAsync(HttpMethod.Get, $"/api/audit/{id}")).StatusCode);
    }

    [Fact]
    public async Task Discovery_lists_the_entities_of_the_container_it_was_mapped_with()
    {
        async Task<string[]> NamesAsync(string prefix)
        {
            var response = await SendAsync(HttpMethod.Get, $"{prefix}/entities");
            response.EnsureSuccessStatusCode();
            var list = (await response.Content.ReadFromJsonAsync<AuditEntitiesResponse>(Json))!;
            return [.. list.Entities.Select(e => e.Name)];
        }

        Assert.Equal(["Product"], await NamesAsync("/api/audit"));
        Assert.Equal(["Shipment"], await NamesAsync("/api/second/audit"));

        Assert.Equal(HttpStatusCode.OK, (await SendAsync(HttpMethod.Get, "/api/second/audit/entities/Shipment")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await SendAsync(HttpMethod.Get, "/api/second/audit/entities/Product")).StatusCode);
    }

    [Fact]
    public async Task Erasure_under_the_second_prefix_erases_the_second_store_only()
    {
        // The same address in both trails, so the only thing choosing the store is the prefix.
        await RecordMainAsync("Shared", "1");
        await RecordSecondAsync("Shared", "1");

        var response = await SendAsync(HttpMethod.Delete, "/api/second/audit/entity/Shared/1");
        response.EnsureSuccessStatusCode();
        Assert.Equal(1, (await response.Content.ReadFromJsonAsync<DeletionResponse>(Json))!.Deleted);

        Assert.Empty(await TrailAsync("/api/second/audit"));
        Assert.Equal([("Shared", "1")], await TrailAsync("/api/audit"));
    }

    [Fact]
    public async Task Prune_under_the_second_prefix_prunes_the_second_store_only()
    {
        _time.Now = DateTimeOffset.UtcNow.AddDays(-10);
        await RecordMainAsync("Product", "1");
        await RecordSecondAsync("Shipment", "7");
        _time.Now = DateTimeOffset.UtcNow;

        var response = await SendAsync(HttpMethod.Post, "/api/second/audit/prune", new PruneRequest { OlderThanDays = 5 });
        response.EnsureSuccessStatusCode();
        Assert.Equal(1, (await response.Content.ReadFromJsonAsync<DeletionResponse>(Json))!.Deleted);

        Assert.Empty(await TrailAsync("/api/second/audit"));
        Assert.Equal([("Product", "1")], await TrailAsync("/api/audit"));
    }

    [Fact]
    public void The_default_prefix_keeps_its_endpoint_names_and_another_prefix_scopes_its_own()
    {
        // Endpoint names are global, so mapping twice used to fail on the first request with
        // "Duplicate endpoint name". The default keeps the names earlier releases published.
        var names = _host.Services.GetRequiredService<Microsoft.AspNetCore.Routing.EndpointDataSource>().Endpoints
            .Select(e => e.Metadata.GetMetadata<Microsoft.AspNetCore.Routing.IEndpointNameMetadata>()?.EndpointName)
            .OfType<string>()
            .Order(StringComparer.Ordinal)
            .ToArray();

        Assert.Equal(
            ["ApiSecondAuditDescribeAuditEntity", "ApiSecondAuditListAuditEntities", "DescribeAuditEntity", "ListAuditEntities"],
            names);
    }

    [Fact]
    public async Task A_container_without_request_services_is_refused_at_map_time()
    {
        await using var app = WebApplication.CreateBuilder().Build();

        var error = Assert.Throws<ArgumentException>(() =>
            app.MapAuditEndpoints(o => o.Container = _second));

        Assert.Contains("RequestServices", error.Message, StringComparison.Ordinal);
    }

    private sealed class SettableTime : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = DateTimeOffset.UtcNow;

        public override DateTimeOffset GetUtcNow() => Now;
    }
}
