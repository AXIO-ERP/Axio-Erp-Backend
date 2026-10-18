using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using FluentAssertions;

namespace Nexora.Api.IntegrationTests;

[Collection("api")]
public sealed class WarehouseEndpointsTests(NexoraApiFactory factory)
{
    private readonly HttpClient _client = factory.CreateClient();

    private static string NewCode() => "T" + Guid.NewGuid().ToString("N")[..10];

    [Fact]
    public async Task Create_returns_201_with_envelope_and_location()
    {
        var code = NewCode();

        var response = await _client.PostAsJsonAsync("/api/v1/warehouses", new { code, name = "Main", address = (string?)null });

        response.StatusCode.Should().Be(HttpStatusCode.Created);
        response.Headers.Location.Should().NotBeNull();

        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        body.GetProperty("success").GetBoolean().Should().BeTrue();
        body.GetProperty("data").GetProperty("code").GetString().Should().Be(code.ToUpperInvariant());
        body.GetProperty("error").ValueKind.Should().Be(JsonValueKind.Null);
    }

    [Fact]
    public async Task Duplicate_code_returns_409_with_error_code()
    {
        var code = NewCode();
        await _client.PostAsJsonAsync("/api/v1/warehouses", new { code, name = "First" });

        var response = await _client.PostAsJsonAsync("/api/v1/warehouses", new { code = code.ToLowerInvariant(), name = "Second" });

        response.StatusCode.Should().Be(HttpStatusCode.Conflict);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        body.GetProperty("success").GetBoolean().Should().BeFalse();
        body.GetProperty("error").GetProperty("code").GetString().Should().Be("WAREHOUSE_CODE_EXISTS");
        body.GetProperty("error").GetProperty("traceId").GetString().Should().NotBeNullOrEmpty();
    }

    [Fact]
    public async Task Invalid_payload_returns_400_with_field_details()
    {
        var response = await _client.PostAsJsonAsync("/api/v1/warehouses", new { code = "", name = "" });

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        body.GetProperty("error").GetProperty("code").GetString().Should().Be("VALIDATION_ERROR");

        var fields = body.GetProperty("error").GetProperty("details").EnumerateArray()
            .Select(d => d.GetProperty("field").GetString()).ToList();
        fields.Should().Contain("code").And.Contain("name");
    }

    [Fact]
    public async Task Unknown_id_returns_404()
    {
        var response = await _client.GetAsync($"/api/v1/warehouses/{Guid.NewGuid()}");
        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task List_returns_paging_meta()
    {
        await _client.PostAsJsonAsync("/api/v1/warehouses", new { code = NewCode(), name = "Listed" });

        var response = await _client.GetAsync("/api/v1/warehouses?page=1&pageSize=5&sort=-name");

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        body.GetProperty("meta").GetProperty("pageSize").GetInt32().Should().Be(5);
        body.GetProperty("meta").GetProperty("totalCount").GetInt32().Should().BeGreaterThan(0);
    }

    [Fact]
    public async Task Ready_health_check_is_healthy()
    {
        var response = await _client.GetAsync("/health/ready");
        response.StatusCode.Should().Be(HttpStatusCode.OK);
    }
}
