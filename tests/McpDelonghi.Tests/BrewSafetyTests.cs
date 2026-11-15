using System.Net;
using System.Text;
using System.Text.Json;
using McpDelonghi.Api;
using McpDelonghi.Auth;
using McpDelonghi.Ecam;
using McpDelonghi.Tools;
using Microsoft.Extensions.Logging.Abstractions;
using ModelContextProtocol;
using Xunit;

[assembly: CollectionBehavior(DisableTestParallelization = true)]

namespace McpDelonghi.Tests;

public class BrewSafetyTests
{
    [Theory]
    [InlineData(7, false, true)]
    [InlineData(2, false, false)]
    [InlineData(4, false, false)]
    [InlineData(99, false, false)]
    [InlineData(7, true, false)]
    public async Task StatusAndBrewSafetyAgree(int state, bool blockingAlarm, bool ready)
    {
        var handler = new FakeAylaHandler(state, blockingAlarm);
        var api = CreateClient(handler);

        var status = JsonDocument.Parse(await new StatusTools(api).get_machine_status(default));
        Assert.Equal(ready, status.RootElement.GetProperty("ready_to_brew").GetBoolean());

        if (ready)
        {
            await api.BrewBeverageAsync("hot_water", quantityMl: 50);
            Assert.Equal(1, handler.BrewCommands);
            Assert.True(handler.LastBrewCommand!.AsSpan().IndexOf(new byte[] { 15, 0, 50 }) >= 0);
        }
        else
        {
            await Assert.ThrowsAsync<DelonghiApiException>(() => api.BrewBeverageAsync("hot_water"));
            Assert.Equal(0, handler.BrewCommands);
        }
    }

    [Fact]
    public async Task NonBlockingCleaningAlarmDoesNotPreventBrew()
    {
        var handler = new FakeAylaHandler(7, nonBlockingAlarm: true);
        var api = CreateClient(handler);
        var status = JsonDocument.Parse(await new StatusTools(api).get_machine_status(default));
        Assert.True(status.RootElement.GetProperty("ready_to_brew").GetBoolean());
        await api.BrewBeverageAsync("hot_water");
        Assert.Equal(1, handler.BrewCommands);
    }

    [Fact]
    public async Task MissingStatusPreventsBrew()
    {
        var handler = new FakeAylaHandler(null);
        var api = CreateClient(handler);
        await Assert.ThrowsAsync<DelonghiApiException>(() => api.BrewBeverageAsync("hot_water"));
        Assert.Equal(0, handler.BrewCommands);
        await Assert.ThrowsAsync<McpException>(() => new StatusTools(api).get_machine_status(default));
    }

    [Fact]
    public async Task InvalidInputIsAnMcpError()
    {
        var tools = new BrewTools(CreateClient(new FakeAylaHandler(7)));
        await Assert.ThrowsAsync<McpException>(() => tools.brew_beverage("hot_water", quantity_ml: 0));
    }

    [Theory]
    [InlineData("latte_macch")]
    [InlineData("i_cappuccino")]
    public async Task KnownMilkRecipesRequireMilkAccessory(string beverage)
    {
        var handler = new FakeAylaHandler(7);
        var api = CreateClient(handler);
        var error = await Assert.ThrowsAsync<DelonghiApiException>(() => api.BrewBeverageAsync(beverage));
        Assert.Contains("milk module required", error.Message);
        Assert.Equal(0, handler.BrewCommands);
    }

    [Fact]
    public async Task UnavailableStatusIsReportedAsAnMcpError()
    {
        var tools = new BrewTools(CreateClient(new FakeAylaHandler(null)));
        var error = await Assert.ThrowsAsync<McpException>(() => tools.brew_beverage("hot_water"));
        Assert.Contains("status is unavailable", error.Message);
    }

    [Fact]
    public async Task SuccessOnlyClaimsCommandWasSent()
    {
        var handler = new FakeAylaHandler(7);
        var result = await new BrewTools(CreateClient(handler)).brew_beverage("hot_water", quantity_ml: 1);
        Assert.Contains("Command sent", result);
        Assert.Contains("not been confirmed", result);
        Assert.Equal(1, handler.BrewCommands);
    }

    [Fact]
    public void QuantityOverrideMustActuallyAppearInCommand()
    {
        byte[] recipe = [0xD0, 0x0A, 0xA6, 0xF0, 2, 16, 15, 0, 100, 0, 0];
        var overrides = new Dictionary<int, int> { [15] = 50 };
        Assert.True(EcamPacket.RecipeToBrew(recipe, false, false, overrides: overrides)
            .AsSpan().IndexOf(new byte[] { 15, 0, 50 }) >= 0);
        Assert.Throws<InvalidOperationException>(() =>
            EcamPacket.RecipeToBrew(recipe, true, false, overrides: overrides));
        Assert.Throws<InvalidOperationException>(() =>
            EcamPacket.RecipeToBrew(recipe, false, true, overrides: overrides));
        Assert.Throws<InvalidOperationException>(() =>
            EcamPacket.RecipeToBrew(recipe, false, false, overrides: new() { [1] = 50 }));
        Assert.Throws<InvalidOperationException>(() =>
            EcamPacket.RecipeToBrew([0x0D], false, false, overrides: overrides));
    }

    private static AylaApiClient CreateClient(HttpMessageHandler handler)
    {
        var http = new HttpClient(handler);
        var email = Environment.GetEnvironmentVariable("DELONGHI_EMAIL");
        var password = Environment.GetEnvironmentVariable("DELONGHI_PASSWORD");
        try
        {
            Environment.SetEnvironmentVariable("DELONGHI_EMAIL", "test");
            Environment.SetEnvironmentVariable("DELONGHI_PASSWORD", "test");
            var auth = new DelonghiAuthService(http, NullLogger<DelonghiAuthService>.Instance);
            return new AylaApiClient(http, auth, NullLogger<AylaApiClient>.Instance);
        }
        finally
        {
            Environment.SetEnvironmentVariable("DELONGHI_EMAIL", email);
            Environment.SetEnvironmentVariable("DELONGHI_PASSWORD", password);
        }
    }

    private sealed class FakeAylaHandler(int? state, bool blockingAlarm = false, bool nonBlockingAlarm = false) : HttpMessageHandler
    {
        public int BrewCommands { get; private set; }
        public byte[]? LastBrewCommand { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            string path = request.RequestUri!.AbsolutePath;
            if (path.EndsWith("/accounts.login"))
                return Json("""{"id_token":"test"}""");
            if (path.EndsWith("/token_sign_in"))
                return Json("""{"access_token":"test","expires_in":86400}""");
            if (path.EndsWith("/devices.json"))
                return Json("""[{"device":{"dsn":"test","oem_model":"DL-striker"}}]""");
            if (path.EndsWith("/properties.json"))
            {
                if (request.RequestUri.Query.Length > 0)
                {
                    if (state is null) return Json("[]");
                    byte[] monitor = new byte[14];
                    monitor[5] = 1;
                    monitor[7] = blockingAlarm ? (byte)1 : (byte)0;
                    monitor[9] = (byte)state.Value;
                    monitor[12] = nonBlockingAlarm ? (byte)1 : (byte)0;
                    return Json(JsonSerializer.Serialize(new[]
                    {
                        new { property = new { name = "d302_monitor_machine", value = Convert.ToBase64String(monitor) } }
                    }));
                }

                byte[] recipe = [0xD0, 0x0A, 0xA6, 0xF0, 2, 16, 15, 0, 100, 0, 0];
                return Json(JsonSerializer.Serialize(new[]
                {
                    new { property = new { name = "d116_rec_2_hot_water", value = Convert.ToBase64String(recipe) } }
                }));
            }
            if (path.EndsWith("/datapoints.json"))
            {
                if (path.Contains("/app_data_request/"))
                {
                    BrewCommands++;
                    using var data = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(ct));
                    LastBrewCommand = Convert.FromBase64String(
                        data.RootElement.GetProperty("datapoint").GetProperty("value").GetString()!);
                }
                return Json("{}", HttpStatusCode.Created);
            }
            throw new InvalidOperationException($"Unexpected request: {path}");
        }

        private static HttpResponseMessage Json(string body, HttpStatusCode status = HttpStatusCode.OK) =>
            new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
    }
}
