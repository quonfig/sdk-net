// AUTO-GENERATED from integration-test-data/tests/eval/get_or_raise.yaml. DO NOT EDIT.
// Regenerate with:
//   cd integration-test-data/generators && npm run generate -- --target=dotnet
// Source: integration-test-data/generators/src/targets/dotnet.ts

using System;
using System.Threading.Tasks;
using Quonfig.Sdk.Exceptions;
using WireMock.RequestBuilders;
using WireMock.ResponseBuilders;
using WireMock.Server;
using Xunit;

namespace Quonfig.Sdk.Tests.Integration;

public sealed class GetOrRaiseTests
{
    private static string Qf1TestKeyset(params string[] labels)
    {
        var entries = new System.Collections.Generic.List<string>();
        foreach (var label in labels)
        {
            var input = System.Text.Encoding.UTF8.GetBytes("qf1 test vector private key: " + label);
#if NET8_0_OR_GREATER
            var digest = System.Security.Cryptography.SHA256.HashData(input);
#else
            using var sha256 = System.Security.Cryptography.SHA256.Create();
            var digest = sha256.ComputeHash(input);
#endif
            entries.Add("qf1-priv-" + Convert.ToBase64String(digest).TrimEnd('=').Replace('+', '-').Replace('/', '_'));
        }
        return string.Join(",", entries);
    }

    [Fact(DisplayName = "get_or_raise can raise an error if value not found")]
    public async Task GetOrRaiseCanRaiseAnErrorIfValueNotFound()
    {
        await using var client = TestSetup.NewClient(new QuonfigOptions
        {
            Datadir = TestSetup.DATADIR,
            Environment = TestSetup.ENV_ID,
        });
        Assert.Throws<QuonfigKeyNotFoundException>(() => client.GetString("my-missing-key"));
    }

    [Fact(DisplayName = "get_or_raise returns a default value instead of raising")]
    public async Task GetOrRaiseReturnsADefaultValueInsteadOfRaising()
    {
        await using var client = TestSetup.NewClient(new QuonfigOptions
        {
            Datadir = TestSetup.DATADIR,
            Environment = TestSetup.ENV_ID,
        });
        var actual = client.GetString("my-missing-key", defaultValue: "DEFAULT");
        Assert.Equal("DEFAULT", actual);
    }

    [Fact(DisplayName = "init fails by default when every delivery leg refuses the connection")]
    public async Task InitFailsByDefaultWhenEveryDeliveryLegRefusesTheConnection()
    {
        await using var client = TestSetup.NewClient(new QuonfigOptions
        {
            SdkKey = "itd-init-failure",
            ApiUrls = new[] { "http://127.0.0.1:1", "http://127.0.0.1:2" },
            StreamUrls = Array.Empty<string>(),
            FallbackPollEnabled = false,
            InitTimeout = TimeSpan.FromMilliseconds(0),
        });
        var stopwatch = System.Diagnostics.Stopwatch.StartNew();
        var raised = await Assert.ThrowsAnyAsync<QuonfigInitException>(() => client.InitAsync());
        stopwatch.Stop();
        Assert.False(raised is QuonfigInitTimeoutException, "reason unavailable, not the init timeout");
        Assert.Equal(QuonfigInitFailureReason.Unavailable, raised.Reason);
        Assert.True(stopwatch.ElapsedMilliseconds < 8000, $"InitAsync raised after {stopwatch.ElapsedMilliseconds}ms");
    }

    [Fact(DisplayName = "init with on_init_failure fail raises the init timeout when every delivery leg hangs")]
    public async Task InitWithOnInitFailureFailRaisesTheInitTimeoutWhenEveryDeliveryLegHangs()
    {
        await using var client = TestSetup.NewClient(new QuonfigOptions
        {
            SdkKey = "itd-init-failure",
            ApiUrls = new[] { "http://192.0.2.1:8001", "http://192.0.2.1:8002" },
            StreamUrls = Array.Empty<string>(),
            FallbackPollEnabled = false,
            InitTimeout = TimeSpan.FromMilliseconds(200),
            OnInitFailure = OnInitFailure.Fail,
        });
        var stopwatch = System.Diagnostics.Stopwatch.StartNew();
        var raised = await Assert.ThrowsAnyAsync<QuonfigInitException>(() => client.InitAsync());
        stopwatch.Stop();
        Assert.IsAssignableFrom<QuonfigInitTimeoutException>(raised);
        Assert.Equal(QuonfigInitFailureReason.Timeout, raised.Reason);
        Assert.True(stopwatch.ElapsedMilliseconds < 2000, $"InitAsync raised after {stopwatch.ElapsedMilliseconds}ms");
    }

    [Fact(DisplayName = "init with on_init_failure fail raises at once when every delivery leg answers 401")]
    public async Task InitWithOnInitFailureFailRaisesAtOnceWhenEveryDeliveryLegAnswers401()
    {
        using var leg0 = WireMockServer.Start();
        leg0.Given(Request.Create().UsingAnyMethod()).RespondWith(Response.Create().WithStatusCode(401));
        using var leg1 = WireMockServer.Start();
        leg1.Given(Request.Create().UsingAnyMethod()).RespondWith(Response.Create().WithStatusCode(401));
        await using var client = TestSetup.NewClient(new QuonfigOptions
        {
            SdkKey = "itd-init-failure",
            ApiUrls = new[] { leg0.Urls[0], leg1.Urls[0] },
            StreamUrls = Array.Empty<string>(),
            FallbackPollEnabled = false,
            InitTimeout = TimeSpan.FromMilliseconds(8000),
            OnInitFailure = OnInitFailure.Fail,
        });
        var stopwatch = System.Diagnostics.Stopwatch.StartNew();
        var raised = await Assert.ThrowsAnyAsync<QuonfigInitException>(() => client.InitAsync());
        stopwatch.Stop();
        Assert.False(raised is QuonfigInitTimeoutException, "reason unauthorized, not the init timeout");
        Assert.Equal(QuonfigInitFailureReason.Unauthorized, raised.Reason);
        Assert.True(stopwatch.ElapsedMilliseconds < 4000, $"InitAsync raised after {stopwatch.ElapsedMilliseconds}ms");
    }

    [Fact(DisplayName = "get_or_raise returns the default after init continues past refused delivery legs")]
    public async Task GetOrRaiseReturnsTheDefaultAfterInitContinuesPastRefusedDeliveryLegs()
    {
        await using var client = TestSetup.NewClient(new QuonfigOptions
        {
            SdkKey = "itd-init-failure",
            ApiUrls = new[] { "http://127.0.0.1:1", "http://127.0.0.1:2" },
            StreamUrls = Array.Empty<string>(),
            FallbackPollEnabled = false,
            InitTimeout = TimeSpan.FromMilliseconds(500),
            OnInitFailure = OnInitFailure.Continue,
        });
        await client.InitAsync();
        var actual = client.GetString("any-key", defaultValue: "DEFAULT");
        Assert.Equal("DEFAULT", actual);
    }

    [Fact(DisplayName = "get_or_raise raises missing_default after init continues past refused delivery legs")]
    public async Task GetOrRaiseRaisesMissingDefaultAfterInitContinuesPastRefusedDeliveryLegs()
    {
        await using var client = TestSetup.NewClient(new QuonfigOptions
        {
            SdkKey = "itd-init-failure",
            ApiUrls = new[] { "http://127.0.0.1:1", "http://127.0.0.1:2" },
            StreamUrls = Array.Empty<string>(),
            FallbackPollEnabled = false,
            InitTimeout = TimeSpan.FromMilliseconds(500),
            OnInitFailure = OnInitFailure.Continue,
        });
        await client.InitAsync();
        Assert.Throws<QuonfigKeyNotFoundException>(() => client.GetString("any-key"));
    }

    [Fact(DisplayName = "deprecated on_init_failure raise behaves as fail when every delivery leg refuses the connection")]
    public async Task DeprecatedOnInitFailureRaiseBehavesAsFailWhenEveryDeliveryLegRefusesTheConnection()
    {
        await using var client = TestSetup.NewClient(new QuonfigOptions
        {
            SdkKey = "itd-init-failure",
            ApiUrls = new[] { "http://127.0.0.1:1", "http://127.0.0.1:2" },
            StreamUrls = Array.Empty<string>(),
            FallbackPollEnabled = false,
            InitTimeout = TimeSpan.FromMilliseconds(0),
            OnInitFailure = OnInitFailure.Throw,
        });
        var stopwatch = System.Diagnostics.Stopwatch.StartNew();
        var raised = await Assert.ThrowsAnyAsync<QuonfigInitException>(() => client.InitAsync());
        stopwatch.Stop();
        Assert.False(raised is QuonfigInitTimeoutException, "reason unavailable, not the init timeout");
        Assert.Equal(QuonfigInitFailureReason.Unavailable, raised.Reason);
        Assert.True(stopwatch.ElapsedMilliseconds < 8000, $"InitAsync raised after {stopwatch.ElapsedMilliseconds}ms");
    }

    [Fact(DisplayName = "deprecated on_init_failure return behaves as continue when every delivery leg refuses the connection")]
    public async Task DeprecatedOnInitFailureReturnBehavesAsContinueWhenEveryDeliveryLegRefusesTheConnection()
    {
        await using var client = TestSetup.NewClient(new QuonfigOptions
        {
            SdkKey = "itd-init-failure",
            ApiUrls = new[] { "http://127.0.0.1:1", "http://127.0.0.1:2" },
            StreamUrls = Array.Empty<string>(),
            FallbackPollEnabled = false,
            InitTimeout = TimeSpan.FromMilliseconds(500),
            OnInitFailure = OnInitFailure.ReturnDefaults,
        });
        await client.InitAsync();
        Assert.Throws<QuonfigKeyNotFoundException>(() => client.GetString("any-key"));
    }

    [Fact(DisplayName = "pre-ready STRING details report PROVIDER_NOT_READY")]
    public async Task PreReadyStringDetailsReportProviderNotReady()
    {
        await using var client = TestSetup.NewClient(new QuonfigOptions
        {
            SdkKey = "itd-init-failure",
            ApiUrls = new[] { "http://127.0.0.1:1", "http://127.0.0.1:2" },
            StreamUrls = Array.Empty<string>(),
            FallbackPollEnabled = false,
            InitTimeout = TimeSpan.FromMilliseconds(500),
            OnInitFailure = OnInitFailure.Continue,
        });
        await client.InitAsync();
        var details = client.GetStringDetails("any-key");
        Assert.Equal(global::Quonfig.Sdk.Reason.Error, details.Reason);
        Assert.Equal("ProviderNotReady", details.ErrorCode?.ToString());
        Assert.Null(details.Value);
    }

    [Fact(DisplayName = "pre-ready INT details report PROVIDER_NOT_READY")]
    public async Task PreReadyIntDetailsReportProviderNotReady()
    {
        await using var client = TestSetup.NewClient(new QuonfigOptions
        {
            SdkKey = "itd-init-failure",
            ApiUrls = new[] { "http://127.0.0.1:1", "http://127.0.0.1:2" },
            StreamUrls = Array.Empty<string>(),
            FallbackPollEnabled = false,
            InitTimeout = TimeSpan.FromMilliseconds(500),
            OnInitFailure = OnInitFailure.Continue,
        });
        await client.InitAsync();
        var details = client.GetIntDetails("any-key");
        Assert.Equal(global::Quonfig.Sdk.Reason.Error, details.Reason);
        Assert.Equal("ProviderNotReady", details.ErrorCode?.ToString());
        Assert.Null(details.Value);
    }

    [Fact(DisplayName = "pre-ready DOUBLE details report PROVIDER_NOT_READY")]
    public async Task PreReadyDoubleDetailsReportProviderNotReady()
    {
        await using var client = TestSetup.NewClient(new QuonfigOptions
        {
            SdkKey = "itd-init-failure",
            ApiUrls = new[] { "http://127.0.0.1:1", "http://127.0.0.1:2" },
            StreamUrls = Array.Empty<string>(),
            FallbackPollEnabled = false,
            InitTimeout = TimeSpan.FromMilliseconds(500),
            OnInitFailure = OnInitFailure.Continue,
        });
        await client.InitAsync();
        var details = client.GetDoubleDetails("any-key");
        Assert.Equal(global::Quonfig.Sdk.Reason.Error, details.Reason);
        Assert.Equal("ProviderNotReady", details.ErrorCode?.ToString());
        Assert.Null(details.Value);
    }

    [Fact(DisplayName = "pre-ready BOOLEAN details report PROVIDER_NOT_READY")]
    public async Task PreReadyBooleanDetailsReportProviderNotReady()
    {
        await using var client = TestSetup.NewClient(new QuonfigOptions
        {
            SdkKey = "itd-init-failure",
            ApiUrls = new[] { "http://127.0.0.1:1", "http://127.0.0.1:2" },
            StreamUrls = Array.Empty<string>(),
            FallbackPollEnabled = false,
            InitTimeout = TimeSpan.FromMilliseconds(500),
            OnInitFailure = OnInitFailure.Continue,
        });
        await client.InitAsync();
        var details = client.GetBoolDetails("any-key");
        Assert.Equal(global::Quonfig.Sdk.Reason.Error, details.Reason);
        Assert.Equal("ProviderNotReady", details.ErrorCode?.ToString());
        Assert.Null(details.Value);
    }

    [Fact(DisplayName = "pre-ready STRING_LIST details report PROVIDER_NOT_READY")]
    public async Task PreReadyStringListDetailsReportProviderNotReady()
    {
        await using var client = TestSetup.NewClient(new QuonfigOptions
        {
            SdkKey = "itd-init-failure",
            ApiUrls = new[] { "http://127.0.0.1:1", "http://127.0.0.1:2" },
            StreamUrls = Array.Empty<string>(),
            FallbackPollEnabled = false,
            InitTimeout = TimeSpan.FromMilliseconds(500),
            OnInitFailure = OnInitFailure.Continue,
        });
        await client.InitAsync();
        var details = client.GetStringListDetails("any-key");
        Assert.Equal(global::Quonfig.Sdk.Reason.Error, details.Reason);
        Assert.Equal("ProviderNotReady", details.ErrorCode?.ToString());
        Assert.Null(details.Value);
    }

    [Fact(DisplayName = "pre-ready JSON details report PROVIDER_NOT_READY")]
    public async Task PreReadyJsonDetailsReportProviderNotReady()
    {
        await using var client = TestSetup.NewClient(new QuonfigOptions
        {
            SdkKey = "itd-init-failure",
            ApiUrls = new[] { "http://127.0.0.1:1", "http://127.0.0.1:2" },
            StreamUrls = Array.Empty<string>(),
            FallbackPollEnabled = false,
            InitTimeout = TimeSpan.FromMilliseconds(500),
            OnInitFailure = OnInitFailure.Continue,
        });
        await client.InitAsync();
        var details = client.GetJsonDetails("any-key");
        Assert.Equal(global::Quonfig.Sdk.Reason.Error, details.Reason);
        Assert.Equal("ProviderNotReady", details.ErrorCode?.ToString());
        Assert.Null(details.Value);
    }

    [Fact(DisplayName = "pre-ready enabled returns false")]
    public async Task PreReadyEnabledReturnsFalse()
    {
        await using var client = TestSetup.NewClient(new QuonfigOptions
        {
            SdkKey = "itd-init-failure",
            ApiUrls = new[] { "http://127.0.0.1:1", "http://127.0.0.1:2" },
            StreamUrls = Array.Empty<string>(),
            FallbackPollEnabled = false,
            InitTimeout = TimeSpan.FromMilliseconds(500),
            OnInitFailure = OnInitFailure.Continue,
        });
        await client.InitAsync();
        var actual = client.IsFeatureEnabled("any-flag");
        Assert.False(actual);
    }

    [Fact(DisplayName = "pre-ready INT get_or_raise raises missing_default")]
    public async Task PreReadyIntGetOrRaiseRaisesMissingDefault()
    {
        await using var client = TestSetup.NewClient(new QuonfigOptions
        {
            SdkKey = "itd-init-failure",
            ApiUrls = new[] { "http://127.0.0.1:1", "http://127.0.0.1:2" },
            StreamUrls = Array.Empty<string>(),
            FallbackPollEnabled = false,
            InitTimeout = TimeSpan.FromMilliseconds(500),
            OnInitFailure = OnInitFailure.Continue,
        });
        await client.InitAsync();
        Assert.Throws<QuonfigKeyNotFoundException>(() => client.GetLong("any-key"));
    }

    [Fact(DisplayName = "pre-ready DOUBLE get_or_raise raises missing_default")]
    public async Task PreReadyDoubleGetOrRaiseRaisesMissingDefault()
    {
        await using var client = TestSetup.NewClient(new QuonfigOptions
        {
            SdkKey = "itd-init-failure",
            ApiUrls = new[] { "http://127.0.0.1:1", "http://127.0.0.1:2" },
            StreamUrls = Array.Empty<string>(),
            FallbackPollEnabled = false,
            InitTimeout = TimeSpan.FromMilliseconds(500),
            OnInitFailure = OnInitFailure.Continue,
        });
        await client.InitAsync();
        Assert.Throws<QuonfigKeyNotFoundException>(() => client.GetDouble("any-key"));
    }

    [Fact(DisplayName = "pre-ready BOOLEAN get_or_raise raises missing_default")]
    public async Task PreReadyBooleanGetOrRaiseRaisesMissingDefault()
    {
        await using var client = TestSetup.NewClient(new QuonfigOptions
        {
            SdkKey = "itd-init-failure",
            ApiUrls = new[] { "http://127.0.0.1:1", "http://127.0.0.1:2" },
            StreamUrls = Array.Empty<string>(),
            FallbackPollEnabled = false,
            InitTimeout = TimeSpan.FromMilliseconds(500),
            OnInitFailure = OnInitFailure.Continue,
        });
        await client.InitAsync();
        Assert.Throws<QuonfigKeyNotFoundException>(() => client.GetBool("any-key"));
    }

    [Fact(DisplayName = "pre-ready STRING_LIST get_or_raise raises missing_default")]
    public async Task PreReadyStringListGetOrRaiseRaisesMissingDefault()
    {
        await using var client = TestSetup.NewClient(new QuonfigOptions
        {
            SdkKey = "itd-init-failure",
            ApiUrls = new[] { "http://127.0.0.1:1", "http://127.0.0.1:2" },
            StreamUrls = Array.Empty<string>(),
            FallbackPollEnabled = false,
            InitTimeout = TimeSpan.FromMilliseconds(500),
            OnInitFailure = OnInitFailure.Continue,
        });
        await client.InitAsync();
        Assert.Throws<QuonfigKeyNotFoundException>(() => client.GetStringList("any-key"));
    }

    [Fact(DisplayName = "pre-ready DURATION get_or_raise raises missing_default")]
    public async Task PreReadyDurationGetOrRaiseRaisesMissingDefault()
    {
        await using var client = TestSetup.NewClient(new QuonfigOptions
        {
            SdkKey = "itd-init-failure",
            ApiUrls = new[] { "http://127.0.0.1:1", "http://127.0.0.1:2" },
            StreamUrls = Array.Empty<string>(),
            FallbackPollEnabled = false,
            InitTimeout = TimeSpan.FromMilliseconds(500),
            OnInitFailure = OnInitFailure.Continue,
        });
        await client.InitAsync();
        Assert.Throws<QuonfigKeyNotFoundException>(() => client.GetDuration("any-key"));
    }

    [Fact(DisplayName = "pre-ready JSON get_or_raise raises missing_default")]
    public async Task PreReadyJsonGetOrRaiseRaisesMissingDefault()
    {
        await using var client = TestSetup.NewClient(new QuonfigOptions
        {
            SdkKey = "itd-init-failure",
            ApiUrls = new[] { "http://127.0.0.1:1", "http://127.0.0.1:2" },
            StreamUrls = Array.Empty<string>(),
            FallbackPollEnabled = false,
            InitTimeout = TimeSpan.FromMilliseconds(500),
            OnInitFailure = OnInitFailure.Continue,
        });
        await client.InitAsync();
        Assert.Throws<QuonfigKeyNotFoundException>(() => client.GetJson("any-key"));
    }

    [Fact(DisplayName = "init with on_init_failure fail raises at once when every delivery leg answers 404")]
    public async Task InitWithOnInitFailureFailRaisesAtOnceWhenEveryDeliveryLegAnswers404()
    {
        using var leg0 = WireMockServer.Start();
        leg0.Given(Request.Create().UsingAnyMethod()).RespondWith(Response.Create().WithStatusCode(404));
        using var leg1 = WireMockServer.Start();
        leg1.Given(Request.Create().UsingAnyMethod()).RespondWith(Response.Create().WithStatusCode(404));
        await using var client = TestSetup.NewClient(new QuonfigOptions
        {
            SdkKey = "itd-init-failure",
            ApiUrls = new[] { leg0.Urls[0], leg1.Urls[0] },
            StreamUrls = Array.Empty<string>(),
            FallbackPollEnabled = false,
            InitTimeout = TimeSpan.FromMilliseconds(8000),
            OnInitFailure = OnInitFailure.Fail,
        });
        var stopwatch = System.Diagnostics.Stopwatch.StartNew();
        var raised = await Assert.ThrowsAnyAsync<QuonfigInitException>(() => client.InitAsync());
        stopwatch.Stop();
        Assert.False(raised is QuonfigInitTimeoutException, "reason unauthorized, not the init timeout");
        Assert.Equal(QuonfigInitFailureReason.Unauthorized, raised.Reason);
        Assert.True(stopwatch.ElapsedMilliseconds < 4000, $"InitAsync raised after {stopwatch.ElapsedMilliseconds}ms");
    }

    [Fact(DisplayName = "init with on_init_failure fail raises at once when every delivery leg answers 410")]
    public async Task InitWithOnInitFailureFailRaisesAtOnceWhenEveryDeliveryLegAnswers410()
    {
        using var leg0 = WireMockServer.Start();
        leg0.Given(Request.Create().UsingAnyMethod()).RespondWith(Response.Create().WithStatusCode(410));
        using var leg1 = WireMockServer.Start();
        leg1.Given(Request.Create().UsingAnyMethod()).RespondWith(Response.Create().WithStatusCode(410));
        await using var client = TestSetup.NewClient(new QuonfigOptions
        {
            SdkKey = "itd-init-failure",
            ApiUrls = new[] { leg0.Urls[0], leg1.Urls[0] },
            StreamUrls = Array.Empty<string>(),
            FallbackPollEnabled = false,
            InitTimeout = TimeSpan.FromMilliseconds(8000),
            OnInitFailure = OnInitFailure.Fail,
        });
        var stopwatch = System.Diagnostics.Stopwatch.StartNew();
        var raised = await Assert.ThrowsAnyAsync<QuonfigInitException>(() => client.InitAsync());
        stopwatch.Stop();
        Assert.False(raised is QuonfigInitTimeoutException, "reason unauthorized, not the init timeout");
        Assert.Equal(QuonfigInitFailureReason.Unauthorized, raised.Reason);
        Assert.True(stopwatch.ElapsedMilliseconds < 4000, $"InitAsync raised after {stopwatch.ElapsedMilliseconds}ms");
    }

    [Fact(DisplayName = "init with on_init_failure fail raises unavailable after one attempt when only the primary answers 401 and the secondary 503")]
    public async Task InitWithOnInitFailureFailRaisesUnavailableAfterOneAttemptWhenOnlyThePrimaryAnswers401AndTheSecondary503()
    {
        using var leg0 = WireMockServer.Start();
        leg0.Given(Request.Create().UsingAnyMethod()).RespondWith(Response.Create().WithStatusCode(401));
        using var leg1 = WireMockServer.Start();
        leg1.Given(Request.Create().UsingAnyMethod()).RespondWith(Response.Create().WithStatusCode(503));
        await using var client = TestSetup.NewClient(new QuonfigOptions
        {
            SdkKey = "itd-init-failure",
            ApiUrls = new[] { leg0.Urls[0], leg1.Urls[0] },
            StreamUrls = Array.Empty<string>(),
            FallbackPollEnabled = false,
            InitTimeout = TimeSpan.FromMilliseconds(0),
            OnInitFailure = OnInitFailure.Fail,
        });
        var stopwatch = System.Diagnostics.Stopwatch.StartNew();
        var raised = await Assert.ThrowsAnyAsync<QuonfigInitException>(() => client.InitAsync());
        stopwatch.Stop();
        Assert.False(raised is QuonfigInitTimeoutException, "reason unavailable, not the init timeout");
        Assert.Equal(QuonfigInitFailureReason.Unavailable, raised.Reason);
        Assert.True(stopwatch.ElapsedMilliseconds < 5000, $"InitAsync raised after {stopwatch.ElapsedMilliseconds}ms");
    }

    [Fact(DisplayName = "init with on_init_failure fail raises unavailable at the deadline when the primary answers 401 and the secondary hangs")]
    public async Task InitWithOnInitFailureFailRaisesUnavailableAtTheDeadlineWhenThePrimaryAnswers401AndTheSecondaryHangs()
    {
        using var leg0 = WireMockServer.Start();
        leg0.Given(Request.Create().UsingAnyMethod()).RespondWith(Response.Create().WithStatusCode(401));
        await using var client = TestSetup.NewClient(new QuonfigOptions
        {
            SdkKey = "itd-init-failure",
            ApiUrls = new[] { leg0.Urls[0], "http://192.0.2.1:8002" },
            StreamUrls = Array.Empty<string>(),
            FallbackPollEnabled = false,
            InitTimeout = TimeSpan.FromMilliseconds(9000),
            OnInitFailure = OnInitFailure.Fail,
        });
        var stopwatch = System.Diagnostics.Stopwatch.StartNew();
        var raised = await Assert.ThrowsAnyAsync<QuonfigInitException>(() => client.InitAsync());
        stopwatch.Stop();
        Assert.False(raised is QuonfigInitTimeoutException, "reason unavailable, not the init timeout");
        Assert.Equal(QuonfigInitFailureReason.Unavailable, raised.Reason);
        Assert.True(stopwatch.ElapsedMilliseconds < 12000, $"InitAsync raised after {stopwatch.ElapsedMilliseconds}ms");
    }

    [Fact(DisplayName = "init with init_timeout_ms 0 and on_init_failure fail raises after one attempt when every delivery leg refuses the connection")]
    public async Task InitWithInitTimeoutMs0AndOnInitFailureFailRaisesAfterOneAttemptWhenEveryDeliveryLegRefusesTheConnection()
    {
        await using var client = TestSetup.NewClient(new QuonfigOptions
        {
            SdkKey = "itd-init-failure",
            ApiUrls = new[] { "http://127.0.0.1:1", "http://127.0.0.1:2" },
            StreamUrls = Array.Empty<string>(),
            FallbackPollEnabled = false,
            InitTimeout = TimeSpan.FromMilliseconds(0),
            OnInitFailure = OnInitFailure.Fail,
        });
        var stopwatch = System.Diagnostics.Stopwatch.StartNew();
        var raised = await Assert.ThrowsAnyAsync<QuonfigInitException>(() => client.InitAsync());
        stopwatch.Stop();
        Assert.False(raised is QuonfigInitTimeoutException, "reason unavailable, not the init timeout");
        Assert.Equal(QuonfigInitFailureReason.Unavailable, raised.Reason);
        Assert.True(stopwatch.ElapsedMilliseconds < 8000, $"InitAsync raised after {stopwatch.ElapsedMilliseconds}ms");
    }

    [Fact(DisplayName = "get_or_raise returns the default after init with init_timeout_ms 0 continues past refused delivery legs")]
    public async Task GetOrRaiseReturnsTheDefaultAfterInitWithInitTimeoutMs0ContinuesPastRefusedDeliveryLegs()
    {
        await using var client = TestSetup.NewClient(new QuonfigOptions
        {
            SdkKey = "itd-init-failure",
            ApiUrls = new[] { "http://127.0.0.1:1", "http://127.0.0.1:2" },
            StreamUrls = Array.Empty<string>(),
            FallbackPollEnabled = false,
            InitTimeout = TimeSpan.FromMilliseconds(0),
            OnInitFailure = OnInitFailure.Continue,
        });
        await client.InitAsync();
        var actual = client.GetString("any-key", defaultValue: "DEFAULT");
        Assert.Equal("DEFAULT", actual);
    }

    [Fact(DisplayName = "init with on_init_failure fail raises the init timeout when every delivery leg hangs past its per-leg abort")]
    public async Task InitWithOnInitFailureFailRaisesTheInitTimeoutWhenEveryDeliveryLegHangsPastItsPerLegAbort()
    {
        await using var client = TestSetup.NewClient(new QuonfigOptions
        {
            SdkKey = "itd-init-failure",
            ApiUrls = new[] { "http://192.0.2.1:8001", "http://192.0.2.1:8002" },
            StreamUrls = Array.Empty<string>(),
            FallbackPollEnabled = false,
            InitTimeout = TimeSpan.FromMilliseconds(10000),
            OnInitFailure = OnInitFailure.Fail,
        });
        var stopwatch = System.Diagnostics.Stopwatch.StartNew();
        var raised = await Assert.ThrowsAnyAsync<QuonfigInitException>(() => client.InitAsync());
        stopwatch.Stop();
        Assert.IsAssignableFrom<QuonfigInitTimeoutException>(raised);
        Assert.Equal(QuonfigInitFailureReason.Timeout, raised.Reason);
        Assert.True(stopwatch.ElapsedMilliseconds < 14000, $"InitAsync raised after {stopwatch.ElapsedMilliseconds}ms");
    }

    [Fact(DisplayName = "init error never carries the userinfo of a delivery URL")]
    public async Task InitErrorNeverCarriesTheUserinfoOfADeliveryUrl()
    {
        await using var client = TestSetup.NewClient(new QuonfigOptions
        {
            SdkKey = "itd-init-failure",
            ApiUrls = new[] { "http://qfguser:qfgsecret@127.0.0.1:1", "http://qfguser:qfgsecret@127.0.0.1:2" },
            StreamUrls = Array.Empty<string>(),
            FallbackPollEnabled = false,
            InitTimeout = TimeSpan.FromMilliseconds(0),
            OnInitFailure = OnInitFailure.Fail,
        });
        var stopwatch = System.Diagnostics.Stopwatch.StartNew();
        var raised = await Assert.ThrowsAnyAsync<QuonfigInitException>(() => client.InitAsync());
        stopwatch.Stop();
        Assert.False(raised is QuonfigInitTimeoutException, "reason unavailable, not the init timeout");
        Assert.Equal(QuonfigInitFailureReason.Unavailable, raised.Reason);
        Assert.True(stopwatch.ElapsedMilliseconds < 8000, $"InitAsync raised after {stopwatch.ElapsedMilliseconds}ms");
        for (Exception? e = raised; e != null; e = e.InnerException)
        {
            Assert.DoesNotContain("qfgsecret", e.Message, StringComparison.Ordinal);
            Assert.DoesNotContain("qfguser", e.Message, StringComparison.Ordinal);
        }
    }

    [Fact(DisplayName = "init error never carries an upstream response body")]
    public async Task InitErrorNeverCarriesAnUpstreamResponseBody()
    {
        using var leg0 = WireMockServer.Start();
        leg0.Given(Request.Create().UsingAnyMethod()).RespondWith(Response.Create().WithStatusCode(503).WithBody("upstream exploded: qfg-upstream-body-marker"));
        using var leg1 = WireMockServer.Start();
        leg1.Given(Request.Create().UsingAnyMethod()).RespondWith(Response.Create().WithStatusCode(503).WithBody("upstream exploded: qfg-upstream-body-marker"));
        await using var client = TestSetup.NewClient(new QuonfigOptions
        {
            SdkKey = "itd-init-failure",
            ApiUrls = new[] { leg0.Urls[0], leg1.Urls[0] },
            StreamUrls = Array.Empty<string>(),
            FallbackPollEnabled = false,
            InitTimeout = TimeSpan.FromMilliseconds(0),
            OnInitFailure = OnInitFailure.Fail,
        });
        var stopwatch = System.Diagnostics.Stopwatch.StartNew();
        var raised = await Assert.ThrowsAnyAsync<QuonfigInitException>(() => client.InitAsync());
        stopwatch.Stop();
        Assert.False(raised is QuonfigInitTimeoutException, "reason unavailable, not the init timeout");
        Assert.Equal(QuonfigInitFailureReason.Unavailable, raised.Reason);
        Assert.True(stopwatch.ElapsedMilliseconds < 5000, $"InitAsync raised after {stopwatch.ElapsedMilliseconds}ms");
        for (Exception? e = raised; e != null; e = e.InnerException)
        {
            Assert.DoesNotContain("qfg-upstream-body-marker", e.Message, StringComparison.Ordinal);
        }
    }

    [Fact(DisplayName = "raises an error if a config is provided by a missing environment variable")]
    public async Task RaisesAnErrorIfAConfigIsProvidedByAMissingEnvironmentVariable()
    {
        await using var client = TestSetup.NewClient(new QuonfigOptions
        {
            Datadir = TestSetup.DATADIR,
            Environment = TestSetup.ENV_ID,
        });
        Assert.Throws<QuonfigEnvVarNotSetException>(() => client.GetString("provided.by.missing.env.var"));
    }

    [Fact(DisplayName = "raises an error if a weighted variant is provided by a missing environment variable")]
    public async Task RaisesAnErrorIfAWeightedVariantIsProvidedByAMissingEnvironmentVariable()
    {
        await using var client = TestSetup.NewClient(new QuonfigOptions
        {
            Datadir = TestSetup.DATADIR,
            Environment = TestSetup.ENV_ID,
        });
        Assert.Throws<QuonfigEnvVarNotSetException>(() => client.GetString("weighted.variant.provided.missing", new ContextSet { ["user"] = new ContextProperties { ["tracking_id"] = "92a202f2" } }));
    }

    [Fact(DisplayName = "get_or_raise on a weighted ENV_VAR variant returns the env var coerced to int")]
    public async Task GetOrRaiseOnAWeightedEnvVarVariantReturnsTheEnvVarCoercedToInt()
    {
        await using var client = TestSetup.NewClient(new QuonfigOptions
        {
            Datadir = TestSetup.DATADIR,
            Environment = TestSetup.ENV_ID,
        });
        var actual = client.GetLong("weighted.variant.provided.int", new ContextSet { ["user"] = new ContextProperties { ["tracking_id"] = "92a202f2" } });
        Assert.Equal(1234L, actual);
    }

    [Fact(DisplayName = "raises an error if an env-var-provided config cannot be coerced to configured type")]
    public async Task RaisesAnErrorIfAnEnvVarProvidedConfigCannotBeCoercedToConfiguredType()
    {
        await using var client = TestSetup.NewClient(new QuonfigOptions
        {
            Datadir = TestSetup.DATADIR,
            Environment = TestSetup.ENV_ID,
        });
        Assert.Throws<QuonfigCoercionException>(() => client.GetLong("provided.not.a.number"));
    }

    [Fact(DisplayName = "coercion error for an int env var names the variable and never its value")]
    public async Task CoercionErrorForAnIntEnvVarNamesTheVariableAndNeverItsValue()
    {
        using var env = TestSetup.Env("QUONFIG_ITD_SECRET_ENV", "postgres://admin:hunter2@db");
        await using var client = TestSetup.NewClient(new QuonfigOptions
        {
            Datadir = TestSetup.DATADIR,
            Environment = TestSetup.ENV_ID,
        });
        var raised = Assert.Throws<QuonfigCoercionException>(() => client.GetLong("provided.secret.not.an.int"));
        Assert.Contains("environment variable \"QUONFIG_ITD_SECRET_ENV\" cannot be converted to int for config \"provided.secret.not.an.int\"", raised.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("hunter2", raised.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("postgres://", raised.Message, StringComparison.Ordinal);
    }

    [Fact(DisplayName = "coercion error for a double env var names the variable and never its value")]
    public async Task CoercionErrorForADoubleEnvVarNamesTheVariableAndNeverItsValue()
    {
        using var env = TestSetup.Env("QUONFIG_ITD_SECRET_ENV", "postgres://admin:hunter2@db");
        await using var client = TestSetup.NewClient(new QuonfigOptions
        {
            Datadir = TestSetup.DATADIR,
            Environment = TestSetup.ENV_ID,
        });
        var raised = Assert.Throws<QuonfigCoercionException>(() => client.GetDouble("provided.secret.not.a.double"));
        Assert.Contains("environment variable \"QUONFIG_ITD_SECRET_ENV\" cannot be converted to double for config \"provided.secret.not.a.double\"", raised.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("hunter2", raised.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("postgres://", raised.Message, StringComparison.Ordinal);
    }

    [Fact(DisplayName = "get_or_raise decrypts a qf1 secret")]
    public async Task GetOrRaiseDecryptsAQf1Secret()
    {
        using var env = TestSetup.Env("QUONFIG_KEYSET", Qf1TestKeyset("QUONFIG_KEYSET/1"), "QUONFIG_KEYSETX", Qf1TestKeyset("QUONFIG_KEYSET_TEST/1"), "QUONFIG_KEYSET_TEST", Qf1TestKeyset("QUONFIG_KEYSET_TEST/1"), "QUONFIG_KEYSET_TEST_PROD", Qf1TestKeyset("QUONFIG_KEYSET_TEST_PROD/new", "QUONFIG_KEYSET_TEST_PROD/old"));
        await using var client = TestSetup.NewClient(new QuonfigOptions
        {
            Datadir = TestSetup.DATADIR,
            Environment = TestSetup.ENV_ID,
        });
        var actual = client.GetString("qf1.secret.short");
        Assert.Equal("hello", actual);
    }

    [Fact(DisplayName = "raises unable_to_decrypt for a qf1 secret on a keyset the environment does not hold")]
    public async Task RaisesUnableToDecryptForAQf1SecretOnAKeysetTheEnvironmentDoesNotHold()
    {
        using var env = TestSetup.Env("QUONFIG_KEYSET", Qf1TestKeyset("QUONFIG_KEYSET/1"), "QUONFIG_KEYSETX", Qf1TestKeyset("QUONFIG_KEYSET_TEST/1"), "QUONFIG_KEYSET_TEST", Qf1TestKeyset("QUONFIG_KEYSET_TEST/1"), "QUONFIG_KEYSET_TEST_PROD", Qf1TestKeyset("QUONFIG_KEYSET_TEST_PROD/new", "QUONFIG_KEYSET_TEST_PROD/old"));
        await using var client = TestSetup.NewClient(new QuonfigOptions
        {
            Datadir = TestSetup.DATADIR,
            Environment = TestSetup.ENV_ID,
        });
        var raised = Assert.Throws<QuonfigDecryptionException>(() => client.GetString("qf1.secret.keyset.missing"));
        Assert.DoesNotContain("qf1-priv-", raised.Message, StringComparison.Ordinal);
    }

    [Fact(DisplayName = "raises unable_to_decrypt for a qf1 secret whose fingerprint is not held")]
    public async Task RaisesUnableToDecryptForAQf1SecretWhoseFingerprintIsNotHeld()
    {
        using var env = TestSetup.Env("QUONFIG_KEYSET", Qf1TestKeyset("QUONFIG_KEYSET/1"), "QUONFIG_KEYSETX", Qf1TestKeyset("QUONFIG_KEYSET_TEST/1"), "QUONFIG_KEYSET_TEST", Qf1TestKeyset("QUONFIG_KEYSET_TEST/1"), "QUONFIG_KEYSET_TEST_PROD", Qf1TestKeyset("QUONFIG_KEYSET_TEST_PROD/new", "QUONFIG_KEYSET_TEST_PROD/old"));
        await using var client = TestSetup.NewClient(new QuonfigOptions
        {
            Datadir = TestSetup.DATADIR,
            Environment = TestSetup.ENV_ID,
        });
        var raised = Assert.Throws<QuonfigDecryptionException>(() => client.GetString("qf1.secret.key.not.held"));
        Assert.DoesNotContain("qf1-priv-", raised.Message, StringComparison.Ordinal);
    }

    [Fact(DisplayName = "raises unable_to_decrypt for a qf1 secret held only under another keyset")]
    public async Task RaisesUnableToDecryptForAQf1SecretHeldOnlyUnderAnotherKeyset()
    {
        using var env = TestSetup.Env("QUONFIG_KEYSET", Qf1TestKeyset("QUONFIG_KEYSET/1"), "QUONFIG_KEYSETX", Qf1TestKeyset("QUONFIG_KEYSET_TEST/1"), "QUONFIG_KEYSET_TEST", Qf1TestKeyset("QUONFIG_KEYSET_TEST/1"), "QUONFIG_KEYSET_TEST_PROD", Qf1TestKeyset("QUONFIG_KEYSET_TEST_PROD/new", "QUONFIG_KEYSET_TEST_PROD/old"));
        await using var client = TestSetup.NewClient(new QuonfigOptions
        {
            Datadir = TestSetup.DATADIR,
            Environment = TestSetup.ENV_ID,
        });
        var raised = Assert.Throws<QuonfigDecryptionException>(() => client.GetString("qf1.secret.cross.keyset"));
        Assert.DoesNotContain("qf1-priv-", raised.Message, StringComparison.Ordinal);
    }

    [Fact(DisplayName = "raises unable_to_decrypt for a qf1 secret with a tampered header")]
    public async Task RaisesUnableToDecryptForAQf1SecretWithATamperedHeader()
    {
        using var env = TestSetup.Env("QUONFIG_KEYSET", Qf1TestKeyset("QUONFIG_KEYSET/1"), "QUONFIG_KEYSETX", Qf1TestKeyset("QUONFIG_KEYSET_TEST/1"), "QUONFIG_KEYSET_TEST", Qf1TestKeyset("QUONFIG_KEYSET_TEST/1"), "QUONFIG_KEYSET_TEST_PROD", Qf1TestKeyset("QUONFIG_KEYSET_TEST_PROD/new", "QUONFIG_KEYSET_TEST_PROD/old"));
        await using var client = TestSetup.NewClient(new QuonfigOptions
        {
            Datadir = TestSetup.DATADIR,
            Environment = TestSetup.ENV_ID,
        });
        var raised = Assert.Throws<QuonfigDecryptionException>(() => client.GetString("qf1.secret.tampered.header"));
        Assert.DoesNotContain("qf1-priv-", raised.Message, StringComparison.Ordinal);
    }

    [Fact(DisplayName = "raises unable_to_decrypt for a qf1 secret whose keyset name is invalid even when that env var holds its key")]
    public async Task RaisesUnableToDecryptForAQf1SecretWhoseKeysetNameIsInvalidEvenWhenThatEnvVarHoldsItsKey()
    {
        using var env = TestSetup.Env("QUONFIG_KEYSET", Qf1TestKeyset("QUONFIG_KEYSET/1"), "QUONFIG_KEYSETX", Qf1TestKeyset("QUONFIG_KEYSET_TEST/1"), "QUONFIG_KEYSET_TEST", Qf1TestKeyset("QUONFIG_KEYSET_TEST/1"), "QUONFIG_KEYSET_TEST_PROD", Qf1TestKeyset("QUONFIG_KEYSET_TEST_PROD/new", "QUONFIG_KEYSET_TEST_PROD/old"));
        await using var client = TestSetup.NewClient(new QuonfigOptions
        {
            Datadir = TestSetup.DATADIR,
            Environment = TestSetup.ENV_ID,
        });
        var raised = Assert.Throws<QuonfigDecryptionException>(() => client.GetString("qf1.secret.keyset.name.invalid"));
        Assert.DoesNotContain("qf1-priv-", raised.Message, StringComparison.Ordinal);
    }

    [Fact(DisplayName = "raises unable_to_decrypt for a qf1 secret with a trailing colon")]
    public async Task RaisesUnableToDecryptForAQf1SecretWithATrailingColon()
    {
        using var env = TestSetup.Env("QUONFIG_KEYSET", Qf1TestKeyset("QUONFIG_KEYSET/1"), "QUONFIG_KEYSETX", Qf1TestKeyset("QUONFIG_KEYSET_TEST/1"), "QUONFIG_KEYSET_TEST", Qf1TestKeyset("QUONFIG_KEYSET_TEST/1"), "QUONFIG_KEYSET_TEST_PROD", Qf1TestKeyset("QUONFIG_KEYSET_TEST_PROD/new", "QUONFIG_KEYSET_TEST_PROD/old"));
        await using var client = TestSetup.NewClient(new QuonfigOptions
        {
            Datadir = TestSetup.DATADIR,
            Environment = TestSetup.ENV_ID,
        });
        var raised = Assert.Throws<QuonfigDecryptionException>(() => client.GetString("qf1.secret.trailing.colon"));
        Assert.DoesNotContain("qf1-priv-", raised.Message, StringComparison.Ordinal);
    }

    [Fact(DisplayName = "raises unable_to_decrypt for a qf1 secret whose shared secret is all zero")]
    public async Task RaisesUnableToDecryptForAQf1SecretWhoseSharedSecretIsAllZero()
    {
        using var env = TestSetup.Env("QUONFIG_KEYSET", Qf1TestKeyset("QUONFIG_KEYSET/1"), "QUONFIG_KEYSETX", Qf1TestKeyset("QUONFIG_KEYSET_TEST/1"), "QUONFIG_KEYSET_TEST", Qf1TestKeyset("QUONFIG_KEYSET_TEST/1"), "QUONFIG_KEYSET_TEST_PROD", Qf1TestKeyset("QUONFIG_KEYSET_TEST_PROD/new", "QUONFIG_KEYSET_TEST_PROD/old"));
        await using var client = TestSetup.NewClient(new QuonfigOptions
        {
            Datadir = TestSetup.DATADIR,
            Environment = TestSetup.ENV_ID,
        });
        var raised = Assert.Throws<QuonfigDecryptionException>(() => client.GetString("qf1.secret.low.order.ephemeral"));
        Assert.DoesNotContain("qf1-priv-", raised.Message, StringComparison.Ordinal);
    }

    [Fact(DisplayName = "raises an error if an env-var-provided duration 30s cannot be coerced")]
    public async Task RaisesAnErrorIfAnEnvVarProvidedDuration30sCannotBeCoerced()
    {
        using var env = TestSetup.Env("QUONFIG_ITD_DURATION_30S", "30s");
        await using var client = TestSetup.NewClient(new QuonfigOptions
        {
            Datadir = TestSetup.DATADIR,
            Environment = TestSetup.ENV_ID,
        });
        Assert.Throws<QuonfigCoercionException>(() => client.GetDuration("provided.duration.malformed.30s"));
    }

    [Fact(DisplayName = "raises an error if an env-var-provided duration PT0.5H cannot be coerced")]
    public async Task RaisesAnErrorIfAnEnvVarProvidedDurationPt05hCannotBeCoerced()
    {
        using var env = TestSetup.Env("QUONFIG_ITD_DURATION_PT0_5H", "PT0.5H");
        await using var client = TestSetup.NewClient(new QuonfigOptions
        {
            Datadir = TestSetup.DATADIR,
            Environment = TestSetup.ENV_ID,
        });
        Assert.Throws<QuonfigCoercionException>(() => client.GetDuration("provided.duration.malformed.PT0.5H"));
    }

    [Fact(DisplayName = "raises an error if an env-var-provided duration P1DT cannot be coerced")]
    public async Task RaisesAnErrorIfAnEnvVarProvidedDurationP1dtCannotBeCoerced()
    {
        using var env = TestSetup.Env("QUONFIG_ITD_DURATION_P1DT", "P1DT");
        await using var client = TestSetup.NewClient(new QuonfigOptions
        {
            Datadir = TestSetup.DATADIR,
            Environment = TestSetup.ENV_ID,
        });
        Assert.Throws<QuonfigCoercionException>(() => client.GetDuration("provided.duration.malformed.P1DT"));
    }

    [Fact(DisplayName = "raises an error if an env-var-provided duration garbage cannot be coerced")]
    public async Task RaisesAnErrorIfAnEnvVarProvidedDurationGarbageCannotBeCoerced()
    {
        using var env = TestSetup.Env("QUONFIG_ITD_DURATION_GARBAGE", "garbage");
        await using var client = TestSetup.NewClient(new QuonfigOptions
        {
            Datadir = TestSetup.DATADIR,
            Environment = TestSetup.ENV_ID,
        });
        Assert.Throws<QuonfigCoercionException>(() => client.GetDuration("provided.duration.malformed.garbage"));
    }

    [Fact(DisplayName = "raises an error if a stored duration 30s cannot be coerced")]
    public async Task RaisesAnErrorIfAStoredDuration30sCannotBeCoerced()
    {
        await using var client = TestSetup.NewClient(new QuonfigOptions
        {
            Datadir = TestSetup.DATADIR,
            Environment = TestSetup.ENV_ID,
        });
        Assert.Throws<QuonfigCoercionException>(() => client.GetDuration("test.duration.malformed.30s"));
    }

    [Fact(DisplayName = "raises an error if a stored duration PT0.5H cannot be coerced")]
    public async Task RaisesAnErrorIfAStoredDurationPt05hCannotBeCoerced()
    {
        await using var client = TestSetup.NewClient(new QuonfigOptions
        {
            Datadir = TestSetup.DATADIR,
            Environment = TestSetup.ENV_ID,
        });
        Assert.Throws<QuonfigCoercionException>(() => client.GetDuration("test.duration.malformed.PT0.5H"));
    }

    [Fact(DisplayName = "raises an error if a stored duration P1DT cannot be coerced")]
    public async Task RaisesAnErrorIfAStoredDurationP1dtCannotBeCoerced()
    {
        await using var client = TestSetup.NewClient(new QuonfigOptions
        {
            Datadir = TestSetup.DATADIR,
            Environment = TestSetup.ENV_ID,
        });
        Assert.Throws<QuonfigCoercionException>(() => client.GetDuration("test.duration.malformed.P1DT"));
    }

    [Fact(DisplayName = "raises an error if a stored duration garbage cannot be coerced")]
    public async Task RaisesAnErrorIfAStoredDurationGarbageCannotBeCoerced()
    {
        await using var client = TestSetup.NewClient(new QuonfigOptions
        {
            Datadir = TestSetup.DATADIR,
            Environment = TestSetup.ENV_ID,
        });
        Assert.Throws<QuonfigCoercionException>(() => client.GetDuration("test.duration.malformed.garbage"));
    }

    [Fact(DisplayName = "raises an error if a stored duration empty cannot be coerced")]
    public async Task RaisesAnErrorIfAStoredDurationEmptyCannotBeCoerced()
    {
        await using var client = TestSetup.NewClient(new QuonfigOptions
        {
            Datadir = TestSetup.DATADIR,
            Environment = TestSetup.ENV_ID,
        });
        Assert.Throws<QuonfigCoercionException>(() => client.GetDuration("test.duration.malformed.empty"));
    }

    [Fact(DisplayName = "STRING get_or_raise on stored int raises type_mismatch")]
    public async Task StringGetOrRaiseOnStoredIntRaisesTypeMismatch()
    {
        await using var client = TestSetup.NewClient(new QuonfigOptions
        {
            Datadir = TestSetup.DATADIR,
            Environment = TestSetup.ENV_ID,
        });
        Assert.Throws<QuonfigTypeMismatchException>(() => client.GetString("getter.contract.int"));
    }

    [Fact(DisplayName = "STRING get_or_raise on stored double raises type_mismatch")]
    public async Task StringGetOrRaiseOnStoredDoubleRaisesTypeMismatch()
    {
        await using var client = TestSetup.NewClient(new QuonfigOptions
        {
            Datadir = TestSetup.DATADIR,
            Environment = TestSetup.ENV_ID,
        });
        Assert.Throws<QuonfigTypeMismatchException>(() => client.GetString("getter.contract.double"));
    }

    [Fact(DisplayName = "STRING get_or_raise on stored bool raises type_mismatch")]
    public async Task StringGetOrRaiseOnStoredBoolRaisesTypeMismatch()
    {
        await using var client = TestSetup.NewClient(new QuonfigOptions
        {
            Datadir = TestSetup.DATADIR,
            Environment = TestSetup.ENV_ID,
        });
        Assert.Throws<QuonfigTypeMismatchException>(() => client.GetString("getter.contract.bool"));
    }

    [Fact(DisplayName = "STRING get_or_raise on stored string_list raises type_mismatch")]
    public async Task StringGetOrRaiseOnStoredStringListRaisesTypeMismatch()
    {
        await using var client = TestSetup.NewClient(new QuonfigOptions
        {
            Datadir = TestSetup.DATADIR,
            Environment = TestSetup.ENV_ID,
        });
        Assert.Throws<QuonfigTypeMismatchException>(() => client.GetString("getter.contract.string_list"));
    }

    [Fact(DisplayName = "STRING get_or_raise on stored json raises type_mismatch")]
    public async Task StringGetOrRaiseOnStoredJsonRaisesTypeMismatch()
    {
        await using var client = TestSetup.NewClient(new QuonfigOptions
        {
            Datadir = TestSetup.DATADIR,
            Environment = TestSetup.ENV_ID,
        });
        Assert.Throws<QuonfigTypeMismatchException>(() => client.GetString("getter.contract.json"));
    }

    [Fact(DisplayName = "STRING get_or_raise on stored duration raises type_mismatch")]
    public async Task StringGetOrRaiseOnStoredDurationRaisesTypeMismatch()
    {
        await using var client = TestSetup.NewClient(new QuonfigOptions
        {
            Datadir = TestSetup.DATADIR,
            Environment = TestSetup.ENV_ID,
        });
        Assert.Throws<QuonfigTypeMismatchException>(() => client.GetString("getter.contract.duration"));
    }

    [Fact(DisplayName = "INT get_or_raise on stored string raises type_mismatch")]
    public async Task IntGetOrRaiseOnStoredStringRaisesTypeMismatch()
    {
        await using var client = TestSetup.NewClient(new QuonfigOptions
        {
            Datadir = TestSetup.DATADIR,
            Environment = TestSetup.ENV_ID,
        });
        Assert.Throws<QuonfigTypeMismatchException>(() => client.GetLong("getter.contract.string"));
    }

    [Fact(DisplayName = "INT get_or_raise on stored double 3.9 raises type_mismatch")]
    public async Task IntGetOrRaiseOnStoredDouble39RaisesTypeMismatch()
    {
        await using var client = TestSetup.NewClient(new QuonfigOptions
        {
            Datadir = TestSetup.DATADIR,
            Environment = TestSetup.ENV_ID,
        });
        Assert.Throws<QuonfigTypeMismatchException>(() => client.GetLong("getter.contract.double"));
    }

    [Fact(DisplayName = "INT get_or_raise on stored bool raises type_mismatch")]
    public async Task IntGetOrRaiseOnStoredBoolRaisesTypeMismatch()
    {
        await using var client = TestSetup.NewClient(new QuonfigOptions
        {
            Datadir = TestSetup.DATADIR,
            Environment = TestSetup.ENV_ID,
        });
        Assert.Throws<QuonfigTypeMismatchException>(() => client.GetLong("getter.contract.bool"));
    }

    [Fact(DisplayName = "INT get_or_raise on stored string_list raises type_mismatch")]
    public async Task IntGetOrRaiseOnStoredStringListRaisesTypeMismatch()
    {
        await using var client = TestSetup.NewClient(new QuonfigOptions
        {
            Datadir = TestSetup.DATADIR,
            Environment = TestSetup.ENV_ID,
        });
        Assert.Throws<QuonfigTypeMismatchException>(() => client.GetLong("getter.contract.string_list"));
    }

    [Fact(DisplayName = "INT get_or_raise on stored json raises type_mismatch")]
    public async Task IntGetOrRaiseOnStoredJsonRaisesTypeMismatch()
    {
        await using var client = TestSetup.NewClient(new QuonfigOptions
        {
            Datadir = TestSetup.DATADIR,
            Environment = TestSetup.ENV_ID,
        });
        Assert.Throws<QuonfigTypeMismatchException>(() => client.GetLong("getter.contract.json"));
    }

    [Fact(DisplayName = "INT get_or_raise on stored duration raises type_mismatch")]
    public async Task IntGetOrRaiseOnStoredDurationRaisesTypeMismatch()
    {
        await using var client = TestSetup.NewClient(new QuonfigOptions
        {
            Datadir = TestSetup.DATADIR,
            Environment = TestSetup.ENV_ID,
        });
        Assert.Throws<QuonfigTypeMismatchException>(() => client.GetLong("getter.contract.duration"));
    }

    [Fact(DisplayName = "DOUBLE get_or_raise on stored string raises type_mismatch")]
    public async Task DoubleGetOrRaiseOnStoredStringRaisesTypeMismatch()
    {
        await using var client = TestSetup.NewClient(new QuonfigOptions
        {
            Datadir = TestSetup.DATADIR,
            Environment = TestSetup.ENV_ID,
        });
        Assert.Throws<QuonfigTypeMismatchException>(() => client.GetDouble("getter.contract.string"));
    }

    [Fact(DisplayName = "DOUBLE get_or_raise on stored bool raises type_mismatch")]
    public async Task DoubleGetOrRaiseOnStoredBoolRaisesTypeMismatch()
    {
        await using var client = TestSetup.NewClient(new QuonfigOptions
        {
            Datadir = TestSetup.DATADIR,
            Environment = TestSetup.ENV_ID,
        });
        Assert.Throws<QuonfigTypeMismatchException>(() => client.GetDouble("getter.contract.bool"));
    }

    [Fact(DisplayName = "DOUBLE get_or_raise on stored string_list raises type_mismatch")]
    public async Task DoubleGetOrRaiseOnStoredStringListRaisesTypeMismatch()
    {
        await using var client = TestSetup.NewClient(new QuonfigOptions
        {
            Datadir = TestSetup.DATADIR,
            Environment = TestSetup.ENV_ID,
        });
        Assert.Throws<QuonfigTypeMismatchException>(() => client.GetDouble("getter.contract.string_list"));
    }

    [Fact(DisplayName = "DOUBLE get_or_raise on stored json raises type_mismatch")]
    public async Task DoubleGetOrRaiseOnStoredJsonRaisesTypeMismatch()
    {
        await using var client = TestSetup.NewClient(new QuonfigOptions
        {
            Datadir = TestSetup.DATADIR,
            Environment = TestSetup.ENV_ID,
        });
        Assert.Throws<QuonfigTypeMismatchException>(() => client.GetDouble("getter.contract.json"));
    }

    [Fact(DisplayName = "DOUBLE get_or_raise on stored duration raises type_mismatch")]
    public async Task DoubleGetOrRaiseOnStoredDurationRaisesTypeMismatch()
    {
        await using var client = TestSetup.NewClient(new QuonfigOptions
        {
            Datadir = TestSetup.DATADIR,
            Environment = TestSetup.ENV_ID,
        });
        Assert.Throws<QuonfigTypeMismatchException>(() => client.GetDouble("getter.contract.duration"));
    }

    [Fact(DisplayName = "BOOLEAN get_or_raise on stored string raises type_mismatch")]
    public async Task BooleanGetOrRaiseOnStoredStringRaisesTypeMismatch()
    {
        await using var client = TestSetup.NewClient(new QuonfigOptions
        {
            Datadir = TestSetup.DATADIR,
            Environment = TestSetup.ENV_ID,
        });
        Assert.Throws<QuonfigTypeMismatchException>(() => client.GetBool("getter.contract.string"));
    }

    [Fact(DisplayName = "BOOLEAN get_or_raise on stored int raises type_mismatch")]
    public async Task BooleanGetOrRaiseOnStoredIntRaisesTypeMismatch()
    {
        await using var client = TestSetup.NewClient(new QuonfigOptions
        {
            Datadir = TestSetup.DATADIR,
            Environment = TestSetup.ENV_ID,
        });
        Assert.Throws<QuonfigTypeMismatchException>(() => client.GetBool("getter.contract.int"));
    }

    [Fact(DisplayName = "BOOLEAN get_or_raise on stored double raises type_mismatch")]
    public async Task BooleanGetOrRaiseOnStoredDoubleRaisesTypeMismatch()
    {
        await using var client = TestSetup.NewClient(new QuonfigOptions
        {
            Datadir = TestSetup.DATADIR,
            Environment = TestSetup.ENV_ID,
        });
        Assert.Throws<QuonfigTypeMismatchException>(() => client.GetBool("getter.contract.double"));
    }

    [Fact(DisplayName = "BOOLEAN get_or_raise on stored string_list raises type_mismatch")]
    public async Task BooleanGetOrRaiseOnStoredStringListRaisesTypeMismatch()
    {
        await using var client = TestSetup.NewClient(new QuonfigOptions
        {
            Datadir = TestSetup.DATADIR,
            Environment = TestSetup.ENV_ID,
        });
        Assert.Throws<QuonfigTypeMismatchException>(() => client.GetBool("getter.contract.string_list"));
    }

    [Fact(DisplayName = "BOOLEAN get_or_raise on stored json raises type_mismatch")]
    public async Task BooleanGetOrRaiseOnStoredJsonRaisesTypeMismatch()
    {
        await using var client = TestSetup.NewClient(new QuonfigOptions
        {
            Datadir = TestSetup.DATADIR,
            Environment = TestSetup.ENV_ID,
        });
        Assert.Throws<QuonfigTypeMismatchException>(() => client.GetBool("getter.contract.json"));
    }

    [Fact(DisplayName = "BOOLEAN get_or_raise on stored duration raises type_mismatch")]
    public async Task BooleanGetOrRaiseOnStoredDurationRaisesTypeMismatch()
    {
        await using var client = TestSetup.NewClient(new QuonfigOptions
        {
            Datadir = TestSetup.DATADIR,
            Environment = TestSetup.ENV_ID,
        });
        Assert.Throws<QuonfigTypeMismatchException>(() => client.GetBool("getter.contract.duration"));
    }

    [Fact(DisplayName = "STRING_LIST get_or_raise on stored string raises type_mismatch")]
    public async Task StringListGetOrRaiseOnStoredStringRaisesTypeMismatch()
    {
        await using var client = TestSetup.NewClient(new QuonfigOptions
        {
            Datadir = TestSetup.DATADIR,
            Environment = TestSetup.ENV_ID,
        });
        Assert.Throws<QuonfigTypeMismatchException>(() => client.GetStringList("getter.contract.string"));
    }

    [Fact(DisplayName = "STRING_LIST get_or_raise on stored int raises type_mismatch")]
    public async Task StringListGetOrRaiseOnStoredIntRaisesTypeMismatch()
    {
        await using var client = TestSetup.NewClient(new QuonfigOptions
        {
            Datadir = TestSetup.DATADIR,
            Environment = TestSetup.ENV_ID,
        });
        Assert.Throws<QuonfigTypeMismatchException>(() => client.GetStringList("getter.contract.int"));
    }

    [Fact(DisplayName = "STRING_LIST get_or_raise on stored double raises type_mismatch")]
    public async Task StringListGetOrRaiseOnStoredDoubleRaisesTypeMismatch()
    {
        await using var client = TestSetup.NewClient(new QuonfigOptions
        {
            Datadir = TestSetup.DATADIR,
            Environment = TestSetup.ENV_ID,
        });
        Assert.Throws<QuonfigTypeMismatchException>(() => client.GetStringList("getter.contract.double"));
    }

    [Fact(DisplayName = "STRING_LIST get_or_raise on stored bool raises type_mismatch")]
    public async Task StringListGetOrRaiseOnStoredBoolRaisesTypeMismatch()
    {
        await using var client = TestSetup.NewClient(new QuonfigOptions
        {
            Datadir = TestSetup.DATADIR,
            Environment = TestSetup.ENV_ID,
        });
        Assert.Throws<QuonfigTypeMismatchException>(() => client.GetStringList("getter.contract.bool"));
    }

    [Fact(DisplayName = "STRING_LIST get_or_raise on stored json raises type_mismatch")]
    public async Task StringListGetOrRaiseOnStoredJsonRaisesTypeMismatch()
    {
        await using var client = TestSetup.NewClient(new QuonfigOptions
        {
            Datadir = TestSetup.DATADIR,
            Environment = TestSetup.ENV_ID,
        });
        Assert.Throws<QuonfigTypeMismatchException>(() => client.GetStringList("getter.contract.json"));
    }

    [Fact(DisplayName = "STRING_LIST get_or_raise on stored duration raises type_mismatch")]
    public async Task StringListGetOrRaiseOnStoredDurationRaisesTypeMismatch()
    {
        await using var client = TestSetup.NewClient(new QuonfigOptions
        {
            Datadir = TestSetup.DATADIR,
            Environment = TestSetup.ENV_ID,
        });
        Assert.Throws<QuonfigTypeMismatchException>(() => client.GetStringList("getter.contract.duration"));
    }

    [Fact(DisplayName = "JSON get_or_raise on stored string raises type_mismatch")]
    public async Task JsonGetOrRaiseOnStoredStringRaisesTypeMismatch()
    {
        await using var client = TestSetup.NewClient(new QuonfigOptions
        {
            Datadir = TestSetup.DATADIR,
            Environment = TestSetup.ENV_ID,
        });
        Assert.Throws<QuonfigTypeMismatchException>(() => client.GetJson("getter.contract.string"));
    }

    [Fact(DisplayName = "JSON get_or_raise on stored int raises type_mismatch")]
    public async Task JsonGetOrRaiseOnStoredIntRaisesTypeMismatch()
    {
        await using var client = TestSetup.NewClient(new QuonfigOptions
        {
            Datadir = TestSetup.DATADIR,
            Environment = TestSetup.ENV_ID,
        });
        Assert.Throws<QuonfigTypeMismatchException>(() => client.GetJson("getter.contract.int"));
    }

    [Fact(DisplayName = "JSON get_or_raise on stored double raises type_mismatch")]
    public async Task JsonGetOrRaiseOnStoredDoubleRaisesTypeMismatch()
    {
        await using var client = TestSetup.NewClient(new QuonfigOptions
        {
            Datadir = TestSetup.DATADIR,
            Environment = TestSetup.ENV_ID,
        });
        Assert.Throws<QuonfigTypeMismatchException>(() => client.GetJson("getter.contract.double"));
    }

    [Fact(DisplayName = "JSON get_or_raise on stored bool raises type_mismatch")]
    public async Task JsonGetOrRaiseOnStoredBoolRaisesTypeMismatch()
    {
        await using var client = TestSetup.NewClient(new QuonfigOptions
        {
            Datadir = TestSetup.DATADIR,
            Environment = TestSetup.ENV_ID,
        });
        Assert.Throws<QuonfigTypeMismatchException>(() => client.GetJson("getter.contract.bool"));
    }

    [Fact(DisplayName = "JSON get_or_raise on stored string_list raises type_mismatch")]
    public async Task JsonGetOrRaiseOnStoredStringListRaisesTypeMismatch()
    {
        await using var client = TestSetup.NewClient(new QuonfigOptions
        {
            Datadir = TestSetup.DATADIR,
            Environment = TestSetup.ENV_ID,
        });
        Assert.Throws<QuonfigTypeMismatchException>(() => client.GetJson("getter.contract.string_list"));
    }

    [Fact(DisplayName = "JSON get_or_raise on stored duration raises type_mismatch")]
    public async Task JsonGetOrRaiseOnStoredDurationRaisesTypeMismatch()
    {
        await using var client = TestSetup.NewClient(new QuonfigOptions
        {
            Datadir = TestSetup.DATADIR,
            Environment = TestSetup.ENV_ID,
        });
        Assert.Throws<QuonfigTypeMismatchException>(() => client.GetJson("getter.contract.duration"));
    }

    [Fact(DisplayName = "DURATION get_or_raise on stored string raises type_mismatch")]
    public async Task DurationGetOrRaiseOnStoredStringRaisesTypeMismatch()
    {
        await using var client = TestSetup.NewClient(new QuonfigOptions
        {
            Datadir = TestSetup.DATADIR,
            Environment = TestSetup.ENV_ID,
        });
        Assert.Throws<QuonfigTypeMismatchException>(() => client.GetDuration("getter.contract.string"));
    }

    [Fact(DisplayName = "DURATION get_or_raise on stored int raises type_mismatch")]
    public async Task DurationGetOrRaiseOnStoredIntRaisesTypeMismatch()
    {
        await using var client = TestSetup.NewClient(new QuonfigOptions
        {
            Datadir = TestSetup.DATADIR,
            Environment = TestSetup.ENV_ID,
        });
        Assert.Throws<QuonfigTypeMismatchException>(() => client.GetDuration("getter.contract.int"));
    }

    [Fact(DisplayName = "DURATION get_or_raise on stored double raises type_mismatch")]
    public async Task DurationGetOrRaiseOnStoredDoubleRaisesTypeMismatch()
    {
        await using var client = TestSetup.NewClient(new QuonfigOptions
        {
            Datadir = TestSetup.DATADIR,
            Environment = TestSetup.ENV_ID,
        });
        Assert.Throws<QuonfigTypeMismatchException>(() => client.GetDuration("getter.contract.double"));
    }

    [Fact(DisplayName = "DURATION get_or_raise on stored bool raises type_mismatch")]
    public async Task DurationGetOrRaiseOnStoredBoolRaisesTypeMismatch()
    {
        await using var client = TestSetup.NewClient(new QuonfigOptions
        {
            Datadir = TestSetup.DATADIR,
            Environment = TestSetup.ENV_ID,
        });
        Assert.Throws<QuonfigTypeMismatchException>(() => client.GetDuration("getter.contract.bool"));
    }

    [Fact(DisplayName = "DURATION get_or_raise on stored string_list raises type_mismatch")]
    public async Task DurationGetOrRaiseOnStoredStringListRaisesTypeMismatch()
    {
        await using var client = TestSetup.NewClient(new QuonfigOptions
        {
            Datadir = TestSetup.DATADIR,
            Environment = TestSetup.ENV_ID,
        });
        Assert.Throws<QuonfigTypeMismatchException>(() => client.GetDuration("getter.contract.string_list"));
    }

    [Fact(DisplayName = "DURATION get_or_raise on stored json raises type_mismatch")]
    public async Task DurationGetOrRaiseOnStoredJsonRaisesTypeMismatch()
    {
        await using var client = TestSetup.NewClient(new QuonfigOptions
        {
            Datadir = TestSetup.DATADIR,
            Environment = TestSetup.ENV_ID,
        });
        Assert.Throws<QuonfigTypeMismatchException>(() => client.GetDuration("getter.contract.json"));
    }

    [Fact(DisplayName = "BOOLEAN get_or_raise on stored string \"false\" raises type_mismatch")]
    public async Task BooleanGetOrRaiseOnStoredStringFalseRaisesTypeMismatch()
    {
        await using var client = TestSetup.NewClient(new QuonfigOptions
        {
            Datadir = TestSetup.DATADIR,
            Environment = TestSetup.ENV_ID,
        });
        Assert.Throws<QuonfigTypeMismatchException>(() => client.GetBool("getter.contract.string.false"));
    }

    [Fact(DisplayName = "BOOLEAN get_or_raise on stored string \"true\" raises type_mismatch")]
    public async Task BooleanGetOrRaiseOnStoredStringTrueRaisesTypeMismatch()
    {
        await using var client = TestSetup.NewClient(new QuonfigOptions
        {
            Datadir = TestSetup.DATADIR,
            Environment = TestSetup.ENV_ID,
        });
        Assert.Throws<QuonfigTypeMismatchException>(() => client.GetBool("getter.contract.string.true"));
    }

    [Fact(DisplayName = "INT get_or_raise on stored string \"3\" raises type_mismatch")]
    public async Task IntGetOrRaiseOnStoredString3RaisesTypeMismatch()
    {
        await using var client = TestSetup.NewClient(new QuonfigOptions
        {
            Datadir = TestSetup.DATADIR,
            Environment = TestSetup.ENV_ID,
        });
        Assert.Throws<QuonfigTypeMismatchException>(() => client.GetLong("getter.contract.string.number"));
    }

    [Fact(DisplayName = "DOUBLE get_or_raise on stored string \"3\" raises type_mismatch")]
    public async Task DoubleGetOrRaiseOnStoredString3RaisesTypeMismatch()
    {
        await using var client = TestSetup.NewClient(new QuonfigOptions
        {
            Datadir = TestSetup.DATADIR,
            Environment = TestSetup.ENV_ID,
        });
        Assert.Throws<QuonfigTypeMismatchException>(() => client.GetDouble("getter.contract.string.number"));
    }

    [Fact(DisplayName = "DURATION get_or_raise on stored string \"PT1S\" raises type_mismatch")]
    public async Task DurationGetOrRaiseOnStoredStringPt1sRaisesTypeMismatch()
    {
        await using var client = TestSetup.NewClient(new QuonfigOptions
        {
            Datadir = TestSetup.DATADIR,
            Environment = TestSetup.ENV_ID,
        });
        Assert.Throws<QuonfigTypeMismatchException>(() => client.GetDuration("getter.contract.string.duration"));
    }

    [Fact(DisplayName = "DOUBLE get_or_raise on stored int 30 returns 30.0")]
    public async Task DoubleGetOrRaiseOnStoredInt30Returns300()
    {
        await using var client = TestSetup.NewClient(new QuonfigOptions
        {
            Datadir = TestSetup.DATADIR,
            Environment = TestSetup.ENV_ID,
        });
        var actual = client.GetDouble("getter.contract.int");
        TestSetup.AssertDoubleEquals(30d, actual);
    }

    [Fact(DisplayName = "INT get_or_raise on stored whole double 3.0 returns 3")]
    public async Task IntGetOrRaiseOnStoredWholeDouble30Returns3()
    {
        await using var client = TestSetup.NewClient(new QuonfigOptions
        {
            Datadir = TestSetup.DATADIR,
            Environment = TestSetup.ENV_ID,
        });
        var actual = client.GetLong("getter.contract.double.whole");
        Assert.Equal(3L, actual);
    }

    [Fact(DisplayName = "INT get_or_raise on stored double 1e300 raises type_mismatch")]
    public async Task IntGetOrRaiseOnStoredDouble1e300RaisesTypeMismatch()
    {
        await using var client = TestSetup.NewClient(new QuonfigOptions
        {
            Datadir = TestSetup.DATADIR,
            Environment = TestSetup.ENV_ID,
        });
        Assert.Throws<QuonfigTypeMismatchException>(() => client.GetLong("getter.contract.double.huge"));
    }

    [Fact(DisplayName = "INT get_or_raise on stored double 2^53 (outside the safe int range) raises type_mismatch")]
    public async Task IntGetOrRaiseOnStoredDouble253OutsideTheSafeIntRangeRaisesTypeMismatch()
    {
        await using var client = TestSetup.NewClient(new QuonfigOptions
        {
            Datadir = TestSetup.DATADIR,
            Environment = TestSetup.ENV_ID,
        });
        Assert.Throws<QuonfigTypeMismatchException>(() => client.GetLong("getter.contract.double.unsafe"));
    }

    [Fact(DisplayName = "INT get_or_raise on stored malformed int \"twelve\" raises unable_to_coerce_env_var")]
    public async Task IntGetOrRaiseOnStoredMalformedIntTwelveRaisesUnableToCoerceEnvVar()
    {
        await using var client = TestSetup.NewClient(new QuonfigOptions
        {
            Datadir = TestSetup.DATADIR,
            Environment = TestSetup.ENV_ID,
        });
        Assert.Throws<QuonfigCoercionException>(() => client.GetLong("getter.contract.int.malformed"));
    }

    [Fact(DisplayName = "DOUBLE get_or_raise on stored malformed double \"abc\" raises unable_to_coerce_env_var")]
    public async Task DoubleGetOrRaiseOnStoredMalformedDoubleAbcRaisesUnableToCoerceEnvVar()
    {
        await using var client = TestSetup.NewClient(new QuonfigOptions
        {
            Datadir = TestSetup.DATADIR,
            Environment = TestSetup.ENV_ID,
        });
        Assert.Throws<QuonfigCoercionException>(() => client.GetDouble("getter.contract.double.malformed"));
    }

    [Fact(DisplayName = "INT get_or_raise on env-var-provided malformed int \"twelve\" raises unable_to_coerce_env_var")]
    public async Task IntGetOrRaiseOnEnvVarProvidedMalformedIntTwelveRaisesUnableToCoerceEnvVar()
    {
        using var env = TestSetup.Env("QUONFIG_ITD_GETTER_INT", "twelve");
        await using var client = TestSetup.NewClient(new QuonfigOptions
        {
            Datadir = TestSetup.DATADIR,
            Environment = TestSetup.ENV_ID,
        });
        Assert.Throws<QuonfigCoercionException>(() => client.GetLong("getter.contract.provided.int.malformed"));
    }

    [Fact(DisplayName = "DOUBLE get_or_raise on env-var-provided malformed double \"abc\" raises unable_to_coerce_env_var")]
    public async Task DoubleGetOrRaiseOnEnvVarProvidedMalformedDoubleAbcRaisesUnableToCoerceEnvVar()
    {
        using var env = TestSetup.Env("QUONFIG_ITD_GETTER_DOUBLE", "abc");
        await using var client = TestSetup.NewClient(new QuonfigOptions
        {
            Datadir = TestSetup.DATADIR,
            Environment = TestSetup.ENV_ID,
        });
        Assert.Throws<QuonfigCoercionException>(() => client.GetDouble("getter.contract.provided.double.malformed"));
    }

    [Fact(DisplayName = "BOOLEAN get_or_raise on a missing bool env var raises missing_env_var")]
    public async Task BooleanGetOrRaiseOnAMissingBoolEnvVarRaisesMissingEnvVar()
    {
        await using var client = TestSetup.NewClient(new QuonfigOptions
        {
            Datadir = TestSetup.DATADIR,
            Environment = TestSetup.ENV_ID,
        });
        Assert.Throws<QuonfigEnvVarNotSetException>(() => client.GetBool("getter.contract.provided.bool.missing"));
    }
}
