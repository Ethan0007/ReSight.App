using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using OrdersApi;
using Xunit;

namespace Orders.Integration;

public sealed class OrdersHttpTests : IAsyncLifetime
{
    private WebApplication app = null!;
    private HttpClient client = null!;

    public async Task InitializeAsync()
    {
        var builder = OrdersHost.CreateBuilder(["--environment", "Development", "--applicationName", "OrdersApi",
            "--ConnectionStrings:Orders", "Server=(localdb)\\MSSQLLocalDB;Database=DotSightOrdersDemo;Integrated Security=True"]);
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        app = builder.Build();
        OrdersHost.ConfigurePipeline(app);
        OrdersHost.MapEndpoints(app);
        await app.StartAsync();
        client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
    }

    [Fact]
    public async Task ShippingReturnsTheDeliveryEstimate()
    {
        var quote = await client.GetFromJsonAsync<JsonElement>("/demo/shipping");
        Assert.Equal(2, quote.GetProperty("deliveryDays").GetInt32());
    }

    [Fact]
    public async Task CheckoutReturnsServiceUnavailableWhenPaymentIsOffline()
    {
        using var response = await client.PostAsync("/demo/checkout", null);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
    }

    public async Task DisposeAsync()
    {
        client.Dispose();
        await app.DisposeAsync();
    }
}
