using System.Text;
using Microsoft.AspNetCore.Http;
using SimSwapApi.Camara;

namespace SimSwapApi.Tests;

public sealed class CamaraRequestReaderTests
{
    private const int MonitoredPeriodHours = 720;

    private static HttpRequest Json(string body, string contentType = "application/json")
    {
        var context = new DefaultHttpContext();
        context.Request.ContentType = contentType;
        context.Request.Body = new MemoryStream(Encoding.UTF8.GetBytes(body));
        return context.Request;
    }

    [Theory]
    [InlineData("""{"phoneNumber":"+99999990001","maxAge":24}""", "+99999990001", 24)]
    [InlineData("""{"phoneNumber":"+99999990001"}""", "+99999990001", null)]
    [InlineData("""{"maxAge":1}""", null, 1)]
    [InlineData("""{}""", null, null)]
    [InlineData("""{"maxAge":720}""", null, 720)]
    public async Task Check_reads_valid_bodies(string body, string? phoneNumber, int? maxAge)
    {
        var (request, error) = await CamaraRequestReader.ReadCheckAsync(Json(body), MonitoredPeriodHours, TestContext.Current.CancellationToken);

        Assert.Null(error);
        Assert.Equal(new CreateCheckSimSwap(phoneNumber, maxAge), request);
    }

    [Theory]
    [InlineData("""{"maxAge":0}""")]
    [InlineData("""{"maxAge":-5}""")]
    [InlineData("""{"maxAge":"24"}""")]
    [InlineData("""{"maxAge":1.5}""")]
    [InlineData("""{"maxAge":null}""")]
    [InlineData("""{"phoneNumber":"99999990001"}""")]
    [InlineData("""{"phoneNumber":"+0999999001"}""")]
    [InlineData("""{"phoneNumber":"+1234"}""")]
    [InlineData("""{"phoneNumber":"+1234567890123456"}""")]
    [InlineData("""{"phoneNumber":null}""")]
    [InlineData("""{"phoneNumber":99999990001}""")]
    [InlineData("""{"phoneNumber":"+99999990001","device":{}}""")]
    [InlineData("""{"PhoneNumber":"+99999990001"}""")]
    [InlineData("""[]""")]
    [InlineData("""{""")]
    [InlineData("")]
    public async Task Check_rejects_what_the_schema_does_not_allow_with_INVALID_ARGUMENT(string body)
    {
        var (request, error) = await CamaraRequestReader.ReadCheckAsync(Json(body), MonitoredPeriodHours, TestContext.Current.CancellationToken);

        Assert.Null(request);
        Assert.Equal((400, "INVALID_ARGUMENT"), (error!.Status, error.Code));
    }

    [Theory]
    [InlineData("""{"maxAge":2401}""")]
    [InlineData("""{"maxAge":100000}""")]
    [InlineData("""{"maxAge":721}""")]
    public async Task Check_rejects_maxAge_beyond_the_spec_or_monitored_period_with_OUT_OF_RANGE(string body)
    {
        var (_, error) = await CamaraRequestReader.ReadCheckAsync(Json(body), MonitoredPeriodHours, TestContext.Current.CancellationToken);

        Assert.Equal((400, "OUT_OF_RANGE"), (error!.Status, error.Code));
    }

    [Fact]
    public async Task Check_rejects_the_default_maxAge_when_the_monitored_period_is_shorter()
    {
        var (_, error) = await CamaraRequestReader.ReadCheckAsync(Json("{}"), monitoredPeriodHours: 168, TestContext.Current.CancellationToken);

        Assert.Equal("OUT_OF_RANGE", error!.Code);
    }

    [Fact]
    public async Task Rejects_a_body_that_is_not_json()
    {
        var (_, error) = await CamaraRequestReader.ReadCheckAsync(
            Json("""{"maxAge":24}""", "text/plain"), MonitoredPeriodHours, TestContext.Current.CancellationToken);

        Assert.Equal("INVALID_ARGUMENT", error!.Code);
    }

    [Theory]
    [InlineData("""{"phoneNumber":"+99999990001"}""", "+99999990001")]
    [InlineData("""{}""", null)]
    public async Task RetrieveDate_reads_valid_bodies(string body, string? phoneNumber)
    {
        var (request, error) = await CamaraRequestReader.ReadRetrieveDateAsync(Json(body), TestContext.Current.CancellationToken);

        Assert.Null(error);
        Assert.Equal(phoneNumber, request!.PhoneNumber);
    }

    [Theory]
    [InlineData("""{"phoneNumber":"+99999990001","maxAge":24}""")]
    [InlineData("""{"phoneNumber":"abc"}""")]
    public async Task RetrieveDate_rejects_invalid_bodies(string body)
    {
        var (_, error) = await CamaraRequestReader.ReadRetrieveDateAsync(Json(body), TestContext.Current.CancellationToken);

        Assert.Equal("INVALID_ARGUMENT", error!.Code);
    }
}
