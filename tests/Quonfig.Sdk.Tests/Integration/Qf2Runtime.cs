using Quonfig.Sdk.Crypto;

namespace Quonfig.Sdk.Tests.Integration;

/// <summary>
/// Hand-written (not generated): the capability probe the generated
/// <c>SecretsQf2Tests</c> asks for its <c>requires: xwing</c> case
/// (integration-test-data <c>tests/eval-qf2/secrets_qf2.yaml</c>). It is the SDK's own
/// once-per-process probe (qf2 spec 9.4), which tries ML-KEM-768, SHA3-256 and SHAKE256
/// (BouncyCastle) and never compares version numbers; it says yes on every supported runtime. The generated suite arrives with the integration-test-data tag that
/// adds dotnet to <c>--with=qf2</c> (integration-test-data PR #66); CI then generates with
/// <c>npm run generate -- --target=dotnet --with=qf2</c>.
/// </summary>
internal static class Qf2Runtime
{
    internal static bool XWingAvailable() => XWing.Default.Missing is null;
}
