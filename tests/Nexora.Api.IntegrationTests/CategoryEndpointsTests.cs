using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

using FluentAssertions;

namespace Nexora.Api.IntegrationTests;

[Collection("api")]
public sealed class CategoryEndpointsTests(NexoraApiFactory factory) : IAsyncLifetime
{
    private StockDesk _desk = null!;
    private HttpClient Http => _desk.Http;

    public async Task InitializeAsync() => _desk = await StockDesk.OpenAsync(factory);
    public Task DisposeAsync() { _desk.Dispose(); return Task.CompletedTask; }

    [Fact]
    public async Task Create_returns_201_with_a_location_and_the_category_can_be_read_back()
    {
        var name = StockDesk.Unique("Laptops-");

        var response = await Http.PostAsJsonAsync("/api/v1/categories", new { name, parentCategoryId = (int?)null });

        response.StatusCode.Should().Be(HttpStatusCode.Created);
        response.Headers.Location.Should().NotBeNull();
        var created = (await response.ReadJsonAsync()).GetProperty("data");
        created.GetProperty("name").GetString().Should().Be(name);
        created.GetProperty("parentCategoryId").ValueKind.Should().Be(JsonValueKind.Null);

        var read = await Http.GetFromJsonAsync<JsonElement>($"/api/v1/categories/{created.GetProperty("id").GetInt32()}");
        read.GetProperty("data").GetProperty("name").GetString().Should().Be(name);
    }

    [Fact]
    public async Task A_name_is_unique_whatever_its_case()
    {
        var name = StockDesk.Unique("Phones-");
        await _desk.NewCategoryAsync(name);

        var duplicate = await Http.PostAsJsonAsync("/api/v1/categories", new { name = name.ToUpperInvariant() });

        duplicate.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await duplicate.ErrorCodeAsync()).Should().Be("CATEGORY_NAME_EXISTS");
    }

    [Fact]
    public async Task A_parent_that_does_not_exist_is_a_400_that_names_the_field()
    {
        var response = await Http.PostAsJsonAsync("/api/v1/categories", new { name = StockDesk.Unique("Orphan-"), parentCategoryId = 999_999 });

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await StockDesk.ErrorFieldsAsync(response)).Should().Contain("parentCategoryId");
    }

    [Fact]
    public async Task An_empty_name_is_a_400()
    {
        var response = await Http.PostAsJsonAsync("/api/v1/categories", new { name = "  " });

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await StockDesk.ErrorFieldsAsync(response)).Should().Contain("name");
    }

    [Fact]
    public async Task Put_renames_and_moves_and_a_loop_is_refused()
    {
        var root = await _desk.NewCategoryAsync();
        var child = await _desk.NewCategoryAsync(parentId: root);
        var grandChild = await _desk.NewCategoryAsync(parentId: child);

        var renamed = await Http.PutAsJsonAsync($"/api/v1/categories/{grandChild}", new { name = StockDesk.Unique("Renamed-"), parentCategoryId = root });
        renamed.StatusCode.Should().Be(HttpStatusCode.OK);
        (await renamed.ReadJsonAsync()).GetProperty("data").GetProperty("parentCategoryId").GetInt32().Should().Be(root);

        // Moving the root under its own descendant would make a loop: a business rule, so 422.
        var loop = await Http.PutAsJsonAsync($"/api/v1/categories/{root}", new { name = StockDesk.Unique("Loop-"), parentCategoryId = grandChild });
        loop.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        (await loop.ErrorCodeAsync()).Should().Be("CATEGORY_CYCLE");
    }

    [Fact]
    public async Task A_category_with_children_or_products_cannot_be_deleted_but_an_empty_one_can()
    {
        var parent = await _desk.NewCategoryAsync();
        var child = await _desk.NewCategoryAsync(parentId: parent);
        var used = await _desk.NewCategoryAsync();
        await _desk.NewProductAsync(categoryId: used);

        var hasChildren = await Http.DeleteAsync($"/api/v1/categories/{parent}");
        hasChildren.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await hasChildren.ErrorCodeAsync()).Should().Be("CATEGORY_HAS_CHILDREN");

        var inUse = await Http.DeleteAsync($"/api/v1/categories/{used}");
        inUse.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await inUse.ErrorCodeAsync()).Should().Be("CATEGORY_IN_USE");

        (await Http.DeleteAsync($"/api/v1/categories/{child}")).StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await Http.GetAsync($"/api/v1/categories/{child}")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await Http.DeleteAsync($"/api/v1/categories/{parent}")).StatusCode.Should().Be(HttpStatusCode.NoContent);   // now empty
    }

    [Fact]
    public async Task List_filters_by_parent_and_search_and_refuses_an_unknown_sort()
    {
        var parent = await _desk.NewCategoryAsync();
        var token = StockDesk.Unique("zz", 8);
        await _desk.NewCategoryAsync($"{token}-b", parent);
        await _desk.NewCategoryAsync($"{token}-a", parent);
        await _desk.NewCategoryAsync($"{token}-outside");

        var inParent = await Http.GetFromJsonAsync<JsonElement>($"/api/v1/categories?parentCategoryId={parent}&sort=name");
        inParent.GetProperty("data").EnumerateArray().Select(c => c.GetProperty("name").GetString()).Should().Equal($"{token}-a", $"{token}-b");

        var searched = await Http.GetFromJsonAsync<JsonElement>($"/api/v1/categories?search={token}");
        searched.GetProperty("meta").GetProperty("totalCount").GetInt32().Should().Be(3);

        var bad = await Http.GetAsync("/api/v1/categories?sort=name;drop");
        bad.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task An_unknown_category_is_a_404()
    {
        (await Http.GetAsync("/api/v1/categories/999999")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await Http.PutAsJsonAsync("/api/v1/categories/999999", new { name = "x" })).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await Http.DeleteAsync("/api/v1/categories/999999")).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }
}