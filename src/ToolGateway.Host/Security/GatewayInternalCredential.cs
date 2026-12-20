namespace ToolGateway.Host.Security;

/// <summary>
/// A random credential created for this process at startup. <see cref="GatewaySelfCallHandler"/> adds it to the
/// gateway's own server-side calls to its API (dashboard pages, self-tests), and
/// <see cref="ApiKeyAuthenticationHandler"/> accepts it, from direct loopback callers only, as an internal admin
/// principal, so those calls keep working when <c>Auth:TrustLoopbackForInternal</c> is false.
/// </summary>
/// <remarks>The credential is never persisted, logged, or shown, and each start replaces it.</remarks>
public sealed class GatewayInternalCredential
{
    /// <summary>Principal name of requests authenticated with the internal credential.</summary>
    public const string PrincipalName = "gateway-internal";

    private readonly string _hash;

    /// <summary>Creates a new random credential.</summary>
    public GatewayInternalCredential()
    {
        Key = ApiKeyHasher.GenerateKey();
        _hash = ApiKeyHasher.Hash(Key);
    }

    /// <summary>The credential value, sent only by <see cref="GatewaySelfCallHandler"/>.</summary>
    internal string Key { get; }

    /// <summary>True when <paramref name="presented"/> is this process's credential (constant-time comparison).</summary>
    public bool Matches(string? presented) => ApiKeyHasher.Verify(presented, _hash);

    /// <summary>Returns the type name, never the credential.</summary>
    public override string ToString() => nameof(GatewayInternalCredential);
}
