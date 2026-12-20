using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

using FluentAssertions;

namespace Nexora.Api.IntegrationTests;

/// <summary>Week 4, Milestone 7a: suppliers and the purchase-request approval flow, through the real HTTP pipeline and a real SQL Server.</summary>
[Collection("api")]
public sealed class PurchasingEndpointsTests(NexoraApiFactory factory) : IAsyncLifetime
{
    private PurchasingDesk _desk = null!;

    public async Task InitializeAsync() => _desk = await PurchasingDesk.OpenAsync(factory);
    public Task DisposeAsync() { _desk.Dispose(); return Task.CompletedTask; }

    // ── Suppliers ────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task A_purchasing_clerk_can_create_read_update_deactivate_and_delete_a_supplier()
    {
        var http = _desk.Purchasing.Client;
        var created = await http.PostAsJsonAsync("/api/v1/suppliers", new { name = StockDesk.Unique("Acme "), email = "Sales@Acme.TEST", phone = "+20 100 000 0000" });
        await StockDesk.Succeeded(created, HttpStatusCode.Created);
        var supplier = (await created.ReadJsonAsync()).GetProperty("data");
        var id = supplier.GetProperty("id").GetGuid();
        supplier.GetProperty("email").GetString().Should().Be("sales@acme.test", "e-mail addresses are stored in lower case");
        supplier.GetProperty("isActive").GetBoolean().Should().BeTrue();

        var renamed = StockDesk.Unique("Acme Ltd ");
        (await http.PutAsJsonAsync($"/api/v1/suppliers/{id}", new { name = renamed, email = (string?)null, phone = (string?)null })).StatusCode.Should().Be(HttpStatusCode.OK);

        (await http.PostAsync($"/api/v1/suppliers/{id}/deactivate", null)).StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await http.GetFromJsonAsync<JsonElement>($"/api/v1/suppliers/{id}")).GetProperty("data").GetProperty("isActive").GetBoolean().Should().BeFalse();
        (await http.PostAsync($"/api/v1/suppliers/{id}/activate", null)).StatusCode.Should().Be(HttpStatusCode.NoContent);

        (await http.DeleteAsync($"/api/v1/suppliers/{id}")).StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await http.GetAsync($"/api/v1/suppliers/{id}")).StatusCode.Should().Be(HttpStatusCode.NotFound, "a soft-deleted supplier is hidden from every query");
    }

    [Fact]
    public async Task A_warehouse_clerk_cannot_manage_suppliers()
    {
        var response = await _desk.Clerk.Client.PostAsJsonAsync("/api/v1/suppliers", new { name = "Nope" });

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task A_supplier_needs_a_name_and_its_email_has_a_length_limit()
    {
        var response = await _desk.Purchasing.Client.PostAsJsonAsync("/api/v1/suppliers", new { name = " ", email = new string('a', 300) + "@x.test" });

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest, "shape rules (required, length) are the validator's job: 400 with field names");
        (await StockDesk.ErrorFieldsAsync(response)).Should().Contain(["name", "email"]);
    }

    [Fact]
    public async Task An_email_that_does_not_look_like_an_address_is_a_422_from_the_domain()
    {
        var response = await _desk.Purchasing.Client.PostAsJsonAsync("/api/v1/suppliers", new { name = StockDesk.Unique("Mail "), email = "not-an-email" });

        response.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity, "the address format is a business rule inside Supplier, not a validator rule");
        (await response.ErrorCodeAsync()).Should().Be("SUPPLIER_EMAIL_INVALID");
    }

    // ── Drafts ───────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task A_draft_gets_a_number_belongs_to_its_owner_and_can_be_edited_and_deleted()
    {
        var product = await _desk.NewProductAsync();
        var draft = await _desk.NewRequestAsync(_desk.Clerk.Client, product);
        var id = draft.GetProperty("id").GetGuid();

        draft.GetProperty("status").GetString().Should().Be("Draft");
        draft.GetProperty("requestNumber").GetString().Should().MatchRegex(@"^PR-\d{6}$");
        draft.GetProperty("estimatedTotal").GetDecimal().Should().Be(62.5m);

        // Everybody else: the draft does not exist (404, not 403).
        (await _desk.Purchasing.Client.GetAsync($"/api/v1/purchase-requests/{id}")).StatusCode.Should().Be(HttpStatusCode.NotFound);

        var edit = await _desk.Clerk.Client.PutAsJsonAsync($"/api/v1/purchase-requests/{id}", new { lines = new[] { PurchasingDesk.Line(product, 10, 20m) } });
        await StockDesk.Succeeded(edit, HttpStatusCode.OK);
        (await edit.ReadJsonAsync()).GetProperty("data").GetProperty("estimatedTotal").GetDecimal().Should().Be(200m);

        (await _desk.Clerk.Client.DeleteAsync($"/api/v1/purchase-requests/{id}")).StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await _desk.Clerk.Client.GetAsync($"/api/v1/purchase-requests/{id}")).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task A_line_naming_a_product_that_does_not_exist_is_a_400_and_a_discontinued_product_is_a_409()
    {
        var unknown = await _desk.Clerk.Client.PostAsJsonAsync("/api/v1/purchase-requests", new { lines = new[] { PurchasingDesk.Line(Guid.NewGuid()) } });
        unknown.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await StockDesk.ErrorFieldsAsync(unknown)).Should().Contain(f => f!.EndsWith("productId", StringComparison.OrdinalIgnoreCase));

        var product = await _desk.NewProductAsync();
        (await _desk.DeactivateProductAsync(product)).StatusCode.Should().Be(HttpStatusCode.OK);
        var inactive = await _desk.Clerk.Client.PostAsJsonAsync("/api/v1/purchase-requests", new { lines = new[] { PurchasingDesk.Line(product) } });
        inactive.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await inactive.ErrorCodeAsync()).Should().Be("PRODUCT_INACTIVE");
    }

    [Fact]
    public async Task One_product_can_appear_on_only_one_line()
    {
        var product = await _desk.NewProductAsync();

        var response = await _desk.Clerk.Client.PostAsJsonAsync("/api/v1/purchase-requests",
            new { lines = new[] { PurchasingDesk.Line(product), PurchasingDesk.Line(product, 2) } });

        response.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        (await response.ErrorCodeAsync()).Should().Be("PR_DUPLICATE_PRODUCT");
    }

    // ── The approval flow ────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task A_request_goes_Draft_then_PendingApproval_then_Approved_and_a_draft_can_no_longer_be_deleted()
    {
        var product = await _desk.NewProductAsync();
        var id = (await _desk.NewRequestAsync(_desk.Clerk.Client, product)).GetProperty("id").GetGuid();

        (await PurchasingDesk.SubmitAsync(_desk.Clerk.Client, id)).StatusCode.Should().Be(HttpStatusCode.OK);
        (await PurchasingDesk.StatusAsync(_desk.Manager.Client, id)).Should().Be("PendingApproval");

        var approved = await PurchasingDesk.ApproveAsync(_desk.Manager.Client, id);
        await StockDesk.Succeeded(approved, HttpStatusCode.OK);
        var data = (await approved.ReadJsonAsync()).GetProperty("data");
        data.GetProperty("status").GetString().Should().Be("Approved");
        data.GetProperty("approvedByUserId").GetGuid().Should().Be(_desk.Manager.UserId);

        var delete = await _desk.Clerk.Client.DeleteAsync($"/api/v1/purchase-requests/{id}");
        delete.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        (await delete.ErrorCodeAsync()).Should().Be("PR_NOT_DRAFT");
    }

    [Fact]
    public async Task SubmitNow_creates_the_request_already_waiting_for_approval()
    {
        var product = await _desk.NewProductAsync();

        var request = await _desk.NewRequestAsync(_desk.Clerk.Client, product, submitNow: true);

        request.GetProperty("status").GetString().Should().Be("PendingApproval");
    }

    [Fact]
    public async Task A_purchasing_clerk_who_is_not_a_manager_cannot_approve()
    {
        var product = await _desk.NewProductAsync();
        var id = (await _desk.NewRequestAsync(_desk.Clerk.Client, product, submitNow: true)).GetProperty("id").GetGuid();

        var response = await PurchasingDesk.ApproveAsync(_desk.Purchasing.Client, id);

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden, "design A-7: only the Purchasing Manager approves");
    }

    [Fact]
    public async Task Nobody_approves_their_own_request()
    {
        var product = await _desk.NewProductAsync();
        var own = (await _desk.NewRequestAsync(_desk.Manager.Client, product, submitNow: true)).GetProperty("id").GetGuid();

        var response = await PurchasingDesk.ApproveAsync(_desk.Manager.Client, own);

        response.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        (await response.ErrorCodeAsync()).Should().Be("PR_SELF_APPROVAL");
        (await PurchasingDesk.StatusAsync(_desk.Manager.Client, own)).Should().Be("PendingApproval");
    }

    [Fact]
    public async Task A_decided_request_cannot_be_decided_again()
    {
        var product = await _desk.NewProductAsync();
        var id = (await _desk.NewRequestAsync(_desk.Clerk.Client, product, submitNow: true)).GetProperty("id").GetGuid();
        (await PurchasingDesk.ApproveAsync(_desk.Manager.Client, id)).StatusCode.Should().Be(HttpStatusCode.OK);

        var again = await PurchasingDesk.ApproveAsync(_desk.Manager.Client, id);
        var reject = await _desk.Manager.Client.PostAsJsonAsync($"/api/v1/purchase-requests/{id}/reject", new { reason = "too late" });

        again.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        (await again.ErrorCodeAsync()).Should().Be("PR_NOT_PENDING");
        reject.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
    }

    [Fact]
    public async Task A_rejection_needs_a_reason_and_records_it()
    {
        var product = await _desk.NewProductAsync();
        var id = (await _desk.NewRequestAsync(_desk.Clerk.Client, product, submitNow: true)).GetProperty("id").GetGuid();

        var blank = await _desk.Manager.Client.PostAsJsonAsync($"/api/v1/purchase-requests/{id}/reject", new { reason = " " });
        blank.StatusCode.Should().Be(HttpStatusCode.BadRequest);

        var rejected = await _desk.Manager.Client.PostAsJsonAsync($"/api/v1/purchase-requests/{id}/reject", new { reason = "Over budget this quarter" });
        await StockDesk.Succeeded(rejected, HttpStatusCode.OK);
        var data = (await rejected.ReadJsonAsync()).GetProperty("data");
        data.GetProperty("status").GetString().Should().Be("Rejected");
        data.GetProperty("rejectionReason").GetString().Should().Be("Over budget this quarter");
    }

    [Fact]
    public async Task Two_managers_pressing_Approve_at_the_same_instant_produce_exactly_one_approval()
    {
        var second = await factory.SignedInAsync(Nexora.Domain.Identity.RoleNames.Manager, Nexora.Domain.Identity.ScopeCodes.Purchasing);
        var product = await _desk.NewProductAsync();
        var id = (await _desk.NewRequestAsync(_desk.Clerk.Client, product, submitNow: true)).GetProperty("id").GetGuid();

        var results = await Task.WhenAll(
            PurchasingDesk.ApproveAsync(_desk.Manager.Client, id),
            PurchasingDesk.ApproveAsync(second.Client, id));

        results.Count(r => r.StatusCode == HttpStatusCode.OK).Should().Be(1, "RowVersion lets exactly one decision through");
        results.Where(r => r.StatusCode != HttpStatusCode.OK).Should().OnlyContain(r => r.StatusCode == HttpStatusCode.Conflict || r.StatusCode == HttpStatusCode.UnprocessableEntity,
            "the loser sees 409 (lost the race) or 422 PR_NOT_PENDING (arrived a moment later)");
        (await _desk.OutboxRowsAsync("purchasing.pr.approved", id)).Should().HaveCount(1, "one approval, one event");
        second.Dispose();
    }

    [Fact]
    public async Task The_list_hides_other_peoples_drafts_and_mine_narrows_to_my_own()
    {
        var product = await _desk.NewProductAsync();
        var draft = (await _desk.NewRequestAsync(_desk.Clerk.Client, product)).GetProperty("id").GetGuid();
        var submitted = (await _desk.NewRequestAsync(_desk.Clerk.Client, product, submitNow: true)).GetProperty("id").GetGuid();

        var seenByManager = (await _desk.Manager.Client.GetFromJsonAsync<JsonElement>("/api/v1/purchase-requests?pageSize=100&sort=-number"))
            .GetProperty("data").EnumerateArray().Select(e => e.GetProperty("id").GetGuid()).ToList();
        var mine = (await _desk.Clerk.Client.GetFromJsonAsync<JsonElement>("/api/v1/purchase-requests?mine=true&pageSize=100&sort=-number"))
            .GetProperty("data").EnumerateArray().Select(e => e.GetProperty("id").GetGuid()).ToList();

        seenByManager.Should().Contain(submitted).And.NotContain(draft);
        mine.Should().Contain([draft, submitted]);
    }
}