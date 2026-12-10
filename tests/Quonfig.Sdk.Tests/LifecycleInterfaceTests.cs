using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using Quonfig.Sdk.Tests.Telemetry.Helpers;
using Quonfig.Sdk.Wire;
using Xunit;

namespace Quonfig.Sdk.Tests;

/// <summary>
/// qfg-8seuf.29.19 (3.0.0): <see cref="IQuonfig"/> carries <see cref="IQuonfig.IsReady"/>,
/// <see cref="IQuonfig.WaitForReadyAsync"/> and <see cref="IQuonfig.FlushAsync"/>, so code holding
/// the client as the interface (DI) needs no cast; and pre-ready <c>Get*Details</c> report
/// <see cref="ErrorCode.ProviderNotReady"/> while plain getters keep their default / OnNoDefault
/// behavior. Every call here goes through the interface.
/// </summary>
// CA1859: these tests hold the client as IQuonfig on purpose; that is what they test.
#pragma warning disable CA1859
public sealed class LifecycleInterfaceTests : IDisposable
{
    private readonly TelemetryStub _stub = new();

    public void Dispose() => _stub.Dispose();

    private static ConfigEnvelope Envelope()
    {
        const string json = "{\"id\":\"id-greeting\",\"key\":\"greeting\",\"type\":\"config\",\"valueType\":\"string\","
            + "\"default\":{\"rules\":[{\"criteria\":[],\"value\":{\"type\":\"string\",\"value\":\"hi\"}}]}}";
        return new ConfigEnvelope(
            new List<JsonElement> { JsonDocument.Parse(json).RootElement.Clone() },
            new Meta("v1", "production", "ws-test"));
    }

    private static IQuonfig Unreachable(OnNoDefault onNoDefault = OnNoDefault.Ignore) => new Quonfig(new QuonfigOptions
    {
        SdkKey = "lifecycle-unreachable",
        ApiUrls = new[] { "http://127.0.0.1:1", "http://127.0.0.1:2" },
        StreamUrls = Array.Empty<string>(),
        FallbackPollEnabled = false,
        InitTimeout = TimeSpan.FromMilliseconds(300),
        OnInitFailure = OnInitFailure.Continue,
        OnNoDefault = onNoDefault,
        CollectEvaluationSummaries = false,
        ContextUploadMode = ContextUploadMode.None,
        EnableQuonfigUserContext = false,
    });

    [Fact]
    public async Task IsReady_And_WaitForReadyAsync_AreOnTheInterface()
    {
        await using IQuonfig q = new Quonfig(new QuonfigOptions
        {
            DatafileEnvelope = Envelope(),
            EnableQuonfigUserContext = false,
        });
        await q.InitAsync();
        q.IsReady.Should().BeTrue();
        await q.WaitForReadyAsync();
        q.GetString("greeting").Should().Be("hi");
    }

    [Fact]
    public async Task WaitForReadyAsync_HonorsTheToken_WhileNotReady()
    {
        await using var q = Unreachable();
        await q.InitAsync();
        q.IsReady.Should().BeFalse();
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(100));
        Func<Task> wait = () => q.WaitForReadyAsync(cts.Token);
        await wait.Should().ThrowAsync<OperationCanceledException>();
    }

    [Fact]
    public async Task FlushAsync_SendsTheLiveWindow()
    {
        await using IQuonfig q = new Quonfig(new QuonfigOptions
        {
            SdkKey = "test-sdk-key",
            DatafileEnvelope = Envelope(),
            TelemetryUrl = _stub.Url,
            TelemetryFlushInterval = TimeSpan.FromHours(1),
            EnableQuonfigUserContext = false,
        });
        await q.InitAsync();
        q.GetString("greeting").Should().Be("hi");
        _stub.PostCount.Should().Be(0);

        await q.FlushAsync();

        _stub.PostCount.Should().Be(1);
        _stub.Text(0).Should().Contain("greeting");
    }

    [Fact]
    public async Task FlushAsync_IsANoOp_WhenTelemetryIsOff_AndNeverThrowsOnTransportFailure()
    {
        await using IQuonfig off = new Quonfig(new QuonfigOptions
        {
            DatafileEnvelope = Envelope(),
            EnableQuonfigUserContext = false,
        });
        await off.InitAsync();
        await off.FlushAsync();

        _stub.SetDefault(StubStep.Answer(500));
        await using IQuonfig failing = new Quonfig(new QuonfigOptions
        {
            SdkKey = "test-sdk-key",
            DatafileEnvelope = Envelope(),
            TelemetryUrl = _stub.Url,
            TelemetryFlushInterval = TimeSpan.FromHours(1),
            EnableQuonfigUserContext = false,
        });
        await failing.InitAsync();
        failing.GetString("greeting");
        Func<Task> flush = () => failing.FlushAsync();
        await flush.Should().NotThrowAsync();
    }

    [Fact]
    public async Task FlushAsync_AfterClose_IsANoOp()
    {
        await using IQuonfig q = new Quonfig(new QuonfigOptions
        {
            SdkKey = "test-sdk-key",
            DatafileEnvelope = Envelope(),
            TelemetryUrl = _stub.Url,
            EnableQuonfigUserContext = false,
        });
        await q.InitAsync();
        await q.CloseAsync();
        Func<Task> flush = () => q.FlushAsync();
        await flush.Should().NotThrowAsync();
    }

    [Fact]
    public async Task PreReady_DetailsReportProviderNotReady_ForEveryTypedDetailsGetter()
    {
        await using var q = Unreachable();
        await q.InitAsync();

        void Check<T>(EvaluationDetails<T> d)
        {
            d.Reason.Should().Be(Reason.Error);
            d.ErrorCode.Should().Be(ErrorCode.ProviderNotReady);
            d.Value.Should().BeNull();
        }

        Check(q.GetStringDetails("k"));
        Check(q.GetIntDetails("k"));
        Check(q.GetLongDetails("k"));
        Check(q.GetBoolDetails("k"));
        Check(q.GetDoubleDetails("k"));
        Check(q.GetStringListDetails("k"));
        Check(q.GetJsonDetails("k"));
        Check(q.GetDurationDetails("k"));
        q.GetStringDetails("k", defaultValue: "d").Value.Should().Be("d");
    }

    [Fact]
    public async Task PreReady_PlainGetters_KeepDefaultAndOnNoDefault()
    {
        await using var ignore = Unreachable();
        await ignore.InitAsync();
        ignore.GetString("k", defaultValue: "d").Should().Be("d");
        ignore.GetString("k").Should().BeNull();
        ignore.IsFeatureEnabled("k").Should().BeFalse();

        await using var strict = Unreachable(OnNoDefault.Throw);
        await strict.InitAsync();
        strict.GetString("k", defaultValue: "d").Should().Be("d");
        ((Action)(() => strict.GetString("k"))).Should().Throw<Exceptions.QuonfigKeyNotFoundException>();
        strict.GetStringDetails("k").ErrorCode.Should().Be(ErrorCode.ProviderNotReady);
    }

    [Fact]
    public async Task AfterReady_AMissingKey_IsStillFlagNotFound()
    {
        await using IQuonfig q = new Quonfig(new QuonfigOptions
        {
            DatafileEnvelope = Envelope(),
            EnableQuonfigUserContext = false,
        });
        await q.InitAsync();
        q.GetStringDetails("missing").ErrorCode.Should().Be(ErrorCode.FlagNotFound);
    }
}
#pragma warning restore CA1859
