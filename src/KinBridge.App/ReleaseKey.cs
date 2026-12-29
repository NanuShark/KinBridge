namespace KinBridge.Manager;

internal static class ReleaseKey
{
    // Public ECDSA P-256 key (SubjectPublicKeyInfo PEM) used to verify unsigned
    // CoreKin release updates. Safe to commit — NEVER commit the private key.
    // Once KinBridge is signed with a publicly trusted Windows Authenticode certificate,
    // GitHubUpdates.VerifyReleaseTrust automatically enforces Authenticode leaf-cert pinning instead.
    internal const string PublicKeyPem = """
        -----BEGIN PUBLIC KEY-----
        MFkwEwYHKoZIzj0CAQYIKoZIzj0DAQcDQgAEgYriWeOlc/q6hndaD0fiOOn5IcA5
        vRmBeDzM3DzSEDjTKZWCkH7c/Fafmm/LccriLm6MzUvjN/lRf2dPDfg7vA==
        -----END PUBLIC KEY-----
        """;
}
