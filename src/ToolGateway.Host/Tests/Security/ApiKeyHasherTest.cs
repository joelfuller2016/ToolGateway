using System.Diagnostics;
using ToolGateway.Contracts;
using ToolGateway.Contracts.Models;
using ToolGateway.Host.Security;
using ToolGateway.Host.Services;

namespace ToolGateway.Host.Tests.Security;

/// <summary>
/// Verifies API key generation, hashing, and constant-time verification in <see cref="ApiKeyHasher"/>.
/// </summary>
public sealed class ApiKeyHasherTest : IPluginTest<ProxyGatewayMarker>
{
    public string TestName => "auth-api-key-hasher";
    public string Description => "Generates keys, hashes them, and verifies matching, mismatched, and malformed inputs";
    public TestCategory Category => TestCategory.Unit;
    public string PluginName => "gateway";

    public Task<TestResult> RunAsync(CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        var errors = new List<string>();

        void Check(bool condition, string failure)
        {
            if (!condition) errors.Add(failure);
        }

        var key = ApiKeyHasher.GenerateKey();
        var other = ApiKeyHasher.GenerateKey();
        var hash = ApiKeyHasher.Hash(key);

        Check(key.StartsWith(ApiKeyHasher.KeyPrefix, StringComparison.Ordinal), "Generated key lacks the tgk_ prefix");
        Check(key.Length == ApiKeyHasher.KeyPrefix.Length + 64, $"Generated key length {key.Length} != 68");
        Check(key != other, "Two generated keys were identical");
        Check(ApiKeyHasher.IsGatewayKey(key), "IsGatewayKey rejected a generated key");
        Check(!ApiKeyHasher.IsGatewayKey("eyJhbGciOi.jwt.token"), "IsGatewayKey accepted a JWT-shaped token");
        Check(!ApiKeyHasher.IsGatewayKey(null), "IsGatewayKey accepted null");

        Check(ApiKeyHasher.IsValidHash(hash), "Hash of a generated key is not a valid lowercase SHA-256 digest");
        Check(hash == ApiKeyHasher.Hash(key), "Hashing the same key twice produced different digests");
        Check(hash != ApiKeyHasher.Hash(other), "Different keys produced the same digest");
        // Known vector: SHA-256("abc")
        Check(ApiKeyHasher.Hash("abc") == "ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad",
            "SHA-256 known-answer vector for 'abc' did not match");

        Check(ApiKeyHasher.Verify(key, hash), "Verify rejected the matching key");
        Check(!ApiKeyHasher.Verify(other, hash), "Verify accepted a different key");
        Check(!ApiKeyHasher.Verify(key, hash.ToUpperInvariant()), "Verify accepted an uppercase (non-canonical) hash");
        Check(!ApiKeyHasher.Verify(key, hash[..63]), "Verify accepted a truncated hash");
        Check(!ApiKeyHasher.Verify(key, "not-a-hash"), "Verify accepted a malformed hash");
        Check(!ApiKeyHasher.Verify(null, hash), "Verify accepted a null key");
        Check(!ApiKeyHasher.Verify("   ", hash), "Verify accepted a whitespace key");
        Check(!ApiKeyHasher.Verify(key, null), "Verify accepted a null hash");

        try
        {
            ApiKeyHasher.Hash(" ");
            errors.Add("Hash accepted a whitespace key instead of throwing");
        }
        catch (ArgumentException)
        {
            // expected
        }

        sw.Stop();
        return Task.FromResult(new TestResult(errors.Count == 0, TestName, PluginName, Category,
            errors.Count == 0 ? "Key generation, hashing, and verification behave correctly" : $"{errors.Count} check(s) failed",
            sw.Elapsed, errors.Count == 0 ? null : string.Join("\n", errors)));
    }
}
