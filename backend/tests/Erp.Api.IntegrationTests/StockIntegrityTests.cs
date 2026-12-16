using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Erp.Api.Contracts;
using FluentAssertions;

namespace Erp.Api.IntegrationTests;

/// <summary>Stock must stay right when orders are cancelled, items are edited from an old screen and drafts change while being submitted.</summary>
[Collection(ApiCollection.Name)]
public class StockIntegrityTests(ApiFactory factory)
{
    private async Task<HttpClient> NewOrg()
    {
        var c = factory.CreateClient();
        var res = await c.PostAsJsonAsync("/api/auth/register",
            new RegisterRequest("Org " + Guid.NewGuid().ToString("N")[..6], $"owner{Guid.NewGuid():N}@x.com", "Passw0rd!", "Owner"));
        var auth = await Ok<AuthResponse>(res);
        c.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", auth.AccessToken);
        return c;
    }

    private static async Task<T> Ok<T>(HttpResponseMessage res)
    {
        if (!res.IsSuccessStatusCode) throw new Exception($"{(int)res.StatusCode}: {await res.Content.ReadAsStringAsync()}");
        return (await res.Content.ReadFromJsonAsync<T>())!;
    }

    private static async Task<ProductDto> Item(HttpClient c, string sku, int stock) =>
        await Ok<ProductDto>(await c.PostAsJsonAsync("/api/products", new UpsertProductRequest(sku, "Item " + sku, null, 10m, stock)));

    private static async Task<CustomerDto> Customer(HttpClient c) =>
        await Ok<CustomerDto>(await c.PostAsJsonAsync("/api/customers", new { name = "Buyer" }));

    private static async Task<(int Qty, decimal Value)> OnHand(HttpClient c, Guid id)
    {
        var rows = (await c.GetFromJsonAsync<StockPositionResult>("/api/stock/position?pageSize=200"))!.Items.Where(r => r.ProductId == id).ToList();
        return (rows.Sum(r => r.Quantity), rows.Sum(r => r.StockValue));
    }

    private static Task<HttpResponseMessage> SetStatus(HttpClient c, Guid order, string status) =>
        c.PatchAsJsonAsync($"/api/orders/{order}/status", new UpdateOrderStatusRequest(status));

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Cancelling_an_order_puts_its_stock_back(bool paidFirst)
    {
        var c = await NewOrg();
        var p = await Item(c, "C-1", 5);
        var order = await Ok<OrderDto>(await c.PostAsJsonAsync("/api/orders",
            new CreateOrderRequest((await Customer(c)).Id, [new OrderItemRequest(p.Id, 2)])));
        (await OnHand(c, p.Id)).Should().Be((3, 30m));
        if (paidFirst) await Ok<OrderDto>(await SetStatus(c, order.Id, "Paid"));

        (await Ok<OrderDto>(await SetStatus(c, order.Id, "Cancelled"))).Status.Should().Be("Cancelled");
        (await OnHand(c, p.Id)).Should().Be((5, 50m));

        (await SetStatus(c, order.Id, "Cancelled")).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await OnHand(c, p.Id)).Should().Be((5, 50m));                                // not given back twice
    }

    [Fact]
    public async Task Editing_an_item_from_an_old_screen_does_not_undo_stock_movements()
    {
        var c = await NewOrg();
        var p = await Item(c, "E-1", 10);
        await Ok<OrderDto>(await c.PostAsJsonAsync("/api/orders",
            new CreateOrderRequest((await Customer(c)).Id, [new OrderItemRequest(p.Id, 4)])));
        Task<HttpResponseMessage> Save(string name, int stock, int loaded) => c.PutAsJsonAsync($"/api/products/{p.Id}",
            new { sku = "E-1", name, unitPrice = 10m, stockQuantity = stock, loadedStockQuantity = loaded });

        // The form was opened at 10 and only the name changed: the 4 sold since stay sold.
        var renamed = await Ok<ProductDto>(await Save("Renamed", 10, 10));
        renamed.Should().BeEquivalentTo(new { Name = "Renamed", StockQuantity = 6 });
        // Correcting the stock from a figure that is out of date is refused, from the current one it is posted.
        (await Save("Renamed", 12, 10)).StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await Ok<ProductDto>(await Save("Renamed", 8, 6))).StockQuantity.Should().Be(8);
        (await OnHand(c, p.Id)).Qty.Should().Be(8);
    }

    [Fact]
    public async Task A_draft_changed_while_it_is_submitted_moves_exactly_what_it_shows()
    {
        var c = await NewOrg();
        var p = await Item(c, "R-1", 0);
        var store = (await c.GetFromJsonAsync<List<StoreDto>>("/api/stores"))!.Single(s => s.IsDefault).Id;
        UpsertStockEntryRequest Receipt(int qty) => new("Receipt", null, null, store, null, [new StockEntryLineRequest(p.Id, qty, 10m)]);
        var expected = 0;
        for (var i = 0; i < 25; i++)
        {
            var e = await Ok<StockEntryDto>(await c.PostAsJsonAsync("/api/stock-entries", Receipt(1)));
            await Task.WhenAll(c.PutAsJsonAsync($"/api/stock-entries/{e.Id}", Receipt(5)), c.PostAsync($"/api/stock-entries/{e.Id}/submit", null));
            var after = (await c.GetFromJsonAsync<StockEntryDto>($"/api/stock-entries/{e.Id}"))!;
            after.Status.Should().Be("Submitted");
            expected += after.Lines.Sum(l => l.Quantity);
            (await OnHand(c, p.Id)).Qty.Should().Be(expected, "entry {0} shows {1}", i, after.Lines.Sum(l => l.Quantity));
        }
    }

    [Fact]
    public async Task An_item_on_a_labour_work_order_cannot_be_deleted()
    {
        var c = await NewOrg();
        var p = await Item(c, "L-1", 0);
        await Ok<LabourWorkOrderDto>(await c.PostAsJsonAsync("/api/labour-work-orders", new
        {
            customerId = (await Customer(c)).Id, customerDcNo = "DC-1",
            lines = new[] { new { productId = p.Id, process = "Turning", quantity = 1, rate = 5m, taxRate = 18m } },
        }));
        (await c.DeleteAsync($"/api/products/{p.Id}")).StatusCode.Should().Be(HttpStatusCode.Conflict);
    }
}
